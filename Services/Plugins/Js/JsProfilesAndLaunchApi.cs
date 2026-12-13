using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins.Js;

internal static class JsProfilesAndLaunchApi
{
    public static void Attach(JsPluginInstance ctx, JsObject api)
    {
        var engine = ctx.Engine;

        // api.launcher
        var launcherObj = new JsObject(engine);
        launcherObj.Set("version", ctx.Host.LauncherVersion);
        launcherObj.Set("pluginsDir", ctx.Host.PluginsDirectory);
        var getInstancesFn = new ClrFunction(engine, "getInstances", (_, _) =>
            new JsArray(engine, ctx.Host.GetInstances().Select(ctx.ToJsInstanceObject).ToArray<JsValue>()));
        var getSelectedFn = new ClrFunction(engine, "getSelectedInstance", (_, _) =>
        {
            var sel = ctx.Host.GetSelectedInstance();
            return sel == null ? JsValue.Null : ctx.ToJsInstanceObject(sel);
        });
        var getByIdFn = new ClrFunction(engine, "getInstance", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            var id = arg0.IsString() ? arg0.AsString() : string.Empty;
            var inst = ctx.Host.GetInstanceById(id);
            return inst == null ? JsValue.Null : ctx.ToJsInstanceObject(inst);
        });
        var getActiveAccountFn = new ClrFunction(engine, "getActiveAccount", (_, _) =>
        {
            var acc = ctx.Host.GetActiveAccount();
            if (acc == null) return JsValue.Null;
            var obj = new JsObject(engine);
            obj.Set("username", acc.Username);
            obj.Set("accountType", acc.AccountType);
            return obj;
        });

        launcherObj.Set("getInstances", getInstancesFn);
        launcherObj.Set("getSelectedInstance", getSelectedFn);
        launcherObj.Set("getInstance", getByIdFn);
        launcherObj.Set("getActiveAccount", getActiveAccountFn);
        launcherObj.Set("getLanguage", ctx.HostFn("getLanguage", (_, _) => new JsString(ctx.Host.CurrentLanguage)));
        api.Set("launcher", launcherObj);

        // api.profiles / api.instances
        var profilesObj = BuildProfilesObject(ctx, getInstancesFn, getSelectedFn, getByIdFn);
        api.Set("profiles", profilesObj);
        api.Set("instances", profilesObj);

        // api.launch
        var launchObj = BuildLaunchObject(ctx);
        api.Set("launch", launchObj);

        // api.discord
        var discordObj = new JsObject(engine);
        discordObj.Set("setOverride", ctx.HostFn("setOverride", (_, args) =>
        {
            string? details;
            string? state;
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            if (arg0 is ObjectInstance opts)
            {
                details = JsPluginInstance.ReadJsString(opts.Get("details"));
                state = JsPluginInstance.ReadJsString(opts.Get("state"));
            }
            else
            {
                details = JsPluginInstance.IsNullOrUndef(arg0) ? null : arg0.ToString();
                var arg1 = JsPluginInstance.ArgAt(args, 1);
                state = JsPluginInstance.IsNullOrUndef(arg1) ? null : arg1.ToString();
            }

            ctx.Host.SetDiscordOverride(details, state);
            return JsValue.Undefined;
        }));
        discordObj.Set("clearOverride", ctx.HostFn("clearOverride", (_, _) =>
        {
            ctx.Host.ClearDiscordOverride();
            return JsValue.Undefined;
        }));
        api.Set("discord", discordObj);

        // api.account
        var accountObj = new JsObject(engine);
        accountObj.Set("getActive", getActiveAccountFn);
        api.Set("account", accountObj);

