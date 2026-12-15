using Avalonia.Controls;
using System.Text.Json;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;

[ZenithPlugin("v3-test", "V3 fixture", "1.0.0")]
public sealed class V3TestPlugin : IZenithPlugin, IPluginContentProvider
{
    public string Id => "v3-source";
    public string DisplayName => "Fixture";
    private IPluginHost? _host;
    private IPluginUiView? _view;
    private int _clicks;
    private string _name = "Z";
    private int _events;

    public void Initialize(IPluginHost host)
    {
        _host = host;
        var nav = host.GetRequiredService<IPluginNavigationService>();
        nav.RegisterRoute("v3/view", "Fixture", r => new TextBlock { Text = r.Parameters["value"] });
        var ui = host.GetRequiredService<IPluginUiBuilderService>();
        nav.RegisterRoute("v3/builder", "Builder", _ =>
        {
            _view = ui.Create(Render);
            var list = new ListBox
            {
                ItemsSource = new[] { "first", "second" },
                ItemTemplate = ui.Template((b, s) => b.Button(s, Count)), Height = 120
            };
            return new StackPanel { Children = { _view.Root, list } };
        });
        var patches = host.GetRequiredService<IPluginUiPatchService>();
        patches.RegisterScreenInterceptor(LauncherScreenId.Settings, context =>
            context.ReplaceContent(ui.Create(b => b.Button("Fixture settings", () => _events++)).Root));
        patches.RegisterVisualPatch(new()
        {
            Id = "builder", TargetScreen = LauncherScreenId.PluginPage, TargetType = typeof(Button),
            Predicate = c => ((Button)c).Content is TextBlock { Text: "Increment" or "first" or "second" },
            Apply = c => { c.AddClass(c.Target, "v3-live"); c.OnRevert(() => _events++); }
        });
        var bus = host.GetRequiredService<IPluginEventBus>();
        bus.Subscribe("v3.change", (_, _) => { _events++; return Task.CompletedTask; });
        bus.Export("v3.count", (_, _) => Task.FromResult(JsonSerializer.SerializeToElement(_events)));
        host.GetRequiredService<IPluginCommandRegistry>().Register("v3.clicks", (_, _) =>
            Task.FromResult(JsonSerializer.SerializeToElement(_clicks)), "Ctrl+Shift+J");
        host.GetRequiredService<IPluginOperationHooks>().Before(PluginOperationKind.ProfileCreate, c => c.Value += "-v3");
        nav.OnBeforeNavigate(c => { if (c.To.Path == "accounts") c.RedirectTo = "v3/view?value=ok"; });
        host.GetRequiredService<IPluginSurfaceService>().RegisterInterceptor("settings/game", c => c.AddOverlay(new Border()));
        host.GetRequiredService<IPluginServiceMiddleware>().Intercept<ILaunchService>((call, next) =>
        {
            if (call.Method.Name == nameof(ILaunchService.KillProcess)) call.Arguments[0] += "!";
            return next();
        });
        host.GetRequiredService<IPluginContentRegistry>().RegisterProvider(this);
        if (File.Exists(Path.Combine(host.GetPluginDataDir("v3-test"), "fail"))) throw new Exception("fixture failure");
    }

    private void Count()
    {
        _clicks++;
        _view!.Update(Render);
    }

    private void Render(PluginUiBuilder b) => b.Heading("Counter").Card("Test", card => card
        .Input("name", "Name", _name, text => _name = text)
        .Row(row => row.Button("Increment", Count, "primary").Text($"{_name} {_clicks}"))
        .Each(new[] { 1, 2 }, (r, n) => r.Badge(n.ToString())));

    public void Dispose()
    {
        if (_host != null) File.WriteAllText(Path.Combine(_host.GetPluginDataDir("v3-test"), "disposed"),
            _host.LifetimeToken.IsCancellationRequested.ToString());
    }

    public Task<PluginContentPage> SearchAsync(PluginContentQuery query, CancellationToken ct) => Task.FromResult(new PluginContentPage([], 0));
    public Task<IReadOnlyList<PluginContentVersion>> GetVersionsAsync(string projectId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<PluginContentVersion>>([]);
}
