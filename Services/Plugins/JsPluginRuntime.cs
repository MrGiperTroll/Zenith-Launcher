using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Acornima;
using Acornima.Ast;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins;

/// <summary>
/// Stage 1 JavaScript plugin runtime powered by Jint 4.18.1 with Acornima static AST probing.
/// CLR interop is disabled and execution constraints reset before every hook invocation.
/// </summary>
public sealed class JsPluginRuntime : IPluginRuntime
{
    private static readonly Regex ExportKeywordRegex = new(@"(^|\s)(export|import)\b", RegexOptions.Compiled);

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
        var fileHash = ComputeFileSha256(fullPath);

        string source;
        try
        {
            source = File.ReadAllText(fullPath, Encoding.UTF8);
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
        Acornima.Ast.Program program;
        try
        {
            var parser = new Parser();
            try
            {
                program = parser.ParseModule(source);
            }
            catch (ParseErrorException) when (!ExportKeywordRegex.IsMatch(source))
            {
                program = new Parser().ParseScript(source);
            }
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

        var id = fallbackId;
        var name = fallbackName;
        var version = "1.0.0";
        var author = string.Empty;
        var description = string.Empty;
        var permissions = new List<string>();
        var settings = new List<PluginSettingSchema>();

        foreach (var stmt in program.Body)
        {
            VariableDeclaration? varDecl = stmt switch
            {
                ExportNamedDeclaration { Declaration: VariableDeclaration vd } => vd,
                VariableDeclaration vd => vd,
                _ => null
            };

            if (varDecl != null)
            {
                foreach (var declarator in varDecl.Declarations)
                {
                    if (declarator.Id is not Identifier ident)
                        continue;

                    if (ident.Name == "manifest" && declarator.Init is ObjectExpression objExpr)
                    {
                        ExtractManifestFromAst(objExpr, ref id, ref name, ref version, ref author, ref description, permissions);
                    }
                    else if (ident.Name == "settings" && declarator.Init is ArrayExpression arrExpr)
                    {
                        ExtractSettingsFromAst(arrExpr, settings);
                    }
                }
            }
            else if (stmt is ExportDefaultDeclaration { Declaration: ObjectExpression defObj })
            {
                foreach (var node in defObj.Properties)
                {
                    if (node is not ObjectProperty prop)
                        continue;
                    var key = GetPropertyKeyName(prop.Key);
                    if (key == "manifest" && prop.Value is ObjectExpression manifestObj)
                        ExtractManifestFromAst(manifestObj, ref id, ref name, ref version, ref author, ref description, permissions);
                    else if (key == "settings" && prop.Value is ArrayExpression settingsArr)
                        ExtractSettingsFromAst(settingsArr, settings);
                }
            }
        }

        return new PluginMetadataProbeResult
        {
            Manifest = new PluginManifest
            {
                Id = string.IsNullOrWhiteSpace(id) ? fallbackId : id,
                Name = string.IsNullOrWhiteSpace(name) ? fallbackName : name,
                Version = string.IsNullOrWhiteSpace(version) ? "1.0.0" : version,
                Author = author,
                Description = description,
                Permissions = PluginPermissions.Normalize(permissions),
                RuntimeKind = PluginRuntimeKind.Js,
                SourcePath = fullPath,
                FileName = fileName,
                FileHash = fileHash
            },
            SettingsSchema = settings
        };
    }

    public IPluginInstance Load(
        string filePath,
        string fileHash,
        IPluginHost host,
        Action<string, Exception> onRuntimeError)
    {
        var fullPath = Path.GetFullPath(filePath);
        var source = File.ReadAllText(fullPath, Encoding.UTF8);
        var fallbackId = SanitizeFallbackId(Path.GetFileNameWithoutExtension(fullPath));
        var fallbackName = Path.GetFileNameWithoutExtension(fullPath);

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

        try
        {
            JsValue manifestExport = JsValue.Undefined;
            JsValue settingsExport = JsValue.Undefined;
            JsValue registerExport = JsValue.Undefined;

            engine.Constraints.Reset();
            if (ExportKeywordRegex.IsMatch(source))
            {
                var specifier = $"plugin://{Guid.NewGuid():N}/{Path.GetFileName(fullPath)}";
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

            var manifest = ParseManifestFromJs(manifestExport, fullPath, fallbackId, fallbackName, fileHash);
            var settingsSchema = ParseSettingsFromJs(settingsExport);
            var configData = host.LoadPluginConfig(manifest.Id);
            ApplySchemaDefaults(settingsSchema, configData, host, manifest.Id);

            var instance = new JsPluginInstance(engine, manifest, settingsSchema, configData, host, onRuntimeError);
            if (!IsNullOrUndef(registerExport))
            {
                engine.Constraints.Reset();
                engine.Call(registerExport, instance.BuildApiObject());
            }

            return instance;
        }
        catch
        {
            engine.Dispose();
            throw;
        }
    }

    public static string ComputeFileSha256(string filePath)
    {
        var bytes = File.ReadAllBytes(filePath);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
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

    private static bool IsNullOrUndef(JsValue val) => val.IsNull() || val.IsUndefined();

    private static JsValue ArgAt(JsValue[] args, int index) =>
        index >= 0 && index < args.Length ? args[index] : JsValue.Undefined;

    private static JsBoolean ToJsBool(bool value) => value ? JsBoolean.True : JsBoolean.False;

    private static void ExtractManifestFromAst(
        ObjectExpression obj,
        ref string id,
        ref string name,
        ref string version,
        ref string author,
        ref string description,
        List<string> permissions)
    {
        foreach (var node in obj.Properties)
        {
            if (node is not ObjectProperty prop)
                continue;
            var key = GetPropertyKeyName(prop.Key);
            if (key == null)
                continue;

            if (key == "permissions" && prop.Value is ArrayExpression permsArr)
            {
                foreach (var item in permsArr.Elements)
                {
                    var perm = TryGetAstString(item);
                    if (!string.IsNullOrWhiteSpace(perm))
                        permissions.Add(perm);
                }
                continue;
            }

            var str = TryGetAstString(prop.Value);
            if (str == null)
                continue;

            switch (key)
            {
                case "id": id = str; break;
                case "name": name = str; break;
                case "version": version = str; break;
                case "author": author = str; break;
                case "description": description = str; break;
            }
        }
    }

    private static void ExtractSettingsFromAst(ArrayExpression arr, List<PluginSettingSchema> target)
    {
        foreach (var el in arr.Elements)
        {
            if (el is not ObjectExpression obj)
                continue;

            string key = string.Empty;
            string typeStr = "string";
            string title = string.Empty;
            string? description = null;
            object? defaultValue = null;
            double? min = null;
            double? max = null;
            double? step = null;
            string? buttonText = null;
            var options = new List<string>();

            foreach (var propNode in obj.Properties)
            {
                if (propNode is not ObjectProperty prop)
                    continue;

                var propKey = GetPropertyKeyName(prop.Key);
                switch (propKey)
                {
                    case "key": key = TryGetAstString(prop.Value) ?? string.Empty; break;
                    case "type": typeStr = TryGetAstString(prop.Value) ?? "string"; break;
                    case "title": title = TryGetAstString(prop.Value) ?? string.Empty; break;
                    case "description": description = TryGetAstString(prop.Value); break;
                    case "buttonText": buttonText = TryGetAstString(prop.Value); break;
                    case "defaultValue":
                    case "default":
                        defaultValue = TryGetAstLiteralObject(prop.Value);
                        break;
                    case "min": min = TryGetAstNumber(prop.Value); break;
                    case "max": max = TryGetAstNumber(prop.Value); break;
                    case "step": step = TryGetAstNumber(prop.Value); break;
                    case "options":
                        if (prop.Value is ArrayExpression optArr)
                        {
                            foreach (var optEl in optArr.Elements)
                            {
                                var s = TryGetAstString(optEl);
                                if (!string.IsNullOrEmpty(s))
                                    options.Add(s);
                            }
                        }
                        break;
                }
            }

            if (string.IsNullOrWhiteSpace(key))
                continue;

            target.Add(new PluginSettingSchema
            {
                Key = key,
                Kind = ParseSettingKind(typeStr),
                Title = string.IsNullOrWhiteSpace(title) ? key : title,
                Description = description,
                DefaultValue = defaultValue,
                Min = min,
                Max = max,
                Step = step,
                Options = options,
                ButtonText = buttonText
            });
        }
    }

    private static string? GetPropertyKeyName(Expression key) => key switch
    {
        Identifier ident => ident.Name,
        StringLiteral lit => lit.Value,
        _ => null
    };

    private static string? TryGetAstString(Node? node) => node switch
    {
        StringLiteral s => s.Value,
        _ => null
    };

    private static double? TryGetAstNumber(Node? node) => node switch
    {
        NumericLiteral n => n.Value,
        UnaryExpression { Operator: Operator.UnaryNegation, Argument: NumericLiteral n } => -n.Value,
        _ => null
    };

    private static object? TryGetAstLiteralObject(Node? node) => node switch
    {
        BooleanLiteral b => b.Value,
        StringLiteral s => s.Value,
        NumericLiteral n => n.Value,
        UnaryExpression { Operator: Operator.UnaryNegation, Argument: NumericLiteral n } => -n.Value,
        _ => null
    };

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
            var rawId = ReadJsString(obj.Get("id"));
            if (!string.IsNullOrWhiteSpace(rawId)) id = rawId;

            var rawName = ReadJsString(obj.Get("name"));
            if (!string.IsNullOrWhiteSpace(rawName)) name = rawName;

            var rawVersion = ReadJsString(obj.Get("version"));
            if (!string.IsNullOrWhiteSpace(rawVersion)) version = rawVersion;

            var rawAuthor = ReadJsString(obj.Get("author"));
            if (!string.IsNullOrWhiteSpace(rawAuthor)) author = rawAuthor;

            var rawDesc = ReadJsString(obj.Get("description"));
            if (!string.IsNullOrWhiteSpace(rawDesc)) description = rawDesc;

            var rawPerms = obj.Get("permissions");
            if (!IsNullOrUndef(rawPerms) && rawPerms.IsArray())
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
        if (IsNullOrUndef(val) || !val.IsArray())
            return Array.Empty<PluginSettingSchema>();

        var arr = val.AsArray();
        var list = new List<PluginSettingSchema>();
        foreach (var item in arr)
        {
            if (item is not ObjectInstance obj)
                continue;

            var key = ReadJsString(obj.Get("key"));
            if (string.IsNullOrWhiteSpace(key))
                continue;

            var kind = ParseSettingKind(ReadJsString(obj.Get("type")));
            var title = ReadJsString(obj.Get("title")) ?? key;
            var description = ReadJsString(obj.Get("description"));
            var buttonText = ReadJsString(obj.Get("buttonText"));
            var min = ReadJsNumber(obj.Get("min"));
            var max = ReadJsNumber(obj.Get("max"));
            var step = ReadJsNumber(obj.Get("step"));

            var defVal = obj.Get("defaultValue");
            if (defVal.IsUndefined())
                defVal = obj.Get("default");
            var clrDefault = IsNullOrUndef(defVal) ? null : defVal.ToObject();

            var options = new List<string>();
            var rawOpts = obj.Get("options");
            if (!IsNullOrUndef(rawOpts) && rawOpts.IsArray())
            {
                foreach (var opt in rawOpts.AsArray())
                {
                    var s = IsNullOrUndef(opt) ? null : opt.ToString();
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

    private static PluginSettingKind ParseSettingKind(string? raw) => (raw ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "bool" or "boolean" or "toggle" => PluginSettingKind.Bool,
        "number" or "int" or "float" => PluginSettingKind.Number,
        "select" or "enum" or "dropdown" => PluginSettingKind.Select,
        "button" or "action" => PluginSettingKind.Button,
        _ => PluginSettingKind.String
    };

    private static string? ReadJsString(JsValue v) =>
        v.IsString() ? v.AsString() : null;

    private static double? ReadJsNumber(JsValue v) =>
        v.IsNumber() ? v.AsNumber() : null;

    public void Dispose()
    {
    }

    private sealed class JsPluginInstance : IPluginInstance
    {
        private readonly object _engineLock = new();
        private readonly Engine _engine;
        private readonly IPluginHost _host;
        private readonly Dictionary<string, JsonElement> _configData;
        private readonly Action<string, Exception> _onRuntimeError;

        private readonly List<JsValue> _beforeLaunchHandlers = new();
        private readonly List<JsValue> _gameLaunchedHandlers = new();
        private readonly List<JsValue> _gameExitedHandlers = new();
        private readonly List<JsValue> _logReceivedHandlers = new();
        private readonly List<JsValue> _instanceCreatedHandlers = new();
        private readonly List<JsValue> _instanceDeletedHandlers = new();
        private readonly List<JsValue> _settingChangedHandlers = new();
        private readonly Dictionary<string, JsValue> _settingButtonHandlers = new(StringComparer.Ordinal);
        private readonly List<PluginProfileActionDefinition> _profileActions = new();
        private bool _disposed;

        public JsPluginInstance(
            Engine engine,
            PluginManifest manifest,
            IReadOnlyList<PluginSettingSchema> settingsSchema,
            Dictionary<string, JsonElement> configData,
            IPluginHost host,
            Action<string, Exception> onRuntimeError)
        {
            _engine = engine;
            Manifest = manifest;
            SettingsSchema = settingsSchema;
            _configData = configData;
            _host = host;
            _onRuntimeError = onRuntimeError;
        }

        public PluginManifest Manifest { get; }
        public IReadOnlyList<PluginSettingSchema> SettingsSchema { get; }
        public IReadOnlyList<PluginProfileActionDefinition> ProfileActions => _profileActions;
        public bool SubscribesToLogReceived => _logReceivedHandlers.Count > 0;

        private ClrFunction HostFn(string name, Func<JsValue, JsValue[], JsValue> body) =>
            new(_engine, name, (thisObj, fnArgs) =>
            {
                try
                {
                    return body(thisObj, fnArgs);
                }
                catch (Exception ex) when (ex is not JavaScriptException and not JintException and not OperationCanceledException)
                {
                    throw new JavaScriptException(_engine.Intrinsics.Error, ex.Message);
                }
            });

        public JsObject BuildApiObject()
        {
            var api = new JsObject(_engine);

            void Subscribe(List<JsValue> list, JsValue fn)
            {
                if (!IsNullOrUndef(fn))
                    list.Add(fn);
            }

            var onBeforeLaunchFn = new ClrFunction(_engine, "onBeforeGameLaunch", (_, args) =>
            {
                Subscribe(_beforeLaunchHandlers, ArgAt(args, 0));
                return JsValue.Undefined;
            });
            var onGameLaunchedFn = new ClrFunction(_engine, "onGameLaunched", (_, args) =>
            {
                Subscribe(_gameLaunchedHandlers, ArgAt(args, 0));
                return JsValue.Undefined;
            });
            var onGameExitedFn = new ClrFunction(_engine, "onGameExited", (_, args) =>
            {
                Subscribe(_gameExitedHandlers, ArgAt(args, 0));
                return JsValue.Undefined;
            });
            var onLogReceivedFn = new ClrFunction(_engine, "onLogReceived", (_, args) =>
            {
                Subscribe(_logReceivedHandlers, ArgAt(args, 0));
                return JsValue.Undefined;
            });
            var onInstanceCreatedFn = new ClrFunction(_engine, "onInstanceCreated", (_, args) =>
            {
                Subscribe(_instanceCreatedHandlers, ArgAt(args, 0));
                return JsValue.Undefined;
            });
            var onInstanceDeletedFn = new ClrFunction(_engine, "onInstanceDeleted", (_, args) =>
            {
                Subscribe(_instanceDeletedHandlers, ArgAt(args, 0));
                return JsValue.Undefined;
            });
            var onSettingChangedFn = new ClrFunction(_engine, "onSettingChanged", (_, args) =>
            {
                Subscribe(_settingChangedHandlers, ArgAt(args, 0));
                return JsValue.Undefined;
            });
            var onSettingButtonFn = new ClrFunction(_engine, "onSettingButton", (_, args) =>
            {
                var arg0 = ArgAt(args, 0);
                var key = arg0.IsString() ? arg0.AsString() : string.Empty;
                var cb = ArgAt(args, 1);
                if (!string.IsNullOrWhiteSpace(key) && !IsNullOrUndef(cb))
                    _settingButtonHandlers[key] = cb;
                return JsValue.Undefined;
            });

            api.Set("onBeforeGameLaunch", onBeforeLaunchFn);
            api.Set("onGameLaunched", onGameLaunchedFn);
            api.Set("onGameExited", onGameExitedFn);
            api.Set("onLogReceived", onLogReceivedFn);
            api.Set("onInstanceCreated", onInstanceCreatedFn);
            api.Set("onInstanceDeleted", onInstanceDeletedFn);
            api.Set("onSettingChanged", onSettingChangedFn);
            api.Set("onSettingButton", onSettingButtonFn);

            var eventsObj = new JsObject(_engine);
            eventsObj.Set("onBeforeGameLaunch", onBeforeLaunchFn);
            eventsObj.Set("onGameLaunched", onGameLaunchedFn);
            eventsObj.Set("onGameExited", onGameExitedFn);
            eventsObj.Set("onLogReceived", onLogReceivedFn);
            eventsObj.Set("onInstanceCreated", onInstanceCreatedFn);
            eventsObj.Set("onInstanceDeleted", onInstanceDeletedFn);
            eventsObj.Set("onSettingChanged", onSettingChangedFn);
            eventsObj.Set("onSettingButton", onSettingButtonFn);
            api.Set("events", eventsObj);

            var registerActionFn = new ClrFunction(_engine, "registerProfileAction", (_, args) =>
            {
                RegisterProfileActionFromJs(args);
                return JsValue.Undefined;
            });
            api.Set("registerProfileAction", registerActionFn);

            // api.config
            var configObj = new JsObject(_engine);
            configObj.Set("get", HostFn("get", (_, args) =>
            {
                var arg0 = ArgAt(args, 0);
                var key = arg0.IsString() ? arg0.AsString() : string.Empty;
                if (string.IsNullOrWhiteSpace(key))
                    return JsValue.Undefined;

                if (_configData.TryGetValue(key, out var elem))
                    return JsonElementToJsValue(elem);

                return args.Length > 1 ? ArgAt(args, 1) : JsValue.Undefined;
            }));
            configObj.Set("set", HostFn("set", (_, args) =>
            {
                var arg0 = ArgAt(args, 0);
                var key = arg0.IsString() ? arg0.AsString() : string.Empty;
                if (string.IsNullOrWhiteSpace(key))
                    return JsValue.Undefined;

                var elem = JsValueToJsonElement(ArgAt(args, 1));
                _configData[key] = elem;
                _host.SavePluginConfig(Manifest.Id, _configData);
                _host.NotifyConfigUpdated(Manifest.Id, key, elem);
                return JsValue.Undefined;
            }));
            configObj.Set("getAll", HostFn("getAll", (_, _) =>
            {
                var all = new JsObject(_engine);
                foreach (var kv in _configData)
                    all.Set(kv.Key, JsonElementToJsValue(kv.Value));
                return all;
            }));
            api.Set("config", configObj);

            // api.launcher / api.profiles / api.account / api.accounts
            var launcherObj = new JsObject(_engine);
            launcherObj.Set("version", _host.LauncherVersion);
            launcherObj.Set("pluginsDir", _host.PluginsDirectory);
            var getInstancesFn = new ClrFunction(_engine, "getInstances", (_, _) =>
                new JsArray(_engine, _host.GetInstances().Select(ToJsInstanceObject).ToArray<JsValue>()));
            var getSelectedFn = new ClrFunction(_engine, "getSelectedInstance", (_, _) =>
            {
                var sel = _host.GetSelectedInstance();
                return sel == null ? JsValue.Null : ToJsInstanceObject(sel);
            });
            var getByIdFn = new ClrFunction(_engine, "getInstance", (_, args) =>
            {
                var arg0 = ArgAt(args, 0);
                var id = arg0.IsString() ? arg0.AsString() : string.Empty;
                var inst = _host.GetInstanceById(id);
                return inst == null ? JsValue.Null : ToJsInstanceObject(inst);
            });
            var getActiveAccountFn = new ClrFunction(_engine, "getActiveAccount", (_, _) =>
            {
                var acc = _host.GetActiveAccount();
                if (acc == null) return JsValue.Null;
                var obj = new JsObject(_engine);
                obj.Set("username", acc.Username);
                obj.Set("accountType", acc.AccountType);
                return obj;
            });

            launcherObj.Set("getInstances", getInstancesFn);
            launcherObj.Set("getSelectedInstance", getSelectedFn);
            launcherObj.Set("getInstance", getByIdFn);
            launcherObj.Set("getActiveAccount", getActiveAccountFn);
            api.Set("launcher", launcherObj);

            var profilesObj = new JsObject(_engine);
            profilesObj.Set("list", getInstancesFn);
            profilesObj.Set("getSelected", getSelectedFn);
            profilesObj.Set("getById", getByIdFn);
            api.Set("profiles", profilesObj);

            var accountObj = new JsObject(_engine);
            accountObj.Set("getActive", getActiveAccountFn);
            api.Set("account", accountObj);

            // Elevated capability: accounts.manage
            var accountsObj = new JsObject(_engine);
            accountsObj.Set("list", HostFn("list", (_, _) =>
                new JsArray(_engine, _host.ListAccounts().Select(ToJsAccountListObject).ToArray<JsValue>())));
            accountsObj.Set("addOffline", HostFn("addOffline", (_, args) =>
            {
                var arg0 = ArgAt(args, 0);
                var username = IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
                return ToJsAccountListObject(_host.AddOfflineAccount(username));
            }));
            accountsObj.Set("setActive", HostFn("setActive", (_, args) =>
            {
                var arg0 = ArgAt(args, 0);
                var target = IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
                return ToJsBool(_host.SetActiveAccount(target));
            }));
            accountsObj.Set("removeOffline", HostFn("removeOffline", (_, args) =>
            {
                var arg0 = ArgAt(args, 0);
                var target = IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
                return ToJsBool(_host.RemoveOfflineAccount(target));
            }));
            api.Set("accounts", accountsObj);

            // api.ui (base)
            var uiObj = new JsObject(_engine);
            var copyTextFn = new ClrFunction(_engine, "copyText", (_, args) =>
            {
                var arg0 = ArgAt(args, 0);
                var text = IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
                _host.CopyTextToClipboard(text);
                return JsValue.Undefined;
            });
            uiObj.Set("showToast", new ClrFunction(_engine, "showToast", (_, args) =>
            {
                var arg0 = ArgAt(args, 0);
                var msg = IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
                _host.ShowToast(msg);
                return JsValue.Undefined;
            }));
            uiObj.Set("showDialog", new ClrFunction(_engine, "showDialog", (_, args) =>
            {
                var arg0 = ArgAt(args, 0);
                var arg1 = ArgAt(args, 1);
                var title = IsNullOrUndef(arg0) ? Manifest.Name : arg0.ToString();
                var msg = IsNullOrUndef(arg1) ? string.Empty : arg1.ToString();
                _host.ShowDialog(title, msg);
                return JsValue.Undefined;
            }));
            uiObj.Set("copyText", copyTextFn);
            uiObj.Set("copyToClipboard", copyTextFn);
            uiObj.Set("addProfileMenuItem", registerActionFn);
            api.Set("ui", uiObj);

            // api.log
            var logObj = new JsObject(_engine);
            logObj.Set("info", new ClrFunction(_engine, "info", (_, args) =>
            {
                var arg0 = ArgAt(args, 0);
                _host.LogInfo(Manifest.Id, IsNullOrUndef(arg0) ? string.Empty : arg0.ToString());
                return JsValue.Undefined;
            }));
            logObj.Set("warn", new ClrFunction(_engine, "warn", (_, args) =>
            {
                var arg0 = ArgAt(args, 0);
                _host.LogWarn(Manifest.Id, IsNullOrUndef(arg0) ? string.Empty : arg0.ToString());
                return JsValue.Undefined;
            }));
            logObj.Set("error", new ClrFunction(_engine, "error", (_, args) =>
            {
                var arg0 = ArgAt(args, 0);
                _host.LogError(Manifest.Id, IsNullOrUndef(arg0) ? string.Empty : arg0.ToString());
                return JsValue.Undefined;
            }));
            api.Set("log", logObj);

            // api.http (requires capability: network)
            var httpObj = new JsObject(_engine);
            httpObj.Set("get", HostFn("get", (_, args) =>
            {
                var arg0 = ArgAt(args, 0);
                var url = IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
                return new JsString(_host.HttpGetText(url));
            }));
            httpObj.Set("postJson", HostFn("postJson", (_, args) =>
            {
                var arg0 = ArgAt(args, 0);
                var url = IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
                var bodyArg = ArgAt(args, 1);
                var bodyJson = bodyArg.IsString()
                    ? bodyArg.AsString()
                    : new Jint.Native.Json.JsonSerializer(_engine).Serialize(bodyArg).ToString();
                return new JsString(_host.HttpPostJson(url, bodyJson));
            }));
            api.Set("http", httpObj);

            // api.fs (base inside own plugin folder; fs.instances / fs.full enforced in host)
            var fsObj = new JsObject(_engine);
            fsObj.Set("dataDir", HostFn("dataDir", (_, _) =>
                new JsString(_host.GetPluginDataDir(Manifest.Id))));
            fsObj.Set("exists", HostFn("exists", (_, args) =>
            {
                var arg0 = ArgAt(args, 0);
                return ToJsBool(_host.FileExists(IsNullOrUndef(arg0) ? string.Empty : arg0.ToString()));
            }));
            fsObj.Set("dirExists", HostFn("dirExists", (_, args) =>
            {
                var arg0 = ArgAt(args, 0);
                return ToJsBool(_host.DirectoryExists(IsNullOrUndef(arg0) ? string.Empty : arg0.ToString()));
            }));
            fsObj.Set("readText", HostFn("readText", (_, args) =>
            {
                var arg0 = ArgAt(args, 0);
                return new JsString(_host.ReadFileText(IsNullOrUndef(arg0) ? string.Empty : arg0.ToString()));
            }));
            fsObj.Set("writeText", HostFn("writeText", (_, args) =>
            {
                var arg0 = ArgAt(args, 0);
                var arg1 = ArgAt(args, 1);
                var path = IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
                var content = IsNullOrUndef(arg1) ? string.Empty : arg1.ToString();
                _host.WriteFileText(path, content);
                return JsValue.Undefined;
            }));
            fsObj.Set("createDir", HostFn("createDir", (_, args) =>
            {
                var arg0 = ArgAt(args, 0);
                _host.CreateDirectory(IsNullOrUndef(arg0) ? string.Empty : arg0.ToString());
                return JsValue.Undefined;
            }));
            fsObj.Set("copyDir", HostFn("copyDir", (_, args) =>
            {
                var arg0 = ArgAt(args, 0);
                var arg1 = ArgAt(args, 1);
                var src = IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
                var dst = IsNullOrUndef(arg1) ? string.Empty : arg1.ToString();
                var overwrite = args.Length < 3 || TypeConverter.ToBoolean(ArgAt(args, 2));
                _host.CopyDirectory(src, dst, overwrite);
                return JsValue.Undefined;
            }));
            fsObj.Set("zipDir", HostFn("zipDir", (_, args) =>
            {
                var arg0 = ArgAt(args, 0);
                var arg1 = ArgAt(args, 1);
                var src = IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
                var zipPath = IsNullOrUndef(arg1) ? string.Empty : arg1.ToString();
                _host.ZipDirectory(src, zipPath);
                return JsValue.Undefined;
            }));
            fsObj.Set("listDir", HostFn("listDir", (_, args) =>
            {
                var arg0 = ArgAt(args, 0);
                var path = IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
                var entries = _host.ListDirectory(path).Select(e => (JsValue)new JsString(e)).ToArray();
                return new JsArray(_engine, entries);
            }));
            fsObj.Set("join", HostFn("join", (_, args) =>
            {
                var parts = args.Where(a => !IsNullOrUndef(a)).Select(a => a.ToString()).ToArray();
                return parts.Length == 0 ? new JsString(string.Empty) : new JsString(Path.Combine(parts));
            }));
            api.Set("fs", fsObj);

            return api;
        }

        private void RegisterProfileActionFromJs(JsValue[] args)
        {
            string? actionId = null;
            string? title = null;
            JsValue callback = JsValue.Undefined;

            if (args.Length >= 1 && args[0] is ObjectInstance defObj)
            {
                actionId = ReadJsString(defObj.Get("id"));
                title = ReadJsString(defObj.Get("title"));
                callback = defObj.Get("run");
                if (callback.IsUndefined()) callback = defObj.Get("handler");
                if (callback.IsUndefined()) callback = defObj.Get("onClick");
            }
            else if (args.Length >= 2)
            {
                title = ReadJsString(args[0]);
                actionId = SanitizeFallbackId(title ?? "action");
                callback = args[1];
            }

            if (string.IsNullOrWhiteSpace(title) || IsNullOrUndef(callback))
                return;

            var safeTitle = title!;
            var finalId = string.IsNullOrWhiteSpace(actionId) ? SanitizeFallbackId(safeTitle) : actionId;
            var capturedCallback = callback;

            _profileActions.Add(new PluginProfileActionDefinition
            {
                PluginId = Manifest.Id,
                ActionId = finalId,
                Title = safeTitle,
                ExecuteAsync = instance => Task.Run(() =>
                {
                    lock (_engineLock)
                    {
                        if (_disposed) return;
                        try
                        {
                            _engine.Constraints.Reset();
                            var instObj = ToJsInstanceObject(PluginInstanceMapper.FromModel(instance));
                            _engine.Call(capturedCallback, new JsValue[] { instObj });
                        }
                        catch (Exception ex)
                        {
                            _onRuntimeError(Manifest.Id, ex);
                        }
                    }
                })
            });
        }

        public Task<BeforeLaunchContext> InvokeBeforeGameLaunchAsync(BeforeLaunchContext context, CancellationToken ct = default)
        {
            if (_beforeLaunchHandlers.Count == 0)
                return Task.FromResult(context);

            return Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                lock (_engineLock)
                {
                    if (_disposed)
                        return context;

                    var info = context.Instance;
                    foreach (var cb in _beforeLaunchHandlers)
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            _engine.Constraints.Reset();
                            var ctxObj = new JsObject(_engine);
                            var jvmArray = new JsArray(_engine, context.ExtraJvmArgs.Select(a => (JsValue)new JsString(a)).ToArray());

                            ctxObj.Set("instance", ToJsInstanceObject(info));
                            ctxObj.Set("extraJvmArgs", jvmArray);
                            ctxObj.Set("cancel", ToJsBool(context.Cancel));
                            ctxObj.Set("cancelReason", new JsString(context.CancelReason ?? string.Empty));
                            ctxObj.Set("addJvmArg", new ClrFunction(_engine, "addJvmArg", (_, fnArgs) =>
                            {
                                var val0 = ArgAt(fnArgs, 0);
                                var val = IsNullOrUndef(val0) ? null : val0.ToString();
                                if (!string.IsNullOrWhiteSpace(val))
                                    jvmArray.Push(new JsString(val));
                                return JsValue.Undefined;
                            }));

                            _engine.Call(cb, new JsValue[] { ctxObj });

                            context.Cancel = TypeConverter.ToBoolean(ctxObj.Get("cancel"));
                            var reasonVal = ctxObj.Get("cancelReason");
                            if (!IsNullOrUndef(reasonVal))
                            {
                                var reasonStr = reasonVal.ToString();
                                if (!string.IsNullOrWhiteSpace(reasonStr))
                                    context.CancelReason = reasonStr;
                            }

                            var updatedArgs = ctxObj.Get("extraJvmArgs");
                            context.ExtraJvmArgs.Clear();
                            if (!IsNullOrUndef(updatedArgs) && updatedArgs.IsArray())
                            {
                                foreach (var item in updatedArgs.AsArray())
                                {
                                    if (!IsNullOrUndef(item))
                                    {
                                        var argStr = item.ToString().Trim();
                                        if (!string.IsNullOrEmpty(argStr))
                                            context.ExtraJvmArgs.Add(argStr);
                                    }
                                }
                            }

                            if (context.Cancel)
                                break;
                        }
                        catch (Exception ex)
                        {
                            _onRuntimeError(Manifest.Id, ex);
                        }
                    }
                }

                return context;
            }, ct);
        }

        public Task InvokeGameLaunchedAsync(PluginInstanceInfo instance) =>
            InvokeHandlersAsync(_gameLaunchedHandlers, () => new JsValue[] { ToJsInstanceObject(instance) });

        public Task InvokeGameExitedAsync(PluginInstanceInfo instance, int exitCode) =>
            InvokeHandlersAsync(_gameExitedHandlers, () => new JsValue[] { ToJsInstanceObject(instance), new JsNumber(exitCode) });

        public void InvokeLogReceived(string line)
        {
            if (_logReceivedHandlers.Count == 0)
                return;

            lock (_engineLock)
            {
                if (_disposed) return;
                foreach (var cb in _logReceivedHandlers)
                {
                    try
                    {
                        _engine.Constraints.Reset();
                        _engine.Call(cb, new JsValue[] { new JsString(line) });
                    }
                    catch (Exception ex)
                    {
                        _onRuntimeError(Manifest.Id, ex);
                    }
                }
            }
        }

        public Task InvokeInstanceCreatedAsync(PluginInstanceInfo instance) =>
            InvokeHandlersAsync(_instanceCreatedHandlers, () => new JsValue[] { ToJsInstanceObject(instance) });

        public Task InvokeInstanceDeletedAsync(string instanceId) =>
            InvokeHandlersAsync(_instanceDeletedHandlers, () => new JsValue[] { new JsString(instanceId) });

        public void NotifySettingChanged(string key, object? value)
        {
            lock (_engineLock)
            {
                if (_disposed) return;
                _configData[key] = PluginJsonHelper.ToJsonElement(value);
                if (_settingChangedHandlers.Count == 0)
                    return;

                var jsVal = JsonElementToJsValue(_configData[key]);
                foreach (var cb in _settingChangedHandlers)
                {
                    try
                    {
                        _engine.Constraints.Reset();
                        _engine.Call(cb, new JsValue[] { new JsString(key), jsVal });
                    }
                    catch (Exception ex)
                    {
                        _onRuntimeError(Manifest.Id, ex);
                    }
                }
            }
        }

        public Task InvokeSettingButtonAsync(string key)
        {
            if (!_settingButtonHandlers.TryGetValue(key, out var cb))
                return Task.CompletedTask;

            return Task.Run(() =>
            {
                lock (_engineLock)
                {
                    if (_disposed) return;
                    try
                    {
                        _engine.Constraints.Reset();
                        _engine.Call(cb, Array.Empty<JsValue>());
                    }
                    catch (Exception ex)
                    {
                        _onRuntimeError(Manifest.Id, ex);
                    }
                }
            });
        }

        private Task InvokeHandlersAsync(List<JsValue> handlers, Func<JsValue[]> argsFactory)
        {
            if (handlers.Count == 0)
                return Task.CompletedTask;

            return Task.Run(() =>
            {
                lock (_engineLock)
                {
                    if (_disposed) return;
                    foreach (var cb in handlers)
                    {
                        try
                        {
                            _engine.Constraints.Reset();
                            _engine.Call(cb, argsFactory());
                        }
                        catch (Exception ex)
                        {
                            _onRuntimeError(Manifest.Id, ex);
                        }
                    }
                }
            });
        }

        private JsObject ToJsInstanceObject(PluginInstanceInfo info)
        {
            var obj = new JsObject(_engine);
            obj.Set("id", info.Id);
            obj.Set("name", info.Name);
            obj.Set("version", info.Version);
            obj.Set("loaderType", info.LoaderType);
            obj.Set("loaderVersion", info.LoaderVersion);
            obj.Set("path", info.Path);
            obj.Set("group", info.Group);
            obj.Set("isRunning", ToJsBool(info.IsRunning));
            return obj;
        }

        private JsObject ToJsAccountListObject(PluginAccountListEntry acc)
        {
            var obj = new JsObject(_engine);
            obj.Set("id", acc.Id);
            obj.Set("username", acc.Username);
            obj.Set("accountType", acc.AccountType);
            obj.Set("isActive", ToJsBool(acc.IsActive));
            return obj;
        }

        private JsValue JsonElementToJsValue(JsonElement elem)
        {
            return elem.ValueKind switch
            {
                JsonValueKind.True => JsBoolean.True,
                JsonValueKind.False => JsBoolean.False,
                JsonValueKind.Null or JsonValueKind.Undefined => JsValue.Null,
                JsonValueKind.Number => new JsNumber(elem.GetDouble()),
                JsonValueKind.String => new JsString(elem.GetString() ?? string.Empty),
                JsonValueKind.Array or JsonValueKind.Object => new Jint.Native.Json.JsonParser(_engine).Parse(elem.GetRawText()),
                _ => JsValue.Undefined
            };
        }

        private JsonElement JsValueToJsonElement(JsValue val)
        {
            if (IsNullOrUndef(val))
                return PluginJsonHelper.ToJsonElement(null);
            if (val.IsBoolean())
                return PluginJsonHelper.ToJsonElement(val.AsBoolean());
            if (val.IsNumber())
                return PluginJsonHelper.ToJsonElement(val.AsNumber());
            if (val.IsString())
                return PluginJsonHelper.ToJsonElement(val.AsString());

            var raw = new Jint.Native.Json.JsonSerializer(_engine).Serialize(val).ToString();
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(raw) ? "null" : raw);
            return doc.RootElement.Clone();
        }

        public void Dispose()
        {
            lock (_engineLock)
            {
                if (_disposed) return;
                _disposed = true;
                _beforeLaunchHandlers.Clear();
                _gameLaunchedHandlers.Clear();
                _gameExitedHandlers.Clear();
                _logReceivedHandlers.Clear();
                _instanceCreatedHandlers.Clear();
                _instanceDeletedHandlers.Clear();
                _settingChangedHandlers.Clear();
                _settingButtonHandlers.Clear();
                _profileActions.Clear();
                _engine.Dispose();
            }
        }
    }
}
