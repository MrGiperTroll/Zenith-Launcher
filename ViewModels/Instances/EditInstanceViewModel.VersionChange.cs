using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using ZenithLauncher.Services.Instances;

namespace ZenithLauncher.ViewModels;

/// <summary>
/// Dialog state, version/loader selection, compatibility preview, and command
/// orchestration for changing an instance's Minecraft version/loader (in-place
/// or cloned as a new profile via <see cref="InstanceVersionMigrationService"/>).
/// </summary>
public partial class EditInstanceViewModel
{
    private readonly List<CachedVersionEntry> _allChangeVersions = new();
    private CancellationTokenSource? _versionChangeLoaderCts;
    private CancellationTokenSource? _versionChangeAuditCts;
    private bool _isInitializingVersionChange;
    private bool _isUpdatingVersionChangeCollections;
    private bool _userTouchedMigrateModsToggle;

    /// <summary>Optional test hook to override version catalog loading.</summary>
    internal Func<CancellationToken, Task<List<CachedVersionEntry>>>? VersionCatalogLoaderOverride { get; set; }

    /// <summary>Optional test hook to override loader build queries.</summary>
    internal Func<string, string, Task<List<string>>>? LoaderBuildsProviderOverride { get; set; }

    /// <summary>Optional test hook to override mod migration service.</summary>
    internal ContentUpdateService? ContentUpdateServiceOverride { get; set; }

    /// <summary>Most recently created profile when applying in "Create as new profile" mode.</summary>
    public InstanceModel? LastCreatedVersionChangeInstance { get; private set; }

    public IReadOnlyList<string> AvailableChangeLoaders { get; } =
        new[] { "Vanilla", "Fabric", "Forge", "NeoForge", "Quilt", "OptiFine" };

    public ObservableCollection<string> FilteredChangeVersions { get; } = new();
    public ObservableCollection<string> AvailableChangeLoaderVersions { get; } = new();

    public bool CanOpenChangeVersionDialog => !IsRunning;

    [ObservableProperty]
    private bool _isChangeVersionDialogOpen;

