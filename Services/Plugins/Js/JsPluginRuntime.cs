using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services.Plugins.Js;

namespace ZenithLauncher.Services.Plugins;

/// <summary>
/// Stage 1 JavaScript plugin runtime powered by Jint 4.18.1 with Acornima static AST probing.
/// CLR interop is disabled and execution constraints reset before every hook invocation.
/// </summary>
public sealed class JsPluginRuntime : IPluginRuntime
{
    public PluginRuntimeKind Kind => PluginRuntimeKind.Js;

    public bool CanHandle(string filePath) =>
        !string.IsNullOrWhiteSpace(filePath) &&
        filePath.EndsWith(".js", StringComparison.OrdinalIgnoreCase);

    public PluginMetadataProbeResult ProbeMetadata(string filePath)
    {
        var fullPath = Path.GetFullPath(filePath);
        var fileName = Path.GetFileName(fullPath);
        var fallbackId = SanitizeFallbackId(Path.GetFileNameWithoutExtension(fullPath));
        var fallbackName = Path.GetFileNameWithoutExtension(fullPath);
        var fileHash = string.Empty;

        string source;
        try
        {
            var bytes = ReadScript(fullPath);
            fileHash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            source = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        }
        catch (Exception ex)
        {
            return new PluginMetadataProbeResult
            {
                Manifest = new PluginManifest
                {
                    Id = fallbackId,
                    Name = fallbackName,
                    FileName = fileName,
                    SourcePath = fullPath,
                    FileHash = fileHash,
                    RuntimeKind = PluginRuntimeKind.Js
                },
                ParseError = ex.Message
            };
        }

        // Static AST inspection guarantees ZERO JS code runs prior to explicit user trust.
        return JsAstMetadataExtractor.Extract(source, fullPath, fileName, fallbackId, fallbackName, fileHash);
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

        var bytes = ReadScript(fullPath);
        var actualHash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (!string.IsNullOrEmpty(fileHash) &&
            !string.Equals(actualHash, fileHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Plugin file hash mismatch for '{Path.GetFileName(fullPath)}'.");
        }

        var source = Encoding.UTF8.GetString(bytes);
        if (source.Length > 0 && source[0] == '\uFEFF')
            source = source[1..];

        var fileName = Path.GetFileName(fullPath);
        var fallbackId = SanitizeFallbackId(Path.GetFileNameWithoutExtension(fullPath));
        var fallbackName = Path.GetFileNameWithoutExtension(fullPath);
        var astProbe = JsAstMetadataExtractor.Extract(source, fullPath, fileName, fallbackId, fallbackName, actualHash);
        if (!string.IsNullOrEmpty(astProbe.ParseError))
            throw new InvalidOperationException($"Plugin syntax error in '{fileName}': {astProbe.ParseError}");

        var engine = new Engine(options =>
        {
            options.Interop.Enabled = false;
            options.Interop.AllowGetType = false;
            options.Interop.AllowSystemReflection = false;
            options.LimitRecursion(64);
            options.TimeoutInterval(TimeSpan.FromSeconds(5));
            options.LimitMemory(64 * 1024 * 1024);
            options.MaxStatements(500_000);
            options.Constraints.RegexTimeout = TimeSpan.FromSeconds(1);
        });

        bool ownedByInstance = false;
        try
        {
            JsValue manifestExport = JsValue.Undefined;
            JsValue settingsExport = JsValue.Undefined;
            JsValue registerExport = JsValue.Undefined;

            engine.Constraints.Reset();
            if (JsAstMetadataExtractor.ExportKeywordRegex.IsMatch(source))
            {
                var specifier = $"plugin://{Guid.NewGuid():N}/{fileName}";
                engine.Modules.Add(specifier, source);
                var ns = engine.Modules.Import(specifier);
                manifestExport = ns.Get("manifest");
                settingsExport = ns.Get("settings");
                registerExport = ns.Get("register");

                var def = ns.Get("default");
                if (def is ObjectInstance defObj)
                {
                    if (manifestExport.IsUndefined()) manifestExport = defObj.Get("manifest");
                    if (settingsExport.IsUndefined()) settingsExport = defObj.Get("settings");
                    if (registerExport.IsUndefined()) registerExport = defObj.Get("register");
                }
            }
            else
            {
                engine.Execute(source, fullPath);
                manifestExport = engine.GetValue("manifest");
                settingsExport = engine.GetValue("settings");
                registerExport = engine.GetValue("register");
            }

            var manifest = ParseManifestFromJs(manifestExport, fullPath, fallbackId, fallbackName, actualHash);
            if (!string.Equals(manifest.Id, astProbe.Manifest.Id, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Plugin runtime manifest ID '{manifest.Id}' does not match verified AST ID '{astProbe.Manifest.Id}'.");
            }

            var settingsSchema = ParseSettingsFromJs(settingsExport);
            var configData = host.LoadPluginConfig(manifest.Id);
            ApplySchemaDefaults(settingsSchema, configData, host, manifest.Id);

            var instance = new JsPluginInstance(engine, manifest, settingsSchema, configData, host, onRuntimeError);
            ownedByInstance = true;
            try
            {
                if (!JsPluginInstance.IsNullOrUndef(registerExport))
                {
                    instance.ExecuteLocked(() => engine.Call(registerExport, JsApiBuilder.Build(instance)));
                }
            }
            catch
            {
                if (host is PluginScopedHost scoped) scoped.RollbackFailedLoad(instance.Dispose);
                else instance.Dispose();
                throw;
            }

            return instance;
        }
        catch
        {
            if (!ownedByInstance) engine.Dispose();
            throw;
        }
    }

    internal const int MaxScriptBytes = 4 * 1024 * 1024;

    private static byte[] ReadScript(string path)
    {
        using var stream = File.OpenRead(path);
        var length = stream.Length;
        if (length > MaxScriptBytes)
            throw new InvalidDataException($"Plugin script exceeds the {MaxScriptBytes} byte limit.");
        var bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1)
            throw new IOException("Plugin changed during discovery.");
        return bytes;
    }

    internal static bool MatchesCachedScript(string path, string expectedHash)
    {
        try
        {
            return !string.IsNullOrEmpty(expectedHash) &&
                string.Equals(Convert.ToHexStringLower(SHA256.HashData(ReadScript(path))), expectedHash, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }

    public static string ComputeFileSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    public static string SanitizeFallbackId(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "plugin";

        var sb = new StringBuilder(name.Length);
        foreach (var ch in name.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch) || ch is '-' or '_')
                sb.Append(ch);
            else if (char.IsWhiteSpace(ch) || ch == '.')
                sb.Append('-');
        }

        var cleaned = sb.ToString().Trim('-');
        return string.IsNullOrWhiteSpace(cleaned) ? "plugin" : cleaned;
    }

    private static PluginManifest ParseManifestFromJs(
        JsValue val,
        string fullPath,
        string fallbackId,
        string fallbackName,
        string fileHash)
    {
        var id = fallbackId;
        var name = fallbackName;
        var version = "1.0.0";
        var author = string.Empty;
        var description = string.Empty;
        var permissions = new List<string>();

        if (val is ObjectInstance obj)
        {
            var rawId = JsPluginInstance.ReadJsString(obj.Get("id"));
            if (!string.IsNullOrWhiteSpace(rawId)) id = rawId;

            var rawName = JsPluginInstance.ReadJsString(obj.Get("name"));
            if (!string.IsNullOrWhiteSpace(rawName)) name = rawName;

            var rawVersion = JsPluginInstance.ReadJsString(obj.Get("version"));
            if (!string.IsNullOrWhiteSpace(rawVersion)) version = rawVersion;

            var rawAuthor = JsPluginInstance.ReadJsString(obj.Get("author"));
            if (!string.IsNullOrWhiteSpace(rawAuthor)) author = rawAuthor;

            var rawDesc = JsPluginInstance.ReadJsString(obj.Get("description"));
            if (!string.IsNullOrWhiteSpace(rawDesc)) description = rawDesc;

            var rawPerms = obj.Get("permissions");
            if (!JsPluginInstance.IsNullOrUndef(rawPerms) && rawPerms.IsArray())
            {
                foreach (var p in rawPerms.AsArray())
                {
                    if (p.IsString())
                        permissions.Add(p.AsString());
                }
            }
        }

        return new PluginManifest
        {
            Id = id,
            Name = name,
            Version = version,
            Author = author,
            Description = description,
            Permissions = PluginPermissions.Normalize(permissions),
            RuntimeKind = PluginRuntimeKind.Js,
            SourcePath = fullPath,
            FileName = Path.GetFileName(fullPath),
            FileHash = fileHash
        };
    }

    private static IReadOnlyList<PluginSettingSchema> ParseSettingsFromJs(JsValue val)
    {
        if (JsPluginInstance.IsNullOrUndef(val) || !val.IsArray())
            return Array.Empty<PluginSettingSchema>();

        var arr = val.AsArray();
        var list = new List<PluginSettingSchema>();
        foreach (var item in arr)
        {
            if (item is not ObjectInstance obj)
                continue;

            var key = JsPluginInstance.ReadJsString(obj.Get("key"));
            if (string.IsNullOrWhiteSpace(key))
                continue;

            var kind = JsAstMetadataExtractor.ParseSettingKind(JsPluginInstance.ReadJsString(obj.Get("type")));
            var title = JsPluginInstance.ReadJsString(obj.Get("title")) ?? key;
            var description = JsPluginInstance.ReadJsString(obj.Get("description"));
            var buttonText = JsPluginInstance.ReadJsString(obj.Get("buttonText"));
            var min = JsPluginInstance.ReadJsNumber(obj.Get("min"));
            var max = JsPluginInstance.ReadJsNumber(obj.Get("max"));
            var step = JsPluginInstance.ReadJsNumber(obj.Get("step"));

            var defVal = obj.Get("defaultValue");
            if (defVal.IsUndefined())
                defVal = obj.Get("default");
            var clrDefault = JsPluginInstance.IsNullOrUndef(defVal) ? null : defVal.ToObject();

            var options = new List<string>();
            var rawOpts = obj.Get("options");
            if (!JsPluginInstance.IsNullOrUndef(rawOpts) && rawOpts.IsArray())
            {
                foreach (var opt in rawOpts.AsArray())
                {
                    var s = JsPluginInstance.IsNullOrUndef(opt) ? null : opt.ToString();
                    if (!string.IsNullOrEmpty(s))
                        options.Add(s);
                }
            }

            list.Add(new PluginSettingSchema
            {
                Key = key,
                Kind = kind,
                Title = title,
                Description = description,
                DefaultValue = clrDefault,
                Min = min,
                Max = max,
                Step = step,
                Options = options,
                ButtonText = buttonText
            });
        }

        return list;
    }

    private static void ApplySchemaDefaults(
        IReadOnlyList<PluginSettingSchema> schema,
        Dictionary<string, JsonElement> config,
        IPluginHost host,
        string pluginId)
    {
        var modified = false;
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

    public void Dispose()
    {
    }
}
