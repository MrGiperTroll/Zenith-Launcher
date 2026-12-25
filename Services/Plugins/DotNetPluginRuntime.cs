using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins;

/// <summary>
/// Stage 2 managed .NET (.dll) plugin runtime using passive PE metadata probing (System.Reflection.Metadata)
/// and collectible AssemblyLoadContext isolation on activation.
/// </summary>
public sealed class DotNetPluginRuntime : IPluginRuntime
{
    public PluginRuntimeKind Kind => PluginRuntimeKind.ManagedDll;

    public bool CanHandle(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !filePath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            return false;

        var fileName = Path.GetFileName(filePath);
        if (string.Equals(fileName, "ZenithLauncher.PluginApi.dll", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Passively checks whether a .dll is an actual plugin entry assembly (via sidecar .plugin.json
    /// or PE metadata referencing ZenithLauncher.PluginApi and declaring [ZenithPlugin] / IZenithPlugin),
    /// ignoring native libraries and helper dependency DLLs without executing any code.
    /// </summary>
    internal static bool IsManagedPluginEntryAssembly(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !filePath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            return false;

        var fullPath = Path.GetFullPath(filePath);
        var fileName = Path.GetFileName(fullPath);
        if (string.Equals(fileName, "ZenithLauncher.PluginApi.dll", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var sidecarPath = Path.ChangeExtension(fullPath, ".plugin.json");
        if (File.Exists(sidecarPath))
            return true;

        try
        {
            if (!File.Exists(fullPath))
                return false;

            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var pe = new PEReader(fs);
            if (!pe.HasMetadata)
                return false;

            var md = pe.GetMetadataReader();
            if (!md.IsAssembly)
                return false;

            bool referencesPluginApi = false;
            foreach (var asmRefHandle in md.AssemblyReferences)
            {
                var asmRef = md.GetAssemblyReference(asmRefHandle);
                if (string.Equals(md.GetString(asmRef.Name), "ZenithLauncher.PluginApi", StringComparison.OrdinalIgnoreCase))
                {
                    referencesPluginApi = true;
                    break;
                }
            }

            if (!referencesPluginApi)
                return false;

            string ignoredId = string.Empty, ignoredName = string.Empty, ignoredVer = string.Empty, ignoredAuthor = string.Empty, ignoredDesc = string.Empty;
            var marker = Guid.NewGuid().ToString("N");
            ignoredId = marker;
            TryExtractZenithPluginAttribute(md, ref ignoredId, ref ignoredName, ref ignoredVer, ref ignoredAuthor, ref ignoredDesc);
            if (!string.Equals(ignoredId, marker, StringComparison.Ordinal))
                return true;

            foreach (var typeHandle in md.TypeDefinitions)
            {
                var td = md.GetTypeDefinition(typeHandle);
                foreach (var implHandle in td.GetInterfaceImplementations())
                {
                    var impl = md.GetInterfaceImplementation(implHandle);
                    string? ifaceName = impl.Interface.Kind switch
                    {
                        HandleKind.TypeReference => md.GetString(md.GetTypeReference((TypeReferenceHandle)impl.Interface).Name),
                        HandleKind.TypeDefinition => md.GetString(md.GetTypeDefinition((TypeDefinitionHandle)impl.Interface).Name),
                        _ => null
                    };

                    if (string.Equals(ifaceName, nameof(IZenithPlugin), StringComparison.Ordinal))
                        return true;
                }
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    public PluginMetadataProbeResult ProbeMetadata(string filePath)
    {
        var fullPath = Path.GetFullPath(filePath);
        var fileName = Path.GetFileName(fullPath);
        var fallbackName = Path.GetFileNameWithoutExtension(fullPath);
        var fallbackId = JsPluginRuntime.SanitizeFallbackId(fallbackName);
        var fileHash = JsPluginRuntime.ComputeFileSha256(fullPath);

        string id = fallbackId;
        string name = fallbackName;
        string version = "1.0.0";
        string author = string.Empty;
        string description = string.Empty;
        string? parseError = null;

        try
        {
            // Passive PE metadata read: NEVER loads the assembly or executes module initializers.
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var pe = new PEReader(fs);
            if (pe.HasMetadata)
            {
                var md = pe.GetMetadataReader();
                if (md.IsAssembly)
                {
                    var asmDef = md.GetAssemblyDefinition();
                    var asmName = md.GetString(asmDef.Name);
                    if (!string.IsNullOrWhiteSpace(asmName))
                        name = asmName;
                    if (asmDef.Version != null)
                        version = asmDef.Version.ToString();
                }

                TryExtractZenithPluginAttribute(md, ref id, ref name, ref version, ref author, ref description);
            }
            else
            {
                parseError = "File does not contain .NET CLI metadata.";
            }
        }
        catch (Exception ex)
        {
            parseError = ex.Message;
        }

        // Optional sidecar <name>.plugin.json override (parsed passively via JsonDocument)
        TryApplySidecarJson(fullPath, ref id, ref name, ref version, ref author, ref description);

        return new PluginMetadataProbeResult
        {
            Manifest = new PluginManifest
            {
                Id = string.IsNullOrWhiteSpace(id) ? fallbackId : id,
                Name = string.IsNullOrWhiteSpace(name) ? fallbackName : name,
                Version = string.IsNullOrWhiteSpace(version) ? "1.0.0" : version,
                Author = author,
                Description = description,
                Permissions = new List<string>(),
                RuntimeKind = PluginRuntimeKind.ManagedDll,
                SourcePath = fullPath,
                FileName = fileName,
                FileHash = fileHash
            },
            ParseError = parseError
        };
    }

    public IPluginInstance Load(
        string filePath,
        string fileHash,
        IPluginHost host,
        Action<string, Exception> onRuntimeError)
    {
        var fullPath = Path.GetFullPath(filePath);
        var probe = ProbeMetadata(fullPath);
        var alc = new PluginAssemblyLoadContext(fullPath);
        IZenithPlugin? pluginObj = null;

        try
        {
            Assembly assembly;
            var pdbPath = Path.ChangeExtension(fullPath, ".pdb");
            using (var dllStream = new MemoryStream(File.ReadAllBytes(fullPath)))
            {
                if (File.Exists(pdbPath))
                {
                    using var pdbStream = new MemoryStream(File.ReadAllBytes(pdbPath));
                    assembly = alc.LoadFromStream(dllStream, pdbStream);
                }
                else
                {
                    assembly = alc.LoadFromStream(dllStream);
                }
            }

            var pluginType = FindPluginEntryType(assembly);
            if (pluginType == null)
                throw new InvalidOperationException($"No public IZenithPlugin implementation found in '{Path.GetFileName(fullPath)}'.");

            var attr = pluginType.GetCustomAttribute<ZenithPluginAttribute>(inherit: false);
            var manifest = new PluginManifest
            {
                Id = !string.IsNullOrWhiteSpace(attr?.Id) ? attr!.Id : probe.Manifest.Id,
                Name = !string.IsNullOrWhiteSpace(attr?.Name) ? attr!.Name : probe.Manifest.Name,
                Version = !string.IsNullOrWhiteSpace(attr?.Version) ? attr!.Version : probe.Manifest.Version,
                Author = !string.IsNullOrWhiteSpace(attr?.Author) ? attr!.Author : probe.Manifest.Author,
                Description = !string.IsNullOrWhiteSpace(attr?.Description) ? attr!.Description : probe.Manifest.Description,
                Permissions = new List<string>(),
                RuntimeKind = PluginRuntimeKind.ManagedDll,
                SourcePath = fullPath,
                FileName = Path.GetFileName(fullPath),
                FileHash = fileHash
            };

            pluginObj = Activator.CreateInstance(pluginType) as IZenithPlugin
                ?? throw new InvalidOperationException($"Failed to instantiate plugin type '{pluginType.FullName}'.");

            pluginObj.Initialize(host);

            var schema = pluginObj.SettingsSchema?.ToList() ?? new List<PluginSettingSchema>();
            ApplySchemaDefaults(schema, host, manifest.Id);

            return new DotNetPluginInstance(alc, pluginObj, manifest, schema, onRuntimeError);
        }
        catch
        {
            (host as PluginScopedHost)?.Rollback();
            try { pluginObj?.Dispose(); } catch (Exception ex) { LauncherLog.Warn($"[Plugins] Failed initialization cleanup: {ex.Message}"); }
            try { alc.Unload(); } catch { /* ignore unload error on failed load */ }
            throw;
        }
    }

    private static Type? FindPluginEntryType(Assembly assembly)
    {
        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types.Where(t => t != null).Cast<Type>().ToArray();
        }

        var withAttr = types.FirstOrDefault(t =>
            !t.IsAbstract && !t.IsInterface &&
            typeof(IZenithPlugin).IsAssignableFrom(t) &&
            t.GetCustomAttribute<ZenithPluginAttribute>(inherit: false) != null);
        if (withAttr != null)
            return withAttr;

        return types.FirstOrDefault(t =>
            !t.IsAbstract && !t.IsInterface &&
            typeof(IZenithPlugin).IsAssignableFrom(t));
    }

    private static void ApplySchemaDefaults(
        IReadOnlyList<PluginSettingSchema> schema,
        IPluginHost host,
        string pluginId)
    {
        if (schema.Count == 0)
            return;

        var config = host.LoadPluginConfig(pluginId);
        bool modified = false;
        foreach (var entry in schema)
        {
            if (entry.Kind == PluginSettingKind.Button)
                continue;
            if (!config.ContainsKey(entry.Key) && entry.DefaultValue != null)
            {
                config[entry.Key] = PluginJsonHelper.ToJsonElement(entry.DefaultValue);
                modified = true;
            }
        }

        if (modified)
            host.SavePluginConfig(pluginId, config);
    }

    private static void TryExtractZenithPluginAttribute(
        MetadataReader md,
        ref string id,
        ref string name,
        ref string version,
        ref string author,
        ref string description)
    {
        foreach (var handle in md.CustomAttributes)
        {
            var attr = md.GetCustomAttribute(handle);
            if (!IsZenithPluginAttributeConstructor(md, attr.Constructor, out int paramCount))
                continue;

            var blob = md.GetBlobReader(attr.Value);
            if (blob.RemainingBytes < 2 || blob.ReadUInt16() != 0x0001)
                continue;

            var ctorStrings = new List<string?>(paramCount);
            for (int i = 0; i < paramCount; i++)
            {
                ctorStrings.Add(blob.ReadSerializedString());
            }

            if (ctorStrings.Count >= 1 && !string.IsNullOrWhiteSpace(ctorStrings[0]))
                id = ctorStrings[0]!;
            if (ctorStrings.Count >= 2 && !string.IsNullOrWhiteSpace(ctorStrings[1]))
                name = ctorStrings[1]!;
            if (ctorStrings.Count >= 3 && !string.IsNullOrWhiteSpace(ctorStrings[2]))
                version = ctorStrings[2]!;
            if (ctorStrings.Count >= 4 && !string.IsNullOrWhiteSpace(ctorStrings[3]))
                author = ctorStrings[3]!;
            if (ctorStrings.Count >= 5 && !string.IsNullOrWhiteSpace(ctorStrings[4]))
                description = ctorStrings[4]!;

            if (blob.RemainingBytes >= 2)
            {
                ushort namedCount = blob.ReadUInt16();
                for (int i = 0; i < namedCount && blob.RemainingBytes >= 4; i++)
                {
                    _ = blob.ReadByte(); // 0x53 Field or 0x54 Property
                    byte elemType = blob.ReadByte();
                    var memberName = blob.ReadSerializedString();
                    if (elemType != 0x0E) // STRING
                        break;

                    var memberValue = blob.ReadSerializedString();
                    if (memberName == "Author" && !string.IsNullOrWhiteSpace(memberValue))
                        author = memberValue!;
                    else if (memberName == "Description" && !string.IsNullOrWhiteSpace(memberValue))
                        description = memberValue!;
                }
            }

            return;
        }
    }

    private static bool IsZenithPluginAttributeConstructor(MetadataReader md, EntityHandle ctorHandle, out int paramCount)
    {
        paramCount = 0;
        if (ctorHandle.Kind == HandleKind.MemberReference)
        {
            var memberRef = md.GetMemberReference((MemberReferenceHandle)ctorHandle);
            if (memberRef.Parent.Kind == HandleKind.TypeReference)
            {
                var typeRef = md.GetTypeReference((TypeReferenceHandle)memberRef.Parent);
                if (md.GetString(typeRef.Name) == nameof(ZenithPluginAttribute))
                {
                    var sig = md.GetBlobReader(memberRef.Signature);
                    _ = sig.ReadByte();
                    paramCount = sig.ReadCompressedInteger();
                    return true;
                }
            }
            else if (memberRef.Parent.Kind == HandleKind.TypeDefinition)
            {
                var typeDef = md.GetTypeDefinition((TypeDefinitionHandle)memberRef.Parent);
                if (md.GetString(typeDef.Name) == nameof(ZenithPluginAttribute))
                {
                    var sig = md.GetBlobReader(memberRef.Signature);
                    _ = sig.ReadByte();
                    paramCount = sig.ReadCompressedInteger();
                    return true;
                }
            }
        }
        else if (ctorHandle.Kind == HandleKind.MethodDefinition)
        {
            var methodDef = md.GetMethodDefinition((MethodDefinitionHandle)ctorHandle);
            var typeDef = md.GetTypeDefinition(methodDef.GetDeclaringType());
            if (md.GetString(typeDef.Name) == nameof(ZenithPluginAttribute))
            {
                paramCount = methodDef.GetParameters().Count;
                return true;
            }
        }

        return false;
    }

    private static void TryApplySidecarJson(
        string dllPath,
        ref string id,
        ref string name,
        ref string version,
        ref string author,
        ref string description)
    {
        var sidecarPath = Path.ChangeExtension(dllPath, ".plugin.json");
        if (!File.Exists(sidecarPath))
            return;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(sidecarPath));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return;

            if (root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(idEl.GetString()))
                id = idEl.GetString()!;
            if (root.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(nameEl.GetString()))
                name = nameEl.GetString()!;
            if (root.TryGetProperty("version", out var verEl) && verEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(verEl.GetString()))
                version = verEl.GetString()!;
            if (root.TryGetProperty("author", out var authEl) && authEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(authEl.GetString()))
                author = authEl.GetString()!;
            if (root.TryGetProperty("description", out var descEl) && descEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(descEl.GetString()))
                description = descEl.GetString()!;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[DotNetPluginRuntime] Ignoring malformed sidecar '{Path.GetFileName(sidecarPath)}': {ex.Message}");
        }
    }

    public void Dispose()
    {
    }

    internal sealed class PluginAssemblyLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;
        private readonly string _pluginDir;

        public PluginAssemblyLoadContext(string pluginPath)
            : base(name: $"ZenithPlugin:{Path.GetFileNameWithoutExtension(pluginPath)}", isCollectible: true)
        {
            _resolver = new AssemblyDependencyResolver(pluginPath);
            _pluginDir = Path.GetDirectoryName(Path.GetFullPath(pluginPath)) ?? string.Empty;
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            var simple = assemblyName.Name ?? string.Empty;
            if (simple.Equals("ZenithLauncher.PluginApi", StringComparison.OrdinalIgnoreCase) ||
                simple.Equals("Zenith Launcher", StringComparison.OrdinalIgnoreCase) ||
                simple.Equals("ZenithLauncher", StringComparison.OrdinalIgnoreCase) ||
                simple.StartsWith("Avalonia", StringComparison.OrdinalIgnoreCase) ||
                simple.Equals("SkiaSharp", StringComparison.OrdinalIgnoreCase) ||
                simple.StartsWith("SkiaSharp.", StringComparison.OrdinalIgnoreCase) ||
                simple.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
                simple.Equals("netstandard", StringComparison.OrdinalIgnoreCase) ||
                simple.Equals("mscorlib", StringComparison.OrdinalIgnoreCase) ||
                simple.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase))
            {
                return null; // Resolve shared API, host services, UI, and BCL contracts from Default ALC
            }

            var resolvedPath = _resolver.ResolveAssemblyToPath(assemblyName);
            if (!string.IsNullOrEmpty(resolvedPath) && File.Exists(resolvedPath))
            {
                using var ms = new MemoryStream(File.ReadAllBytes(resolvedPath));
                return LoadFromStream(ms);
            }

            var localCandidate = Path.Combine(_pluginDir, $"{simple}.dll");
            if (File.Exists(localCandidate))
            {
                using var ms = new MemoryStream(File.ReadAllBytes(localCandidate));
                return LoadFromStream(ms);
            }

            return null;
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            var resolvedPath = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            if (!string.IsNullOrEmpty(resolvedPath) && File.Exists(resolvedPath))
                return LoadUnmanagedDllFromPath(resolvedPath);

            return IntPtr.Zero;
        }
    }

    internal sealed class DotNetPluginInstance : IPluginInstance
    {
        private PluginAssemblyLoadContext? _alc;
        private IZenithPlugin? _plugin;
        private readonly WeakReference _alcWeakRef;
        private readonly Action<string, Exception> _onRuntimeError;
        private readonly List<PluginProfileActionDefinition> _profileActions = new();
        private IReadOnlyList<PluginSettingSchema> _settingsSchema;
        private bool _disposed;

        public DotNetPluginInstance(
            PluginAssemblyLoadContext alc,
            IZenithPlugin plugin,
            PluginManifest manifest,
            IReadOnlyList<PluginSettingSchema> settingsSchema,
            Action<string, Exception> onRuntimeError)
        {
            _alc = alc;
            _alcWeakRef = new WeakReference(alc, trackResurrection: true);
            _plugin = plugin;
            Manifest = manifest;
            _settingsSchema = settingsSchema;
            _onRuntimeError = onRuntimeError;

            if (plugin.ProfileActions != null)
            {
                foreach (var desc in plugin.ProfileActions)
                {
                    if (string.IsNullOrWhiteSpace(desc.Title))
                        continue;

                    var actionId = string.IsNullOrWhiteSpace(desc.Id)
                        ? JsPluginRuntime.SanitizeFallbackId(desc.Title)
                        : desc.Id;

                    _profileActions.Add(new PluginProfileActionDefinition
                    {
                        PluginId = manifest.Id,
                        ActionId = actionId,
                        Title = desc.Title,
                        ExecuteAsync = inst => ExecuteProfileActionSafeAsync(actionId, PluginInstanceMapper.FromModel(inst))
                    });
                }
            }
        }

        internal WeakReference LoadContextWeakRef => _alcWeakRef;

        public PluginManifest Manifest { get; }
        public IReadOnlyList<PluginSettingSchema> SettingsSchema => _settingsSchema;
        public IReadOnlyList<PluginProfileActionDefinition> ProfileActions => _profileActions;
        public bool SubscribesToLogReceived => _plugin != null && !_disposed;

        public Control? CreateCustomSettingsView()
        {
            if (_disposed || _plugin is not ICustomSettingsViewPlugin customViewPlugin)
                return null;

            try
            {
                return customViewPlugin.CreateSettingsView();
            }
            catch (Exception ex)
            {
                _onRuntimeError(Manifest.Id, ex);
                return null;
            }
        }

        public async Task<BeforeLaunchContext> InvokeBeforeGameLaunchAsync(BeforeLaunchContext context, CancellationToken ct = default)
        {
            var plugin = _plugin;
            if (_disposed || plugin == null)
                return context;

            try
            {
                await plugin.OnBeforeGameLaunchAsync(context, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _onRuntimeError(Manifest.Id, ex);
            }
            return context;
        }

        public async Task InvokeGameLaunchedAsync(PluginInstanceInfo instance)
        {
            var plugin = _plugin;
            if (_disposed || plugin == null) return;
            try
            {
                await plugin.OnGameLaunchedAsync(instance).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _onRuntimeError(Manifest.Id, ex);
            }
        }

        public async Task InvokeGameExitedAsync(PluginInstanceInfo instance, int exitCode)
        {
            var plugin = _plugin;
            if (_disposed || plugin == null) return;
            try
            {
                await plugin.OnGameExitedAsync(instance, exitCode).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _onRuntimeError(Manifest.Id, ex);
            }
        }

        public async Task InvokeGameExitedAsync(PluginGameExitInfo exitInfo)
        {
            var plugin = _plugin;
            if (_disposed || plugin == null) return;
            try
            {
                await plugin.OnGameExitedAsync(exitInfo).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _onRuntimeError(Manifest.Id, ex);
            }
        }

        public void InvokeLogReceived(string line) =>
            InvokeGameLog(new PluginLogEntry("", "", DateTimeOffset.UtcNow, "launcher", line));

        public void InvokeGameLog(PluginLogEntry entry)
        {
            var plugin = _plugin;
            if (_disposed || plugin == null) return;
            try
            {
                plugin.OnGameLog(entry);
            }
            catch (Exception ex)
            {
                _onRuntimeError(Manifest.Id, ex);
            }
        }

        public async Task InvokeInstanceCreatedAsync(PluginInstanceInfo instance)
        {
            var plugin = _plugin;
            if (_disposed || plugin == null) return;
            try
            {
                await plugin.OnInstanceCreatedAsync(instance).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _onRuntimeError(Manifest.Id, ex);
            }
        }

        public async Task InvokeInstanceDeletedAsync(string instanceId)
        {
            var plugin = _plugin;
            if (_disposed || plugin == null) return;
            try
            {
                await plugin.OnInstanceDeletedAsync(instanceId).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _onRuntimeError(Manifest.Id, ex);
            }
        }

        public async Task InvokeInstanceSelectedAsync(PluginInstanceInfo? instance)
        {
            var plugin = _plugin;
            if (_disposed || plugin == null) return;
            try
            {
                await plugin.OnInstanceSelectedAsync(instance).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _onRuntimeError(Manifest.Id, ex);
            }
        }

        public async Task InvokeThemeChangedAsync(string accentHex)
        {
            var plugin = _plugin;
            if (_disposed || plugin == null) return;
            try
            {
                await plugin.OnThemeChangedAsync(accentHex).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _onRuntimeError(Manifest.Id, ex);
            }
        }

        public async Task InvokeLanguageChangedAsync(string languageCode)
        {
            var plugin = _plugin;
            if (_disposed || plugin == null) return;
            try
            {
                await plugin.OnLanguageChangedAsync(languageCode).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _onRuntimeError(Manifest.Id, ex);
            }
        }

        public void NotifySettingChanged(string key, object? value)
        {
            var plugin = _plugin;
            if (_disposed || plugin == null) return;
            try
            {
                plugin.OnSettingChanged(key, value);
            }
            catch (Exception ex)
            {
                _onRuntimeError(Manifest.Id, ex);
            }
        }

        public async Task InvokeSettingButtonAsync(string key)
        {
            var plugin = _plugin;
            if (_disposed || plugin == null) return;
            try
            {
                await plugin.OnSettingButtonAsync(key).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _onRuntimeError(Manifest.Id, ex);
            }
        }

        private async Task ExecuteProfileActionSafeAsync(string actionId, PluginInstanceInfo info)
        {
            var plugin = _plugin;
            if (_disposed || plugin == null) return;
            try
            {
                await plugin.OnProfileActionAsync(actionId, info).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _onRuntimeError(Manifest.Id, ex);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                _plugin?.Dispose();
            }
            catch (Exception ex)
            {
                LauncherLog.Warn($"[DotNetPlugin:{Manifest.Id}] Error during Dispose: {ex.Message}");
            }

            _plugin = null;
            _profileActions.Clear();
            _settingsSchema = Array.Empty<PluginSettingSchema>();

            var alc = _alc;
            _alc = null;
            if (alc != null)
            {
                try
                {
                    alc.Unload();
                }
                catch (Exception ex)
                {
                    LauncherLog.Warn($"[DotNetPlugin:{Manifest.Id}] Error unloading AssemblyLoadContext: {ex.Message}");
                }
            }
        }
    }
}