    [ObservableProperty]
    private bool _isLoadingVersionChangeData;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyVersionChangeCommand))]
    private bool _isApplyingVersionChange;

    [ObservableProperty]
    private string _versionChangeSearchText = string.Empty;

    partial void OnVersionChangeSearchTextChanged(string value)
    {
        if (!_isInitializingVersionChange)
            RebuildFilteredChangeVersions();
    }

    [ObservableProperty]
    private bool _versionChangeShowSnapshots;

    partial void OnVersionChangeShowSnapshotsChanged(bool value)
    {
        if (!_isInitializingVersionChange)
            RebuildFilteredChangeVersions();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVersionChangeDiff))]
    [NotifyPropertyChangedFor(nameof(TargetRequiredJavaMajor))]
    [NotifyPropertyChangedFor(nameof(HasCustomJavaMismatchWarning))]
    [NotifyPropertyChangedFor(nameof(CustomJavaMismatchWarningText))]
    [NotifyPropertyChangedFor(nameof(HasAnyVersionChangeWarning))]
    [NotifyCanExecuteChangedFor(nameof(ApplyVersionChangeCommand))]
    private string _selectedChangeMcVersion = string.Empty;

    partial void OnSelectedChangeMcVersionChanged(string value)
    {
        if (_isInitializingVersionChange || _isUpdatingVersionChangeCollections || string.IsNullOrWhiteSpace(value))
            return;

        _ = RefreshChangeLoaderVersionsAsync();
        _ = RefreshVersionChangeModAuditAsync();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChangeLoaderVersionVisible))]
    [NotifyPropertyChangedFor(nameof(IsLoaderVersionPickerEnabled))]
    [NotifyPropertyChangedFor(nameof(LoaderVersionRowOpacity))]
    [NotifyPropertyChangedFor(nameof(LoaderVersionPlaceholderText))]
    [NotifyPropertyChangedFor(nameof(SelectedChangeLoaderVersionDisplay))]
    [NotifyPropertyChangedFor(nameof(CanMigrateModsOnVersionChange))]
    [NotifyPropertyChangedFor(nameof(HasVersionChangeDiff))]
    [NotifyCanExecuteChangedFor(nameof(ApplyVersionChangeCommand))]
    private string _selectedChangeLoaderType = "Vanilla";

    partial void OnSelectedChangeLoaderTypeChanged(string value)
    {
        if (_isInitializingVersionChange || _isUpdatingVersionChangeCollections || string.IsNullOrWhiteSpace(value))
            return;

        _ = RefreshChangeLoaderVersionsAsync();
        _ = RefreshVersionChangeModAuditAsync();
    }

    public bool IsChangeLoaderVersionVisible =>
        !string.Equals(SelectedChangeLoaderType, "Vanilla", StringComparison.OrdinalIgnoreCase);

    public bool IsLoaderVersionPickerEnabled =>
        IsChangeLoaderVersionVisible && !IsLoadingChangeLoaderVersions && AvailableChangeLoaderVersions.Count > 0;

    public double LoaderVersionRowOpacity => IsChangeLoaderVersionVisible ? 1.0 : 0.42;

    public string LoaderVersionPlaceholderText
    {
        get
        {
            if (!IsChangeLoaderVersionVisible)
                return L10n.T("vc_loader_not_required");
            if (IsLoadingChangeLoaderVersions)
                return L10n.T("vc_loading");
            return AvailableChangeLoaderVersions.Count == 0
                ? L10n.T("vc_no_loader_versions")
                : string.Empty;
        }
    }

    public string SelectedChangeLoaderVersionDisplay =>
        !string.IsNullOrWhiteSpace(SelectedChangeLoaderVersion)
            ? SelectedChangeLoaderVersion
            : LoaderVersionPlaceholderText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedChangeLoaderVersionDisplay))]
    [NotifyPropertyChangedFor(nameof(HasVersionChangeDiff))]
    [NotifyCanExecuteChangedFor(nameof(ApplyVersionChangeCommand))]
    private string _selectedChangeLoaderVersion = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoaderVersionPickerEnabled))]
    [NotifyPropertyChangedFor(nameof(LoaderVersionPlaceholderText))]
    [NotifyPropertyChangedFor(nameof(SelectedChangeLoaderVersionDisplay))]
    [NotifyPropertyChangedFor(nameof(HasVersionChangeDiff))]
    [NotifyCanExecuteChangedFor(nameof(ApplyVersionChangeCommand))]
    private bool _isLoadingChangeLoaderVersions;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VersionChangeModWarningText))]
    private int _versionChangeTotalModsCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVersionChangeModWarning))]
    [NotifyPropertyChangedFor(nameof(CanMigrateModsOnVersionChange))]
    [NotifyPropertyChangedFor(nameof(HasAnyVersionChangeWarning))]
    [NotifyPropertyChangedFor(nameof(VersionChangeModWarningText))]
    private int _versionChangeIncompatibleModsCount;

    public IReadOnlyList<string> VersionChangeIncompatibleModPaths { get; private set; } = Array.Empty<string>();

    public bool HasVersionChangeModWarning => VersionChangeIncompatibleModsCount > 0;

    public bool CanMigrateModsOnVersionChange => HasVersionChangeModWarning && IsChangeLoaderVersionVisible;

    public bool HasAnyVersionChangeWarning => HasVersionChangeModWarning || HasCustomJavaMismatchWarning;

    public string VersionChangeModWarningText =>
        string.Format(L10n.T("vc_mod_warning"), VersionChangeIncompatibleModsCount, VersionChangeTotalModsCount);

    public int TargetRequiredJavaMajor
    {
        get
        {
            var targetVersion = SelectedChangeMcVersion?.Trim();
            return string.IsNullOrWhiteSpace(targetVersion)
                ? RequiredJavaMajor
                : JavaVersionHelper.InferRequiredJavaMajor(targetVersion);
        }
    }

    public string CustomJavaMismatchWarningText =>
        string.Format(L10n.T("vc_custom_java_hint"), TargetRequiredJavaMajor);

    [ObservableProperty]
    private bool _migrateModsOnVersionChange;

    partial void OnMigrateModsOnVersionChangeChanged(bool value)
    {
        if (!_isInitializingVersionChange)
            _userTouchedMigrateModsToggle = true;
    }

    [ObservableProperty]
    private bool _disableIncompatibleModsOnVersionChange = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVersionChangeDiff))]
    [NotifyCanExecuteChangedFor(nameof(ApplyVersionChangeCommand))]
    private bool _createAsNewInstanceOnVersionChange;

    /// <summary>
    /// Informational warning when the user has explicitly configured a Custom Java path
    /// and the target Minecraft version requires a different Java major version.
    /// CustomJavaPath is NEVER automatically overwritten or reset.
    /// </summary>
    public bool HasCustomJavaMismatchWarning
    {
        get
        {
            if (string.IsNullOrWhiteSpace(CustomJavaPath))
                return false;

            var targetVersion = SelectedChangeMcVersion?.Trim();
            if (string.IsNullOrWhiteSpace(targetVersion))
                return false;

            var currentMajor = JavaVersionHelper.InferRequiredJavaMajor(Instance.Version);
            var targetMajor = JavaVersionHelper.InferRequiredJavaMajor(targetVersion);
            return currentMajor != targetMajor;
        }
    }

    public bool HasVersionChangeDiff
    {
        get
        {
            var newVersion = SelectedChangeMcVersion?.Trim() ?? string.Empty;
            var newLoader = string.IsNullOrWhiteSpace(SelectedChangeLoaderType) ? "Vanilla" : SelectedChangeLoaderType.Trim();
            var isVanilla = newLoader.Equals("Vanilla", StringComparison.OrdinalIgnoreCase);
            var newLoaderVer = isVanilla ? string.Empty : (SelectedChangeLoaderVersion?.Trim() ?? string.Empty);

            if (string.IsNullOrWhiteSpace(newVersion))
                return false;

            if (!isVanilla && (IsLoadingChangeLoaderVersions || string.IsNullOrWhiteSpace(newLoaderVer)))
                return false;

            var curVersion = Instance.Version?.Trim() ?? string.Empty;
            var curLoader = string.IsNullOrWhiteSpace(Instance.LoaderType) ? "Vanilla" : Instance.LoaderType.Trim();
            var curLoaderVer = curLoader.Equals("Vanilla", StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : (Instance.LoaderVersion?.Trim() ?? string.Empty);

            return !string.Equals(newVersion, curVersion, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(newLoader, curLoader, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(newLoaderVer, curLoaderVer, StringComparison.OrdinalIgnoreCase);
        }
    }

    [RelayCommand]
    public async Task OpenChangeVersionDialogAsync(CancellationToken cancellationToken = default)
    {
        if (!CanOpenChangeVersionDialog)
            return;

        _isInitializingVersionChange = true;
        _userTouchedMigrateModsToggle = false;
        try
        {
            VersionChangeSearchText = string.Empty;
            VersionChangeShowSnapshots = false;
            MigrateModsOnVersionChange = false;
            DisableIncompatibleModsOnVersionChange = true;
            CreateAsNewInstanceOnVersionChange = false;
            VersionChangeTotalModsCount = 0;
            VersionChangeIncompatibleModsCount = 0;
            VersionChangeIncompatibleModPaths = Array.Empty<string>();

            var currentVersion = Instance.Version?.Trim() ?? string.Empty;
            SelectedChangeMcVersion = currentVersion;
            SelectedChangeLoaderType = string.IsNullOrWhiteSpace(Instance.LoaderType) ? "Vanilla" : Instance.LoaderType.Trim();
            SelectedChangeLoaderVersion = SelectedChangeLoaderType.Equals("Vanilla", StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : (Instance.LoaderVersion?.Trim() ?? string.Empty);

            if (!string.IsNullOrWhiteSpace(currentVersion) && !FilteredChangeVersions.Contains(currentVersion, StringComparer.OrdinalIgnoreCase))
            {
                _isUpdatingVersionChangeCollections = true;
                try
                {
                    FilteredChangeVersions.Clear();
                    FilteredChangeVersions.Add(currentVersion);
                }
                finally
                {
                    _isUpdatingVersionChangeCollections = false;
                }
            }

            IsChangeVersionDialogOpen = true;
        }
        finally
        {
            _isInitializingVersionChange = false;
        }

        OnPropertyChanged(nameof(SelectedChangeMcVersion));
        OnPropertyChanged(nameof(HasVersionChangeDiff));
        OnPropertyChanged(nameof(TargetRequiredJavaMajor));
        OnPropertyChanged(nameof(HasCustomJavaMismatchWarning));
        OnPropertyChanged(nameof(CustomJavaMismatchWarningText));
        OnPropertyChanged(nameof(HasAnyVersionChangeWarning));
        OnPropertyChanged(nameof(VersionChangeModWarningText));
        OnPropertyChanged(nameof(IsLoaderVersionPickerEnabled));
        OnPropertyChanged(nameof(LoaderVersionRowOpacity));
        OnPropertyChanged(nameof(LoaderVersionPlaceholderText));
        OnPropertyChanged(nameof(SelectedChangeLoaderVersionDisplay));
        ApplyVersionChangeCommand.NotifyCanExecuteChanged();

        IsLoadingVersionChangeData = true;
        try
        {
            var loaderFunc = VersionCatalogLoaderOverride ?? MinecraftVersionCatalogHelper.LoadVersionsAsync;
            var loaded = await loaderFunc(cancellationToken);
            _allChangeVersions.Clear();
            _allChangeVersions.AddRange(loaded);
            RebuildFilteredChangeVersions(preferredVersion: Instance.Version?.Trim());
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            LauncherLog.Error("[VersionChange] Failed to load Minecraft versions", ex);
        }
        finally
        {
            IsLoadingVersionChangeData = false;
        }

        await Task.WhenAll(
            RefreshChangeLoaderVersionsAsync(cancellationToken),
            RefreshVersionChangeModAuditAsync(cancellationToken));
    }

    [RelayCommand]
    public void CancelChangeVersionDialog()
    {
        CancelVersionChangeCts();
        IsChangeVersionDialogOpen = false;
    }

    public async Task RefreshChangeLoaderVersionsAsync(CancellationToken cancellationToken = default)
    {
        var cts = ReplaceCts(ref _versionChangeLoaderCts, cancellationToken);
        var token = cts.Token;

        var loader = SelectedChangeLoaderType?.Trim() ?? "Vanilla";
        var mcVersion = SelectedChangeMcVersion?.Trim() ?? string.Empty;

        if (loader.Equals("Vanilla", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(mcVersion))
        {
            _isUpdatingVersionChangeCollections = true;
            try
            {
                AvailableChangeLoaderVersions.Clear();
                SelectedChangeLoaderVersion = string.Empty;
            }
            finally
            {
                _isUpdatingVersionChangeCollections = false;
            }

            IsLoadingChangeLoaderVersions = false;
            OnPropertyChanged(nameof(IsLoaderVersionPickerEnabled));
            OnPropertyChanged(nameof(LoaderVersionPlaceholderText));
            OnPropertyChanged(nameof(SelectedChangeLoaderVersionDisplay));
            OnPropertyChanged(nameof(HasVersionChangeDiff));
            ApplyVersionChangeCommand.NotifyCanExecuteChanged();
            return;
        }

        IsLoadingChangeLoaderVersions = true;
        try
        {
            var builds = LoaderBuildsProviderOverride != null
                ? await LoaderBuildsProviderOverride(mcVersion, loader)
                : await _host.ModLoaderService.GetLoaderBuildsAsync(mcVersion, loader);

            if (token.IsCancellationRequested)
                return;

            var preferred = string.Equals(Instance.LoaderType, loader, StringComparison.OrdinalIgnoreCase)
                && string.Equals(Instance.Version, mcVersion, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(Instance.LoaderVersion)
                && builds.Contains(Instance.LoaderVersion, StringComparer.OrdinalIgnoreCase)
                    ? builds.First(b => string.Equals(b, Instance.LoaderVersion, StringComparison.OrdinalIgnoreCase))
                    : builds.FirstOrDefault() ?? string.Empty;

            _isUpdatingVersionChangeCollections = true;
            try
            {
                AvailableChangeLoaderVersions.Clear();
                foreach (var b in builds)
                    AvailableChangeLoaderVersions.Add(b);

                // Flush BindingExpression cache with an empty value first so Avalonia ComboBox
                // always receives a fresh SelectedItem push even if the previous value matched.
                SelectedChangeLoaderVersion = string.Empty;
                SelectedChangeLoaderVersion = preferred;
            }
            finally
            {
                _isUpdatingVersionChangeCollections = false;
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer selection or dialog close.
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"[VersionChange] Failed to load {loader} builds for {mcVersion}", ex);
            if (!token.IsCancellationRequested)
            {
                _isUpdatingVersionChangeCollections = true;
                try
                {
                    AvailableChangeLoaderVersions.Clear();
                    SelectedChangeLoaderVersion = string.Empty;
                }
                finally
                {
                    _isUpdatingVersionChangeCollections = false;
                }
            }
        }
        finally
        {
            if (ReferenceEquals(_versionChangeLoaderCts, cts))
            {
                IsLoadingChangeLoaderVersions = false;
                OnPropertyChanged(nameof(IsLoaderVersionPickerEnabled));
                OnPropertyChanged(nameof(LoaderVersionPlaceholderText));
                OnPropertyChanged(nameof(SelectedChangeLoaderVersionDisplay));
                OnPropertyChanged(nameof(HasVersionChangeDiff));
                ApplyVersionChangeCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public async Task RefreshVersionChangeModAuditAsync(CancellationToken cancellationToken = default)
    {
        var cts = ReplaceCts(ref _versionChangeAuditCts, cancellationToken);
        var token = cts.Token;

        var targetVersion = SelectedChangeMcVersion?.Trim() ?? string.Empty;
        var targetLoader = string.IsNullOrWhiteSpace(SelectedChangeLoaderType) ? "Vanilla" : SelectedChangeLoaderType.Trim();
        var modsDir = Path.Combine(Instance.Path ?? string.Empty, "mods");

        try
        {
            var (totalCount, incompatiblePaths) = await Task.Run(
                () => InstanceVersionMigrationService.EvaluateModCompatibility(modsDir, targetVersion, targetLoader, token),
                token);

            if (token.IsCancellationRequested)
                return;

            VersionChangeTotalModsCount = totalCount;
            VersionChangeIncompatibleModPaths = incompatiblePaths;
            VersionChangeIncompatibleModsCount = incompatiblePaths.Count;

            if (!_userTouchedMigrateModsToggle)
            {
                var prevInit = _isInitializingVersionChange;
                _isInitializingVersionChange = true;
                try
                {
                    MigrateModsOnVersionChange = HasVersionChangeModWarning && IsChangeLoaderVersionVisible;
                }
                finally
                {
                    _isInitializingVersionChange = prevInit;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer selection.
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"[VersionChange] Failed to analyze mod compatibility for '{modsDir}'", ex);
        }
    }

    private bool CanApplyVersionChange() => !IsRunning && !IsApplyingVersionChange && HasVersionChangeDiff;

    [RelayCommand(CanExecute = nameof(CanApplyVersionChange))]
    public async Task ApplyVersionChangeAsync(CancellationToken cancellationToken = default)
    {
        if (!CanApplyVersionChange())
            return;

        IsApplyingVersionChange = true;
        try
        {
            var migrationService = new InstanceVersionMigrationService(
                _instanceService,
                ContentUpdateServiceOverride ?? _contentUpdateService);

            var request = new InstanceVersionChangeRequest(
                SourceInstance: Instance,
                NewVersion: SelectedChangeMcVersion.Trim(),
                NewLoaderType: string.IsNullOrWhiteSpace(SelectedChangeLoaderType) ? "Vanilla" : SelectedChangeLoaderType.Trim(),
                NewLoaderVersion: SelectedChangeLoaderVersion?.Trim() ?? string.Empty,
                MigrateMods: MigrateModsOnVersionChange,
                DisableIncompatibleMods: DisableIncompatibleModsOnVersionChange,
                CreateAsNewInstance: CreateAsNewInstanceOnVersionChange);

            var result = await migrationService.ApplyAsync(
                request,
                beginSuppressWatcher: () => ModList.BeginSuppressWatcher(),
                endSuppressWatcher: () => ModList.EndSuppressWatcher(),
                cancellationToken: cancellationToken);

            IsChangeVersionDialogOpen = false;

            if (result.CreatedAsNew)
            {
                LastCreatedVersionChangeInstance = result.TargetInstance;
                _instanceService.SetSelectedInstance(result.TargetInstance.Id);
                _host.SyncInstancesFromService();
                _host.NavigateToEditInstance(result.TargetInstance, "Overview");
                _host.ShowToast(FormatCreatedNewToast(result), "success");
                LauncherLog.Info($"[VersionChange] Cloned '{Instance.Name}' -> '{result.TargetInstance.Name}' ({result.TargetInstance.DisplayVersion}), migratedMods={result.MigratedModsCount}, disabledMods={result.DisabledModsCount}");
                return;
            }

            OnPropertyChanged(nameof(HasModsSupport));
            OnPropertyChanged(nameof(HasShaderSupport));
            OnPropertyChanged(nameof(IsModsTab));
            OnPropertyChanged(nameof(IsShaderPacksTab));
            OnPropertyChanged(nameof(RequiredJavaMajor));
            OnPropertyChanged(nameof(JavaCardTitle));
            OnPropertyChanged(nameof(HasCustomJavaMismatchWarning));
            OnPropertyChanged(nameof(CustomJavaMismatchWarningText));
            OnPropertyChanged(nameof(HasAnyVersionChangeWarning));

            UpdateJavaDisplay();
            ValidateJvmArgs();

            if ((SelectedTab == "Mods" && !HasModsSupport) ||
                (SelectedTab == "Shader Packs" && !HasShaderSupport))
            {
                SelectedTab = "Overview";
            }

            ModList.ClearPendingUpdates();
            ResourcePackList.ClearPendingUpdates();
            ShaderList.ClearPendingUpdates();

            if (result.MigratedModsCount > 0 || result.DisabledModsCount > 0)
                await ModList.RefreshAsync();

            OnPropertyChanged(nameof(HasVersionChangeDiff));
            _host.ShowToast(FormatInPlaceToast(result), "success");
            LauncherLog.Info($"[VersionChange] Profile '{Instance.Name}' updated to {Instance.DisplayVersion}, migratedMods={result.MigratedModsCount}, disabledMods={result.DisabledModsCount}");
        }
        catch (OperationCanceledException)
        {
            // Cancelled.
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"[VersionChange] Failed to apply version change for '{Instance.Name}'", ex);
            _host.ShowToast(string.Format(L10n.T("vc_apply_failed"), ex.Message), "error");
        }
        finally
        {
            IsApplyingVersionChange = false;
            ApplyVersionChangeCommand.NotifyCanExecuteChanged();
        }
    }

    private static string FormatInPlaceToast(InstanceVersionChangeResult r) => (r.MigratedModsCount, r.DisabledModsCount) switch
    {
        ( > 0, > 0) => string.Format(L10n.T("vc_applied_toast_migrated_disabled"), r.TargetInstance.DisplayVersion, r.MigratedModsCount, r.DisabledModsCount),
        ( > 0, 0) => string.Format(L10n.T("vc_applied_toast_migrated"), r.TargetInstance.DisplayVersion, r.MigratedModsCount),
        (0, > 0) => string.Format(L10n.T("vc_applied_toast_disabled"), r.TargetInstance.DisplayVersion, r.DisabledModsCount),
        _ => string.Format(L10n.T("vc_applied_toast"), r.TargetInstance.DisplayVersion)
    };

    private static string FormatCreatedNewToast(InstanceVersionChangeResult r) => (r.MigratedModsCount, r.DisabledModsCount) switch
    {
        ( > 0, > 0) => string.Format(L10n.T("vc_created_new_toast_migrated_disabled"), r.TargetInstance.Name, r.MigratedModsCount, r.DisabledModsCount),
        ( > 0, 0) => string.Format(L10n.T("vc_created_new_toast_migrated"), r.TargetInstance.Name, r.MigratedModsCount),
        (0, > 0) => string.Format(L10n.T("vc_created_new_toast_disabled"), r.TargetInstance.Name, r.DisabledModsCount),
        _ => string.Format(L10n.T("vc_created_new_toast"), r.TargetInstance.Name)
    };

    private void RebuildFilteredChangeVersions(string? preferredVersion = null)
    {
        var desired = !string.IsNullOrWhiteSpace(preferredVersion)
            ? preferredVersion.Trim()
            : (!string.IsNullOrWhiteSpace(SelectedChangeMcVersion)
                ? SelectedChangeMcVersion.Trim()
                : Instance.Version?.Trim() ?? string.Empty);

        var filtered = MinecraftVersionCatalogHelper.FilterVersions(
            _allChangeVersions,
            VersionChangeShowSnapshots,
            VersionChangeSearchText,
            alwaysIncludeVersion: string.IsNullOrWhiteSpace(VersionChangeSearchText) ? desired : null);

        var match = filtered.FirstOrDefault(v => string.Equals(v, desired, StringComparison.OrdinalIgnoreCase));

        _isUpdatingVersionChangeCollections = true;
        try
        {
            FilteredChangeVersions.Clear();
            foreach (var v in filtered)
                FilteredChangeVersions.Add(v);

            SelectedChangeMcVersion = string.Empty;
            if (!string.IsNullOrWhiteSpace(match))
                SelectedChangeMcVersion = match;
        }
        finally
        {
            _isUpdatingVersionChangeCollections = false;
        }
    }

    private static CancellationTokenSource ReplaceCts(ref CancellationTokenSource? slot, CancellationToken externalToken)
    {
        var previous = slot;
        if (previous != null)
        {
            try
            {
                previous.Cancel();
                previous.Dispose();
            }
            catch (ObjectDisposedException) { }
        }

        var next = externalToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(externalToken)
            : new CancellationTokenSource();
        slot = next;
        return next;
    }

    private void CancelVersionChangeCts()
    {
        DisposeCts(ref _versionChangeLoaderCts);
        DisposeCts(ref _versionChangeAuditCts);
    }

    private static void DisposeCts(ref CancellationTokenSource? slot)
    {
        var current = slot;
        slot = null;
        if (current == null)
            return;

        try
        {
            current.Cancel();
            current.Dispose();
        }
        catch (ObjectDisposedException) { }
    }

    private void DisposeVersionChange() => CancelVersionChangeCts();
}
