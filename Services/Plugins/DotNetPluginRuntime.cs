using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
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

    private static readonly string[] PinnedBundleSuffixes =
    [
        ".dll",
        ".deps.json",
        ".runtimeconfig.json",
        ".plugin.json",
        ".pdb",
        ".exe",
        ".so",
        ".dylib"
    ];

    private static readonly string[] FlatSidecarSuffixes =
    [
        ".plugin.json",
        ".deps.json",
        ".runtimeconfig.json",
        ".pdb"
    ];

    internal static bool IsDedicatedSubfolderPath(string fullPath)
    {
        var parent = Path.GetDirectoryName(fullPath)?
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrEmpty(parent))
            return false;

        var parentName = Path.GetFileName(parent);
        if (parentName.StartsWith(".", StringComparison.Ordinal))
            return false;

        var pluginsRoot = Path.GetFullPath(ZenithPaths.PluginsDir)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (IsDirectChildDir(parent, pluginsRoot))
            return true;

        var bundledRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "BundledPlugins"))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return IsDirectChildDir(parent, bundledRoot);
    }

    private static bool IsDirectChildDir(string candidateDir, string rootDir)
    {
        var parentOfCandidate = Path.GetDirectoryName(candidateDir)?
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return !string.IsNullOrEmpty(parentOfCandidate) &&
               string.Equals(parentOfCandidate, rootDir, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsPinnedBundleArtifact(string fileName)
    {
        foreach (var suffix in PinnedBundleSuffixes)
        {
            if (fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> ActiveShadowDirs =
        new(StringComparer.OrdinalIgnoreCase);

    private static string NativeShadowRoot => Path.Combine(Path.GetTempPath(), "ZenithPluginNative");

    internal static void CleanupStaleNativeShadowDirs()
    {
        try
        {
            var root = NativeShadowRoot;
            if (!Directory.Exists(root))
                return;

            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                var fullDir = Path.GetFullPath(dir);
                if (ActiveShadowDirs.ContainsKey(fullDir))
                    continue;
                try { Directory.Delete(fullDir, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static string ComputeManagedPluginBundleHash(string entryDllPath, bool includeAllSubfolderArtifacts)
        => ComputeManagedPluginBundleHash(entryDllPath, includeAllSubfolderArtifacts, null, null, null, out _);

    private static string ComputeManagedPluginBundleHash(
        string entryDllPath,
        bool includeAllSubfolderArtifacts,
        byte[]? entryBytesOverride,
        byte[]? pdbBytesOverride,
        byte[]? sidecarBytesOverride,
        out Dictionary<string, string> pinnedFileHashes)
    {
        var fullEntry = Path.GetFullPath(entryDllPath);
        var pluginDir = Path.GetDirectoryName(fullEntry)
            ?? throw new InvalidOperationException("Plugin path has no parent directory.");
        var pinned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (includeAllSubfolderArtifacts)
        {
            if ((new DirectoryInfo(pluginDir).Attributes & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException($"Plugin directory must not be a reparse point: '{pluginDir}'.");

            var dirStack = new Stack<string>();
            dirStack.Push(pluginDir);
            var artifactFiles = new List<string>();
            while (dirStack.Count > 0)
            {
                var currentDir = dirStack.Pop();
                foreach (var subDir in Directory.EnumerateDirectories(currentDir))
                {
                    if ((new DirectoryInfo(subDir).Attributes & FileAttributes.ReparsePoint) != 0)
                        throw new UnauthorizedAccessException($"Plugin subdirectory must not be a reparse point: '{subDir}'.");
                    dirStack.Push(subDir);
                }
                foreach (var file in Directory.EnumerateFiles(currentDir))
                    artifactFiles.Add(file);
            }

            foreach (var file in artifactFiles.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                var fileName = Path.GetFileName(file);
                if (!IsPinnedBundleArtifact(fileName))
                    continue;
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    throw new UnauthorizedAccessException($"Plugin artifact must not be a reparse point: '{file}'.");

                var fullFile = Path.GetFullPath(file);
                string hash = GetArtifactHash(fullFile, fullEntry, entryBytesOverride, pdbBytesOverride, sidecarBytesOverride);
                pinned[fullFile] = hash;
            }
        }
        else
        {
            pinned[fullEntry] = entryBytesOverride != null
                ? Convert.ToHexStringLower(SHA256.HashData(entryBytesOverride))
                : JsPluginRuntime.ComputeFileSha256(fullEntry);

            foreach (var suffix in FlatSidecarSuffixes)
            {
                var sidecar = Path.ChangeExtension(fullEntry, suffix);
                if (!File.Exists(sidecar))
                    continue;
                if ((File.GetAttributes(sidecar) & FileAttributes.ReparsePoint) != 0)
                    throw new UnauthorizedAccessException($"Plugin sidecar must not be a reparse point: '{sidecar}'.");

                var fullSidecar = Path.GetFullPath(sidecar);
                pinned[fullSidecar] = GetArtifactHash(fullSidecar, fullEntry, entryBytesOverride, pdbBytesOverride, sidecarBytesOverride);
            }
        }

        pinnedFileHashes = pinned;
        if (!includeAllSubfolderArtifacts && pinned.Count == 1 && pinned.TryGetValue(fullEntry, out var singleHash))
            return singleHash;

        var entries = pinned
            .Select(kv => (Rel: Path.GetRelativePath(pluginDir, kv.Key).Replace('\\', '/'), Hash: kv.Value))
            .OrderBy(e => e.Rel, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var sb = new StringBuilder();
        foreach (var e in entries)
        {
            sb.Append(e.Rel);
            sb.Append('\0');
            sb.Append(e.Hash);
            sb.Append('\n');
        }
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    private static string GetArtifactHash(
        string fullFile,
        string fullEntry,
        byte[]? entryBytesOverride,
        byte[]? pdbBytesOverride,
        byte[]? sidecarBytesOverride)
    {
        if (entryBytesOverride != null && string.Equals(fullFile, fullEntry, StringComparison.OrdinalIgnoreCase))
            return Convert.ToHexStringLower(SHA256.HashData(entryBytesOverride));

        var expectedPdb = Path.ChangeExtension(fullEntry, ".pdb");
        if (pdbBytesOverride != null && string.Equals(fullFile, expectedPdb, StringComparison.OrdinalIgnoreCase))
            return Convert.ToHexStringLower(SHA256.HashData(pdbBytesOverride));

        var expectedSidecar = Path.ChangeExtension(fullEntry, ".plugin.json");
        if (sidecarBytesOverride != null && string.Equals(fullFile, expectedSidecar, StringComparison.OrdinalIgnoreCase))
            return Convert.ToHexStringLower(SHA256.HashData(sidecarBytesOverride));

        return JsPluginRuntime.ComputeFileSha256(fullFile);
    }

    public PluginMetadataProbeResult ProbeMetadata(string filePath)
        => ProbeMetadata(filePath, IsDedicatedSubfolderPath(Path.GetFullPath(filePath)));

    internal PluginMetadataProbeResult ProbeMetadata(string filePath, bool includeAllSubfolderArtifacts)
    {
        var fullPath = Path.GetFullPath(filePath);
        var dllBytes = File.ReadAllBytes(fullPath);
        var sidecarBytes = ReadSidecarBytesIfPresent(fullPath);
        var fileHash = ComputeManagedPluginBundleHash(fullPath, includeAllSubfolderArtifacts, dllBytes, null, sidecarBytes, out _);
        return ProbeMetadataFromBytes(fullPath, dllBytes, sidecarBytes, fileHash, out _);
    }

    private static byte[]? ReadSidecarBytesIfPresent(string fullDllPath)
    {
        var sidecarPath = Path.ChangeExtension(fullDllPath, ".plugin.json");
        if (!File.Exists(sidecarPath))
            return null;
        if ((File.GetAttributes(sidecarPath) & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException($"Plugin sidecar must not be a reparse point: '{sidecarPath}'.");
        return File.ReadAllBytes(sidecarPath);
    }

    private static PluginMetadataProbeResult ProbeMetadataFromBytes(
        string fullPath,
        byte[] dllBytes,
        byte[]? sidecarBytes,
        string fileHash,
        out string? sidecarId)
    {
        var fileName = Path.GetFileName(fullPath);
        var fallbackName = Path.GetFileNameWithoutExtension(fullPath);
        var fallbackId = JsPluginRuntime.SanitizeFallbackId(fallbackName);

        string id = fallbackId;
        string name = fallbackName;
        string version = "1.0.0";
        string author = string.Empty;
        string description = string.Empty;
        string? parseError = null;

        try
        {
            // Passive PE metadata read: NEVER loads the assembly or executes module initializers.
            using var ms = new MemoryStream(dllBytes, writable: false);
            using var pe = new PEReader(ms);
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

        // Optional sidecar <name>.plugin.json override (parsed passively from pinned bytes)
        sidecarId = TryApplySidecarJson(fullPath, sidecarBytes, ref id, ref name, ref version, ref author, ref description);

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
        if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException($"Refusing to load reparse point plugin '{fullPath}'.");

        var dllBytes = File.ReadAllBytes(fullPath);
        var pdbPath = Path.ChangeExtension(fullPath, ".pdb");
        byte[]? pdbBytes = File.Exists(pdbPath) && (File.GetAttributes(pdbPath) & FileAttributes.ReparsePoint) == 0
            ? File.ReadAllBytes(pdbPath)
            : null;
        var sidecarBytes = ReadSidecarBytesIfPresent(fullPath);

        var computedHash = ComputeManagedPluginBundleHash(
            fullPath,
            IsDedicatedSubfolderPath(fullPath),
            dllBytes,
            pdbBytes,
            sidecarBytes,
            out var pinnedArtifactHashes);

        if (!string.IsNullOrEmpty(fileHash) &&
            !string.Equals(computedHash, fileHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Plugin bundle hash mismatch for '{Path.GetFileName(fullPath)}'.");
        }

        var probe = ProbeMetadataFromBytes(fullPath, dllBytes, sidecarBytes, computedHash, out var sidecarId);
        var alc = new PluginAssemblyLoadContext(fullPath, pinnedArtifactHashes);
        IZenithPlugin? pluginObj = null;

        try
        {
            Assembly assembly;
            using (var dllStream = new MemoryStream(dllBytes, writable: false))
            {
                if (pdbBytes != null)
                {
                    using var pdbStream = new MemoryStream(pdbBytes, writable: false);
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
            if (!string.IsNullOrWhiteSpace(sidecarId) &&
                !string.IsNullOrWhiteSpace(attr?.Id) &&
                !string.Equals(sidecarId.Trim(), attr!.Id.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Plugin sidecar ID '{sidecarId}' does not match attribute ID '{attr.Id}'.");
            }

            var resolvedId = !string.IsNullOrWhiteSpace(sidecarId)
                ? sidecarId!.Trim()
                : (!string.IsNullOrWhiteSpace(attr?.Id) ? attr!.Id : probe.Manifest.Id);
            if (!string.Equals(resolvedId, probe.Manifest.Id, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Plugin runtime ID '{resolvedId}' does not match probed ID '{probe.Manifest.Id}'.");

            var manifest = new PluginManifest
            {
                Id = probe.Manifest.Id,
                Name = !string.IsNullOrWhiteSpace(sidecarId) ? probe.Manifest.Name : (!string.IsNullOrWhiteSpace(attr?.Name) ? attr!.Name : probe.Manifest.Name),
                Version = !string.IsNullOrWhiteSpace(sidecarId) ? probe.Manifest.Version : (!string.IsNullOrWhiteSpace(attr?.Version) ? attr!.Version : probe.Manifest.Version),
                Author = !string.IsNullOrWhiteSpace(sidecarId) ? probe.Manifest.Author : (!string.IsNullOrWhiteSpace(attr?.Author) ? attr!.Author : probe.Manifest.Author),
                Description = !string.IsNullOrWhiteSpace(sidecarId) ? probe.Manifest.Description : (!string.IsNullOrWhiteSpace(attr?.Description) ? attr!.Description : probe.Manifest.Description),
                Permissions = new List<string>(),
                RuntimeKind = PluginRuntimeKind.ManagedDll,
                SourcePath = fullPath,
                FileName = Path.GetFileName(fullPath),
                FileHash = computedHash
            };

            pluginObj = Activator.CreateInstance(pluginType) as IZenithPlugin
                ?? throw new InvalidOperationException($"Failed to instantiate plugin type '{pluginType.FullName}'.");

            pluginObj.Initialize(host);

            var schema = pluginObj.SettingsSchema?.ToList() ?? new List<PluginSettingSchema>();
            ApplySchemaDefaults(schema, host, manifest.Id);

            return new DotNetPluginInstance(alc, pluginObj, manifest, schema, onRuntimeError, (host as PluginScopedHost)?.LifecycleScope);
        }
        catch
        {
            void Cleanup()
            {
                try { pluginObj?.Dispose(); } catch (Exception ex) { LauncherLog.Warn($"[Plugins] Failed initialization cleanup: {ex.Message}"); }
                try { alc.Unload(); } finally { alc.CleanupShadowDir(); }
            }
            if (host is PluginScopedHost scoped) scoped.RollbackFailedLoad(Cleanup);
            else Cleanup();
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

    private static string? TryApplySidecarJson(
        string dllPath,
        byte[]? sidecarBytes,
        ref string id,
        ref string name,
        ref string version,
        ref string author,
        ref string description)
    {
        if (sidecarBytes == null || sidecarBytes.Length == 0)
            return null;

        var sidecarPath = Path.ChangeExtension(dllPath, ".plugin.json");
        try
        {
            using var doc = JsonDocument.Parse(sidecarBytes);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            string? sidecarId = null;
            if (root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(idEl.GetString()))
            {
                sidecarId = idEl.GetString()!;
                id = sidecarId;
            }
            if (root.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(nameEl.GetString()))
                name = nameEl.GetString()!;
            if (root.TryGetProperty("version", out var verEl) && verEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(verEl.GetString()))
                version = verEl.GetString()!;
            if (root.TryGetProperty("author", out var authEl) && authEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(authEl.GetString()))
                author = authEl.GetString()!;
            if (root.TryGetProperty("description", out var descEl) && descEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(descEl.GetString()))
                description = descEl.GetString()!;
            return sidecarId;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[DotNetPluginRuntime] Ignoring malformed sidecar '{Path.GetFileName(sidecarPath)}': {ex.Message}");
            return null;
        }
    }

    public void Dispose()
    {
    }

    internal sealed class PluginAssemblyLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;
        private readonly string _pluginDir;
        private readonly IReadOnlyDictionary<string, string> _pinnedArtifactHashes;
        private readonly string _shadowDir;

        public PluginAssemblyLoadContext(string pluginPath, IReadOnlyDictionary<string, string> pinnedArtifactHashes)
            : base(name: $"ZenithPlugin:{Path.GetFileNameWithoutExtension(pluginPath)}", isCollectible: true)
        {
            _resolver = new AssemblyDependencyResolver(pluginPath);
            _pluginDir = Path.GetDirectoryName(Path.GetFullPath(pluginPath)) ?? string.Empty;
            _pinnedArtifactHashes = pinnedArtifactHashes;
            _shadowDir = Path.GetFullPath(Path.Combine(NativeShadowRoot, $"{Environment.ProcessId}_{Guid.NewGuid():N}"));
            Unloading += _ => CleanupShadowDir();
        }

        internal void CleanupShadowDir()
        {
            ActiveShadowDirs.TryRemove(_shadowDir, out _);
            try
            {
                if (Directory.Exists(_shadowDir))
                    Directory.Delete(_shadowDir, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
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
                var bytes = ReadVerifiedArtifactBytes(resolvedPath);
                using var ms = new MemoryStream(bytes, writable: false);
                return LoadFromStream(ms);
            }

            var localCandidate = Path.Combine(_pluginDir, $"{simple}.dll");
            if (File.Exists(localCandidate))
            {
                var bytes = ReadVerifiedArtifactBytes(localCandidate);
                using var ms = new MemoryStream(bytes, writable: false);
                return LoadFromStream(ms);
            }

            return null;
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            var resolvedPath = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            if (!string.IsNullOrEmpty(resolvedPath) && File.Exists(resolvedPath))
            {
                var fullPath = Path.GetFullPath(resolvedPath);
                if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
                    throw new UnauthorizedAccessException($"Refusing to load reparse point dependency '{fullPath}'.");
                if (!_pinnedArtifactHashes.TryGetValue(fullPath, out var expectedHash))
                    throw new UnauthorizedAccessException($"Refusing to load unpinned plugin dependency '{Path.GetFileName(fullPath)}'.");

                // Shadow-copy verified bytes to a per-load temp dir under read-share lock to prevent
                // TOCTOU writes and avoid locking native DLLs inside plugins/ during uninstall/upgrade.
                Directory.CreateDirectory(_shadowDir);
                ActiveShadowDirs[_shadowDir] = 0;
                var shadowPath = Path.Combine(_shadowDir, Path.GetFileName(fullPath));
                using (var lockStream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                using (var shadowOut = new FileStream(shadowPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var buffer = new byte[65536];
                    int read;
                    while ((read = lockStream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        sha.AppendData(buffer, 0, read);
                        shadowOut.Write(buffer, 0, read);
                    }

                    var actualHash = Convert.ToHexStringLower(sha.GetHashAndReset());
                    if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                    {
                        shadowOut.Dispose();
                        try { File.Delete(shadowPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                        throw new InvalidDataException($"Plugin dependency hash mismatch for '{Path.GetFileName(fullPath)}'.");
                    }
                }

                return LoadUnmanagedDllFromPath(shadowPath);
            }

            return IntPtr.Zero;
        }

        private byte[] ReadVerifiedArtifactBytes(string artifactPath)
        {
            var fullPath = Path.GetFullPath(artifactPath);
            if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException($"Refusing to load reparse point dependency '{fullPath}'.");

            if (!_pinnedArtifactHashes.TryGetValue(fullPath, out var expectedHash))
                throw new UnauthorizedAccessException($"Refusing to load unpinned plugin dependency '{Path.GetFileName(fullPath)}'.");

            var bytes = File.ReadAllBytes(fullPath);
            var actualHash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Plugin dependency hash mismatch for '{Path.GetFileName(fullPath)}'.");

            return bytes;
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
        private volatile bool _disposed;
        private readonly object _callbacks = new();
        private readonly CancellationTokenSource _stopping = new();
        private readonly PluginLifecycleScope? _scope;
        private int _activeCallbacks;

        private sealed class CallbackLease(DotNetPluginInstance owner, IZenithPlugin plugin, IDisposable? scopeLease) : IDisposable
        {
            public IZenithPlugin Plugin { get; } = plugin;
            public void Dispose()
            {
                try { owner.EndCallback(); }
                finally { scopeLease?.Dispose(); }
            }
        }

        private CallbackLease? BeginCallback()
        {
            lock (_callbacks)
            {
                if (_disposed || _plugin == null) return null;
                var scopeLease = _scope?.TryEnter();
                if (_scope != null && scopeLease == null) return null;
                ++_activeCallbacks;
                return new CallbackLease(this, _plugin, scopeLease);
            }
        }

        private void EndCallback()
        {
            bool finish;
            lock (_callbacks) finish = --_activeCallbacks == 0 && _disposed;
            if (finish) FinishDispose();
        }

        public DotNetPluginInstance(
            PluginAssemblyLoadContext alc,
            IZenithPlugin plugin,
            PluginManifest manifest,
            IReadOnlyList<PluginSettingSchema> settingsSchema,
            Action<string, Exception> onRuntimeError,
            PluginLifecycleScope? scope = null)
        {
            _scope = scope;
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
            using var lease = BeginCallback();
            if (lease?.Plugin is not ICustomSettingsViewPlugin customViewPlugin)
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
            using var lease = BeginCallback();
            var plugin = lease?.Plugin;
            if (plugin == null)
                return context;

            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stopping.Token, _scope?.LifetimeToken ?? CancellationToken.None);
                await plugin.OnBeforeGameLaunchAsync(context, linked.Token).ConfigureAwait(false);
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
            using var lease = BeginCallback();
            var plugin = lease?.Plugin;
            if (plugin == null) return;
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
            using var lease = BeginCallback();
            var plugin = lease?.Plugin;
            if (plugin == null) return;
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
            using var lease = BeginCallback();
            var plugin = lease?.Plugin;
            if (plugin == null) return;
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
            using var lease = BeginCallback();
            var plugin = lease?.Plugin;
            if (plugin == null) return;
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
            using var lease = BeginCallback();
            var plugin = lease?.Plugin;
            if (plugin == null) return;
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
            using var lease = BeginCallback();
            var plugin = lease?.Plugin;
            if (plugin == null) return;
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
            using var lease = BeginCallback();
            var plugin = lease?.Plugin;
            if (plugin == null) return;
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
            using var lease = BeginCallback();
            var plugin = lease?.Plugin;
            if (plugin == null) return;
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
            using var lease = BeginCallback();
            var plugin = lease?.Plugin;
            if (plugin == null) return;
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
            using var lease = BeginCallback();
            var plugin = lease?.Plugin;
            if (plugin == null) return;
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
            using var lease = BeginCallback();
            var plugin = lease?.Plugin;
            if (plugin == null) return;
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
            using var lease = BeginCallback();
            var plugin = lease?.Plugin;
            if (plugin == null) return;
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
            lock (_callbacks)
            {
                if (_disposed) return;
                _disposed = true;
                // Keep cancellation and its registrations alive until the asynchronous
                // notification itself finishes, even when a callback exits concurrently.
                if (_activeCallbacks != 0) ++_activeCallbacks;
                else goto DisposeNow;
            }
            _ = CancelAndReleaseAsync();
            return;
        DisposeNow:
            FinishDispose();
        }

        private async Task CancelAndReleaseAsync()
        {
            try { await _stopping.CancelAsync().ConfigureAwait(false); }
            catch (Exception ex) { LauncherLog.Warn($"[DotNetPlugin:{Manifest.Id}] Cancellation callback: {ex.Message}"); }
            finally { EndCallback(); }
        }

        private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task DisposalCompleted => _finished.Task;

        private void FinishDispose()
        {
            try { FinishDisposeCore(); }
            finally { _finished.TrySetResult(); }
        }

        private void FinishDisposeCore()
        {
            _stopping.Dispose();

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
                alc.CleanupShadowDir();
            }
        }
    }
}
