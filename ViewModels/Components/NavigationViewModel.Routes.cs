using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;

namespace ZenithLauncher.ViewModels.Components;

public partial class NavigationViewModel
{
    private sealed record Destination(PluginLifecycleScope Owner, string Title, Func<PluginRoute, Control> Create);
    private sealed class Hook<T>(PluginLifecycleScope owner, int order, Action<T> invoke)
    {
        public int Order => order;
        public void Run(T context)
        {
            if (owner.IsRolledBack) return;
            try { invoke(context); }
            catch (Exception ex) { LauncherLog.Warn($"[Plugin:{owner.PluginId}] Navigation hook: {ex.Message}"); }
        }
    }

    private static readonly Dictionary<string, LauncherNavPage> Pages = Enum.GetValues<LauncherNavPage>()
        .ToDictionary(p => p.ToString().ToLowerInvariant());
    private readonly Dictionary<string, Destination> _routes = new();
    private readonly List<Hook<BeforeNavigateContext>> _before = new();
    private readonly List<Hook<PluginNavigation>> _after = new();
    private bool _navigating;
    [ObservableProperty] private Control? _routeContent;

    internal IPluginNavigationService CreateScopedNavigation(PluginLifecycleScope scope) => new ScopedNavigation(this, scope);

    private sealed class ScopedNavigation(NavigationViewModel nav, PluginLifecycleScope scope) : IPluginNavigationService
    {
        public PluginRoute Current => nav.CurrentRoute;
        public bool Navigate(string link) => !scope.IsRolledBack && nav.Navigate(link);

        public IDisposable RegisterRoute(string path, string title, Func<PluginRoute, Control> factory)
        {
            Dispatcher.UIThread.VerifyAccess();
            scope.LifetimeToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(factory);
            var key = Normalize(path) ?? throw new ArgumentException("Invalid route path.", nameof(path));
            if (Pages.ContainsKey(key) || !nav._routes.TryAdd(key, new(scope, title, factory)))
                throw new InvalidOperationException($"Route '{key}' is already registered.");
            return scope.Track(() => PluginUiDispatch.Run(() => nav.RemoveRoute(key)));
        }

        public IDisposable OnBeforeNavigate(Action<BeforeNavigateContext> handler, int order) => Add(nav._before, handler, order);
        public IDisposable OnAfterNavigate(Action<PluginNavigation> handler, int order) => Add(nav._after, handler, order);

        private IDisposable Add<T>(List<Hook<T>> hooks, Action<T> handler, int order)
        {
            Dispatcher.UIThread.VerifyAccess();
            scope.LifetimeToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(handler);
            var hook = new Hook<T>(scope, order, handler);
            hooks.Add(hook);
            return scope.Track(() => PluginUiDispatch.Run(() => hooks.Remove(hook)));
        }
    }

    private void RemoveRoute(string key)
    {
        _routes.Remove(key);
        bool active = _historyIndex >= 0 && _navHistory[_historyIndex].Route?.Path == key;
        for (int i = _navHistory.Count - 1; i >= 0; i--)
        {
            if (_navHistory[i].Route?.Path != key) continue;
            _navHistory.RemoveAt(i);
            if (i <= _historyIndex) _historyIndex--;
        }
        // Cleanup must not be vetoed by another plugin or recreate a removed page via Forward.
        if (active)
        {
            var home = new HistoryEntry { Page = LauncherNavPage.Profiles, Title = L10n.T("nav_home") };
            _navHistory.Insert(++_historyIndex, home);
            ForceApplyHistoryEntry(home);
        }
        UpdateHistoryButtons();
    }

    private void ForceApplyHistoryEntry(HistoryEntry entry)
    {
        Control? content = null;
        if (entry.Page == LauncherNavPage.PluginPage && entry.PluginPageId == null)
        {
            var to = Describe(entry);
            if (_routes.TryGetValue(to.Path, out var route) && !route.Owner.IsRolledBack)
            {
                try { content = route.Create(to); }
                catch (Exception ex) { LauncherLog.Warn($"[Plugins] Route {to.Path}: {ex.Message}"); }
            }
            if (content == null || content.Parent != null)
            {
                var home = new HistoryEntry { Page = LauncherNavPage.Profiles, Title = L10n.T("nav_home") };
                _navHistory[_historyIndex] = home;
                entry = home;
                content = null;
            }
        }
        LastNavigationKind = NavTransitionKind.DrillOut;
        LastNavigationOrderDelta = -1;
        ApplyHistoryEntry(entry, content);
    }

    private static string? Normalize(string path)
    {
        var key = path.Trim('/').ToLowerInvariant();
        return key.Split('/').All(part => part.Length > 0 && part is not "." and not ".." &&
            part.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')) ? key : null;
    }

    private static PluginRoute Describe(HistoryEntry entry, string? tab = null)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (entry.Route != null) foreach (var pair in entry.Route.Parameters) values[pair.Key] = pair.Value;
        if (entry.Instance != null) values["id"] = entry.Instance.Id;
        if (entry.PluginPageId != null) values["id"] = entry.PluginPageId;
        if (entry.Page == LauncherNavPage.EditInstance) values["tab"] = tab ?? entry.SubTitle ?? "Overview";
        if (entry.TargetContentType != null) values["type"] = entry.TargetContentType;
        if (entry.TargetWorld != null) values["world"] = entry.TargetWorld;
        return new(entry.Route?.Path ?? entry.Page.ToString().ToLowerInvariant(), values.AsReadOnly());
    }