        // api.accounts (requires capability: accounts.manage)
        var accountsObj = new JsObject(engine);
        accountsObj.Set("list", ctx.HostFn("list", (_, _) =>
            new JsArray(engine, ctx.Host.ListAccounts().Select(ctx.ToJsAccountListObject).ToArray<JsValue>())));
        accountsObj.Set("addOffline", ctx.HostFn("addOffline", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            var username = JsPluginInstance.IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
            return ctx.ToJsAccountListObject(ctx.Host.AddOfflineAccount(username));
        }));
        accountsObj.Set("setActive", ctx.HostFn("setActive", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            var target = JsPluginInstance.IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
            return JsPluginInstance.ToJsBool(ctx.Host.SetActiveAccount(target));
        }));
        accountsObj.Set("removeOffline", ctx.HostFn("removeOffline", (_, args) =>
        {
            var arg0 = JsPluginInstance.ArgAt(args, 0);
            var target = JsPluginInstance.IsNullOrUndef(arg0) ? string.Empty : arg0.ToString();
            return JsPluginInstance.ToJsBool(ctx.Host.RemoveOfflineAccount(target));
        }));
        api.Set("accounts", accountsObj);
    }

    private static JsObject BuildProfilesObject(
        JsPluginInstance ctx,
        ClrFunction getInstancesFn,
        ClrFunction getSelectedFn,
        ClrFunction getByIdFn)
    {
        var engine = ctx.Engine;
        var profilesObj = new JsObject(engine);
        profilesObj.Set("list", getInstancesFn);
        profilesObj.Set("getSelected", getSelectedFn);
        profilesObj.Set("getById", getByIdFn);
        profilesObj.Set("openFolder", ctx.HostFn("openFolder", (_, args) =>
        {
            var idArg = JsPluginInstance.ArgAt(args, 0);
            var subArg = JsPluginInstance.ArgAt(args, 1);
            var id = JsPluginInstance.IsNullOrUndef(idArg) ? string.Empty : idArg.ToString();
            var sub = JsPluginInstance.IsNullOrUndef(subArg) ? null : subArg.ToString();
            ctx.Host.OpenInstanceFolder(id, sub);
            return JsValue.Undefined;
        }));
        profilesObj.Set("getMods", ctx.HostFn("getMods", (_, args) =>
        {
            var idArg = JsPluginInstance.ArgAt(args, 0);
            var id = JsPluginInstance.IsNullOrUndef(idArg) ? string.Empty : idArg.ToString();
            var mods = RunOffJintThread(() => ctx.Host.GetInstanceMods(id));
            var arr = new JsValue[mods.Count];
            for (int i = 0; i < mods.Count; i++)
            {
                var m = mods[i];
                var mObj = new JsObject(engine);
                mObj.Set("fileName", m.FileName);
                mObj.Set("id", m.Id);
                mObj.Set("name", m.Name);
                mObj.Set("version", m.Version);
                mObj.Set("isEnabled", JsPluginInstance.ToJsBool(m.IsEnabled));
                arr[i] = mObj;
            }
            return new JsArray(engine, arr);
        }));
        profilesObj.Set("getSettings", ctx.HostFn("getSettings", (_, args) =>
        {
            var idArg = JsPluginInstance.ArgAt(args, 0);
            var id = JsPluginInstance.IsNullOrUndef(idArg) ? string.Empty : idArg.ToString();
            var settings = ctx.Host.GetInstanceSettings(id);
            if (settings == null)
                return JsValue.Null;

            var obj = new JsObject(engine);
            obj.Set("instanceId", settings.InstanceId);
            obj.Set("gameVersion", settings.GameVersion);
            obj.Set("loaderType", settings.LoaderType);
            obj.Set("loaderVersion", settings.LoaderVersion);
            obj.Set("effectiveRamMb", settings.EffectiveRamMb);
            obj.Set("instanceRamMb", settings.InstanceRamMb.HasValue ? new JsNumber(settings.InstanceRamMb.Value) : JsValue.Null);
            obj.Set("globalRamMb", settings.GlobalRamMb);
            obj.Set("minRamMb", settings.MinRamMb);
            obj.Set("javaMode", settings.JavaMode);
            obj.Set("customJavaPath", settings.CustomJavaPath);
            obj.Set("effectiveJvmArgs", settings.EffectiveJvmArgs);
            obj.Set("instanceJvmArgs", settings.InstanceJvmArgs == null ? JsValue.Null : new JsString(settings.InstanceJvmArgs));
            obj.Set("systemMemoryMb", settings.SystemMemoryMb);
            return obj;
        }));
        profilesObj.Set("updateSettings", ctx.HostFn("updateSettings", (_, args) =>
        {
            var idArg = JsPluginInstance.ArgAt(args, 0);
            var id = JsPluginInstance.IsNullOrUndef(idArg) ? string.Empty : idArg.ToString();
            var patchArg = JsPluginInstance.ArgAt(args, 1);

            string? gameVersion = null;
            string? loaderType = null;
            string? loaderVersion = null;
            string? javaMode = null;
            string? customJavaPath = null;
            int? minRamMb = null;
            int? ramMb = null;
            string? jvmArgs = null;
            bool resetJava = false;
            bool clearJvmArgs = false;
            var removeTokens = new List<string>();

            if (patchArg is ObjectInstance patchObj)
            {
                gameVersion = JsPluginInstance.ReadJsString(patchObj.Get("gameVersion"));
                loaderType = JsPluginInstance.ReadJsString(patchObj.Get("loaderType"));
                loaderVersion = JsPluginInstance.ReadJsString(patchObj.Get("loaderVersion"));
                javaMode = JsPluginInstance.ReadJsString(patchObj.Get("javaMode"));
                customJavaPath = JsPluginInstance.ReadJsString(patchObj.Get("customJavaPath"));
                jvmArgs = JsPluginInstance.ReadJsString(patchObj.Get("jvmArgs"));

                var minRamVal = patchObj.Get("minRamMb");
                if (minRamVal.IsNumber())
                    minRamMb = (int)minRamVal.AsNumber();

                var ramVal = patchObj.Get("ramMb");
                if (ramVal.IsNumber())
                    ramMb = (int)ramVal.AsNumber();

                var resetVal = patchObj.Get("resetJavaToRecommended");
                if (!JsPluginInstance.IsNullOrUndef(resetVal))
                    resetJava = TypeConverter.ToBoolean(resetVal);

                var clearVal = patchObj.Get("clearInstanceJvmArgs");
                if (!JsPluginInstance.IsNullOrUndef(clearVal))
                    clearJvmArgs = TypeConverter.ToBoolean(clearVal);

                var remVal = patchObj.Get("removeJvmArgTokens");
                if (remVal.IsArray())
                {
                    foreach (var el in remVal.AsArray())
                    {
                        if (!JsPluginInstance.IsNullOrUndef(el))
                        {
                            var tok = el.ToString();
                            if (!string.IsNullOrWhiteSpace(tok))
                                removeTokens.Add(tok);
                        }
                    }
                }
            }

            var update = new PluginInstanceSettingsUpdate
            {
                GameVersion = gameVersion,
                LoaderType = loaderType,
                LoaderVersion = loaderVersion,
                JavaMode = javaMode,
                CustomJavaPath = customJavaPath,
                MinRamMb = minRamMb,
                RamMb = ramMb,
                JvmArgs = jvmArgs,
                ResetJavaToRecommended = resetJava,
                ClearInstanceJvmArgs = clearJvmArgs,
                RemoveJvmArgTokens = removeTokens
            };

            return ctx.RunBoolPromise(() => ctx.Host.UpdateInstanceSettingsAsync(id, update));
        }));
        profilesObj.Set("openFile", ctx.HostFn("openFile", (_, args) =>
        {
            var id = JsPluginInstance.ReadJsString(JsPluginInstance.ArgAt(args, 0)) ?? string.Empty;
            var relPath = JsPluginInstance.ReadJsString(JsPluginInstance.ArgAt(args, 1)) ?? string.Empty;
            return JsPluginInstance.ToJsBool(ctx.Host.OpenInstanceFile(id, relPath));
        }));
        profilesObj.Set("auditMods", ctx.HostFn("auditMods", (_, args) =>
        {
            var id = JsPluginInstance.ReadJsString(JsPluginInstance.ArgAt(args, 0)) ?? string.Empty;
            var auditService = ctx.Host.GetRequiredService<IPluginModAuditService>();
            var report = RunOffJintThread(() => auditService.AnalyzeInstance(id));
            return report == null ? JsValue.Null : ToJsModAuditReport(engine, report);
        }));
        profilesObj.Set("setModEnabled", ctx.HostFn("setModEnabled", (_, args) =>
        {
            var idArg = JsPluginInstance.ArgAt(args, 0);
            var fileArg = JsPluginInstance.ArgAt(args, 1);
            var enArg = JsPluginInstance.ArgAt(args, 2);
            var id = JsPluginInstance.IsNullOrUndef(idArg) ? string.Empty : idArg.ToString();
            var fileName = JsPluginInstance.IsNullOrUndef(fileArg) ? string.Empty : fileArg.ToString();
            bool enabled = !JsPluginInstance.IsNullOrUndef(enArg) && TypeConverter.ToBoolean(enArg);

            return ctx.RunBoolPromise(() => ctx.Host.SetModEnabledAsync(id, fileName, enabled));
        }));
        profilesObj.Set("openSettings", ctx.HostFn("openSettings", (_, args) =>
        {
            var idArg = JsPluginInstance.ArgAt(args, 0);
            var tabArg = JsPluginInstance.ArgAt(args, 1);
            var id = JsPluginInstance.IsNullOrUndef(idArg) ? string.Empty : idArg.ToString();
            var tab = JsPluginInstance.IsNullOrUndef(tabArg) ? null : tabArg.ToString();
            ctx.Host.OpenInstanceSettings(id, tab);
            return JsValue.Undefined;
        }));
        return profilesObj;
    }

    private static JsObject BuildLaunchObject(JsPluginInstance ctx)
    {
        var launchObj = new JsObject(ctx.Engine);
        launchObj.Set("start", ctx.HostFn("start", (_, args) =>
        {
            var idArg = JsPluginInstance.ArgAt(args, 0);
            var id = JsPluginInstance.IsNullOrUndef(idArg) ? string.Empty : idArg.ToString();
            var optArg = JsPluginInstance.ArgAt(args, 1);
            PluginLaunchOptions? launchOptions = null;

            if (optArg is ObjectInstance optObj)
            {
                var quickPlayServer = JsPluginInstance.ReadJsString(optObj.Get("quickPlayServer"));
                var extraArgsList = new List<string>();
                var rawExtra = optObj.Get("extraGameArgs");
                if (!JsPluginInstance.IsNullOrUndef(rawExtra))
                {
                    if (rawExtra.IsArray())
                    {
                        foreach (var el in rawExtra.AsArray())
                        {
                            if (!JsPluginInstance.IsNullOrUndef(el))
                            {
                                var s = el.ToString();
                                if (!string.IsNullOrWhiteSpace(s))
                                    extraArgsList.Add(s);
                            }
                        }
                    }
                    else if (rawExtra.IsString())
                    {
                        var s = rawExtra.AsString();
                        if (!string.IsNullOrWhiteSpace(s))
                            extraArgsList.Add(s);
                    }
                }

                launchOptions = new PluginLaunchOptions
                {
                    QuickPlayServer = quickPlayServer,
                    ExtraGameArgs = extraArgsList
                };
            }

            return ctx.RunBoolPromise(() => ctx.Host.LaunchInstanceAsync(id, launchOptions));
        }));
        launchObj.Set("kill", ctx.HostFn("kill", (_, args) =>
        {
            var idArg = JsPluginInstance.ArgAt(args, 0);
            var id = JsPluginInstance.IsNullOrUndef(idArg) ? string.Empty : idArg.ToString();
            return JsPluginInstance.ToJsBool(ctx.Host.KillInstance(id));
        }));
        return launchObj;
    }

    private static JsObject ToJsModAuditReport(Engine engine, PluginModCompatibilityReport report)
    {
        var obj = new JsObject(engine);
        obj.Set("instanceId", report.InstanceId);
        obj.Set("instanceGameVersion", report.InstanceGameVersion);
        obj.Set("instanceLoader", report.InstanceLoader);
        obj.Set("totalEnabledMods", report.TotalEnabledMods);
        obj.Set("compatibleModsCount", report.CompatibleModsCount);
        obj.Set("incompatibleModsCount", report.IncompatibleModsCount);
        obj.Set("unknownModsCount", report.UnknownModsCount);
        obj.Set("dominantLoader", report.DominantLoader == null ? JsValue.Null : new JsString(report.DominantLoader));
        obj.Set("dominantLoaderShare", report.DominantLoaderShare);
        obj.Set("dominantMinecraftVersion", report.DominantMinecraftVersion == null ? JsValue.Null : new JsString(report.DominantMinecraftVersion));
        obj.Set("dominantVersionShare", report.DominantVersionShare);
        obj.Set("isWholeModpackMismatch", JsPluginInstance.ToJsBool(report.IsWholeModpackMismatch));

        var issuesArr = new JsValue[report.Issues.Count];
        for (int i = 0; i < report.Issues.Count; i++)
        {
            var issue = report.Issues[i];
            var io = new JsObject(engine);
            io.Set("fileName", issue.FileName);
            io.Set("conflictingFileName", issue.ConflictingFileName == null ? JsValue.Null : new JsString(issue.ConflictingFileName));
            io.Set("modId", issue.ModId);
            io.Set("modName", issue.ModName);
            io.Set("installedVersion", issue.InstalledVersion);
            io.Set("kind", issue.Kind);
            io.Set("reason", issue.Reason);
            io.Set("detectedLoaders", JsCatalogAndJavaApi.ToJsStringArray(engine, issue.DetectedLoaders));
            io.Set("expectedMinecraftRanges", JsCatalogAndJavaApi.ToJsStringArray(engine, issue.ExpectedMinecraftRanges));
            io.Set("requiredModId", issue.RequiredModId == null ? JsValue.Null : new JsString(issue.RequiredModId));
            io.Set("requiredVersionRange", issue.RequiredVersionRange == null ? JsValue.Null : new JsString(issue.RequiredVersionRange));
            issuesArr[i] = io;
        }
        obj.Set("issues", new JsArray(engine, issuesArr));
        return obj;
    }

    /// <summary>
    /// Runs heavy host disk/ZipArchive operations on a dedicated worker thread so their
    /// managed allocations are not charged against Jint's per-thread MemoryLimit
    /// (GC.GetAllocatedBytesForCurrentThread).
    /// </summary>
    private static T RunOffJintThread<T>(Func<T> work)
    {
        T result = default!;
        Exception? captured = null;
        var worker = new Thread(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        })
        {
            IsBackground = true,
            Name = "ZenithJsHostWorker"
        };
        worker.Start();
        worker.Join();

        if (captured != null)
            ExceptionDispatchInfo.Capture(captured).Throw();

        return result;
    }
}
