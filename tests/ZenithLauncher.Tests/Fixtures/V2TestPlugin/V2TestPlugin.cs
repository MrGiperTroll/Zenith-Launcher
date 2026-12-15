using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Styling;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;

namespace V2TestPlugin;

[ZenithPlugin(
    "v2-test-plugin",
    "V2 Integration Test Plugin",
    "2.0.0",
    "ZenithTests",
    "Exercise Plugin Architecture v2 modals, themes, services, patches, and ALC unloading.")]
public sealed class V2TestPlugin : IZenithPlugin
{
    private IPluginHost? _host;
    private IDisposable? _styleHandle;
    private IDisposable? _dictHandle;
    private IDisposable? _interceptorHandle;
    private IDisposable? _patchHandle;
    private CancellationTokenRegistration _lifetimeReg;

    public IReadOnlyList<PluginSettingSchema> SettingsSchema => new[]
    {
        new PluginSettingSchema
        {
            Key = "triggerModalBtn",
            Kind = PluginSettingKind.Button,
            Title = "Open V2 Modal",
            ButtonText = "Open"
        }
    };

    public IReadOnlyList<PluginProfileActionDescriptor> ProfileActions => new[]
    {
        new PluginProfileActionDescriptor
        {
            Id = "open-v2-modal",
            Title = "Open V2 Native Modal"
        }
    };

    public void Initialize(IPluginHost host)
    {
        _host = host;

        var instanceService = host.GetService<IInstanceService>();
        var cfg = host.LoadPluginConfig("v2-test-plugin");
        cfg["hasInstanceService"] = JsonSerializer.SerializeToElement(instanceService != null);
        cfg["lifetimeCancelled"] = JsonSerializer.SerializeToElement(false);

        _lifetimeReg = host.LifetimeToken.Register(() =>
        {
            try
            {
                var cur = host.LoadPluginConfig("v2-test-plugin");
                cur["lifetimeCancelled"] = JsonSerializer.SerializeToElement(true);
                host.SavePluginConfig("v2-test-plugin", cur);
            }
            catch
            {
                // Ignore save failures during temp directory teardown
            }
        });

        var theme = host.GetRequiredService<IPluginThemeService>();
        theme.SetBrush("AccentBrush", "#FF5500");

        var injectedStyle = new Style(x => x.OfType<Button>().Class("v2InjectedBtn"))
        {
            Setters =
            {
                new Setter(Control.TagProperty, "v2-style-active")
            }
        };
        _styleHandle = theme.InjectStyle(injectedStyle);

        var dict = new ResourceDictionary
        {
            ["V2TestResource"] = "active-v2"
        };
        _dictHandle = theme.InjectResourceDictionary(dict);

        var patches = host.GetRequiredService<IPluginUiPatchService>();
        _interceptorHandle = patches.RegisterScreenInterceptor(LauncherScreenId.Modpacks, ctx =>
        {
            var banner = new Border
            {
                Name = "V2InterceptorBanner",
                Child = new TextBlock { Text = "V2 Wrapped Screen" }
            };
            var grid = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,*")
            };
            grid.Children.Add(banner);
            Grid.SetRow(banner, 0);
            grid.Children.Add(ctx.CurrentControl);
            Grid.SetRow(ctx.CurrentControl, 1);

            ctx.WrapContent(_ => grid);
        }, order: 10);

        _patchHandle = patches.RegisterVisualPatch(new VisualPatchDescriptor
        {
            Id = "v2-profiles-patch",
            TargetScreen = LauncherScreenId.Profiles,
            TargetType = typeof(Panel),
            Predicate = c => c.Parent is UserControl,
            Apply = patchCtx =>
            {
                if (patchCtx.Target is Panel panel)
                {
                    patchCtx.AddClass(panel, "v2-patched");
                    patchCtx.AddChild(panel, new TextBlock
                    {
                        Name = "V2PatchedChild",
                        Text = "Patched Profile Child"
                    });
                }
            }
        });

        host.SavePluginConfig("v2-test-plugin", cfg);
    }

    public Task OnSettingButtonAsync(string key)
    {
        if (string.Equals(key, "triggerModalBtn", StringComparison.OrdinalIgnoreCase))
            return OpenNativeModalAsync();

        return Task.CompletedTask;
    }

    public Task OnProfileActionAsync(string actionId, PluginInstanceInfo instance)
    {
        if (string.Equals(actionId, "open-v2-modal", StringComparison.OrdinalIgnoreCase))
            return OpenNativeModalAsync();

        return Task.CompletedTask;
    }

    private async Task OpenNativeModalAsync()
    {
        var host = _host;
        if (host == null)
            return;

        var modals = host.GetRequiredService<IPluginModalService>();
        var res = await modals.ShowModalControlAsync(new PluginNativeModalRequest
        {
            Title = "V2 Native Modal",
            Subtitle = "Managed .NET modal test",
            Width = 520,
            ContentFactory = _ => new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock
                    {
                        Name = "V2ModalBodyText",
                        Text = "Native V2 Control Content"
                    }
                }
            },
            Actions = new[]
            {
                new PluginModalActionDescriptor
                {
                    Id = "cancel",
                    Text = "Cancel",
                    Style = "sub",
                    ClosesModal = true
                },
                new PluginModalActionDescriptor
                {
                    Id = "apply",
                    Text = "Apply",
                    Style = "primary",
                    ClosesModal = true
                }
            }
        });

        var cfg = host.LoadPluginConfig("v2-test-plugin");
        cfg["modalActionId"] = JsonSerializer.SerializeToElement(res.ActionId ?? string.Empty);
        cfg["modalClosedBy"] = JsonSerializer.SerializeToElement(res.ClosedBy.ToString());
        host.SavePluginConfig("v2-test-plugin", cfg);
    }

    public void Dispose()
    {
        _lifetimeReg.Dispose();
        _patchHandle?.Dispose();
        _interceptorHandle?.Dispose();
        _dictHandle?.Dispose();
        _styleHandle?.Dispose();
        _host = null;
    }
}