    public PluginRoute CurrentRoute => Describe(_historyIndex < 0 ? new HistoryEntry() : _navHistory[_historyIndex]);

    public bool Navigate(string link)
    {
        Dispatcher.UIThread.VerifyAccess();
        return Resolve(link) is { } entry && NavigateCore(entry);
    }

    private HistoryEntry? Resolve(string link)
    {
        if (string.IsNullOrWhiteSpace(link)) return null;
        if (link.StartsWith("zenith://", StringComparison.OrdinalIgnoreCase)) link = link[9..];
        var parts = link.Split('?', 2);
        if (Normalize(parts[0]) is not { } path) return null;
        var args = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (parts.Length == 2)
        {
            foreach (var field in parts[1].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var pair = field.Split('=', 2);
                args[WebUtility.UrlDecode(pair[0])] = pair.Length == 2 ? WebUtility.UrlDecode(pair[1]) : "";
            }
        }
        var route = new PluginRoute(path, args.AsReadOnly());
        if (_routes.TryGetValue(path, out var destination))
            return new() { Route = route, Title = destination.Title, Page = LauncherNavPage.PluginPage };
        if (!Pages.TryGetValue(path, out var page)) return null;
        var entry = new HistoryEntry { Route = route, Page = page };
        var id = args.GetValueOrDefault("id");
        var tab = args.GetValueOrDefault("tab");
        if (page == LauncherNavPage.PluginPage)
        {
            var item = _getHost().PluginSidebarPages.FirstOrDefault(p => p.FullId.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (item == null) return null;
            entry.PluginPageId = item.FullId;
            entry.Title = item.Title;
        }
        if (page == LauncherNavPage.Settings && tab != null && tab is not ("Game" or "Java" or "General" or "Launcher" or "Appearance" or "Plugins"))
            return null;
        if (page is LauncherNavPage.EditInstance or LauncherNavPage.ServerManager || page == LauncherNavPage.Modpacks && id != null)
        {
            var instance = GetInstances?.Invoke()?.FirstOrDefault(i => i.Id == id);
            if (instance == null) return null;
            entry.Instance = instance;
            entry.Title = instance.Name;
            if (page == LauncherNavPage.EditInstance)
            {
                if (tab != null && tab is not ("Overview" or "Mods" or "Resource Packs" or "Shader Packs" or "Data Packs"
                    or "Worlds" or "Servers" or "Settings" or "Logs" or "Screenshots")) return null;
                entry.SubTitle = tab ?? "Overview";
            }
            if (page == LauncherNavPage.Modpacks)
            {
                entry.TargetContentType = ModpacksBrowserViewModel.NormalizeProjectTypeKey(args.GetValueOrDefault("type") ?? "mod");
                entry.TargetWorld = args.GetValueOrDefault("world");
                entry.SourceInstanceTab = tab;
            }
        }
        return entry;
    }

    private bool NavigateCore(HistoryEntry entry, NavTransitionKind? move = null, string? tab = null)
    {
        if (_navigating) return false;
        _navigating = true;
        try
        {
            var from = CurrentRoute;
            for (int hop = 0; hop < 10; hop++)
            {
                var to = Describe(entry, tab);
                var context = new BeforeNavigateContext(from, to);
                foreach (var hook in _before.OrderBy(h => h.Order).ToArray())
                {
                    hook.Run(context);
                    if (context.Cancel) return false;
                    if (context.RedirectTo != null) break;
                }
                if (context.RedirectTo != null)
                {
                    if (Resolve(context.RedirectTo) is not { } redirected) return false;
                    entry = redirected;
                    move = null;
                    tab = null;
                    continue;
                }
                if (IsSettingsView && IsSettingsTabTheme && entry.Page != LauncherNavPage.Settings && HasUnsavedThemeChanges?.Invoke() == true)
                {
                    RequestThemeDiscardConfirmation?.Invoke(() => NavigateCore(entry, move, tab));
                    return false;
                }
                Control? content = null;
                if (entry.Page == LauncherNavPage.PluginPage && entry.PluginPageId == null)
                {
                    if (!_routes.TryGetValue(to.Path, out var route) || route.Owner.IsRolledBack) return false;
                    try { content = route.Create(to); }
                    catch (Exception ex) { LauncherLog.Warn($"[Plugins] Route {to.Path}: {ex.Message}"); return false; }
                    if (content == null || content.Parent != null || !_routes.ContainsKey(to.Path) || route.Owner.IsRolledBack) return false;
                }
                if (move is { } kind)
                {
                    var index = _navHistory.IndexOf(entry);
                    if (index < 0) return false;
                    SyncActiveCatalogEntryState(_navHistory[_historyIndex]);
                    if (kind != NavTransitionKind.DrillOut) DisposeHistoryEntry(_navHistory[_historyIndex]);
                    _historyIndex = index;
                    LastNavigationKind = kind;
                    LastNavigationOrderDelta = kind == NavTransitionKind.HistoryForward ? 1 : -1;
                    if (tab != null) entry.SubTitle = tab;
                    ApplyHistoryEntry(entry, content);
                    UpdateHistoryButtons();
                }
                else CommitHistory(entry, content);
                if (entry.Page == LauncherNavPage.Profiles) _getHost()?.TriggerThrottledDiskSync();
                var completed = new PluginNavigation(from, CurrentRoute);
                foreach (var hook in _after.OrderBy(h => h.Order).ToArray()) hook.Run(completed);
                return true;
            }
            return false;
        }
        finally { _navigating = false; }
    }
}
