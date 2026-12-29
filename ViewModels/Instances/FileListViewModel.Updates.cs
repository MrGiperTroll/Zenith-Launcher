using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Models.Catalog;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;

namespace ZenithLauncher.ViewModels;

/// <summary>
/// 1-click content update checking and atomic update execution for
/// <see cref="FileListViewModel"/> (mods, resource packs, and shader packs).
/// </summary>
public partial class FileListViewModel
{
    private InstanceModel? _updateInstance;
    private string? _updateContentType;
    private string _updateWorld = string.Empty;
    private ContentUpdateService? _contentUpdateService;
    private Action<string, string>? _showToast;
    private readonly Dictionary<string, ContentUpdateCandidate> _pendingUpdatesByPath = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _updatesCts;

    /// <summary>
    /// True when this section is configured for Modrinth/CurseForge content updates
    /// (mods, resource packs, shader packs, and datapacks).
    /// </summary>
    public bool SupportsContentUpdates =>
        _updateInstance != null && _updateContentType is "mod" or "resourcepack" or "shader" or "datapack";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckUpdatesCommand))]
    [NotifyCanExecuteChangedFor(nameof(UpdateAllCommand))]
    [NotifyPropertyChangedFor(nameof(UpdateAllButtonText))]
    private bool _isCheckingUpdates;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckUpdatesCommand))]
    [NotifyCanExecuteChangedFor(nameof(UpdateAllCommand))]
    [NotifyPropertyChangedFor(nameof(HasAvailableUpdates))]
    [NotifyPropertyChangedFor(nameof(UpdateAllButtonText))]
    private bool _isUpdatingAll;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvailableUpdates))]
    [NotifyPropertyChangedFor(nameof(UpdateAllButtonText))]
    [NotifyCanExecuteChangedFor(nameof(UpdateAllCommand))]
    private int _availableUpdatesCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateAllButtonText))]
    private string? _updateAllProgressText;

    public bool HasAvailableUpdates => SupportsContentUpdates && (AvailableUpdatesCount > 0 || IsUpdatingAll);

    public string UpdateAllButtonText =>
        IsUpdatingAll && !string.IsNullOrWhiteSpace(UpdateAllProgressText)
            ? UpdateAllProgressText
            : string.Format(L10n.T("fl_update_all"), AvailableUpdatesCount);

    public void ConfigureContentUpdates(
        InstanceModel instance,
        string contentType,
        ContentUpdateService? contentUpdateService = null,
        Action<string, string>? showToast = null,
        string world = "")
    {
        ArgumentNullException.ThrowIfNull(instance);

        var normalized = NormalizeUpdateContentType(contentType);
        _updateInstance = normalized != null ? instance : null;
        _updateContentType = normalized;
        _updateWorld = world ?? string.Empty;
        _contentUpdateService = normalized != null ? (contentUpdateService ?? new ContentUpdateService()) : null;
        _showToast = showToast;
        _pendingUpdatesByPath.Clear();
        AvailableUpdatesCount = 0;

        OnPropertyChanged(nameof(SupportsContentUpdates));
        OnPropertyChanged(nameof(HasMoreActions));
        OnPropertyChanged(nameof(HasAvailableUpdates));
        OnPropertyChanged(nameof(UpdateAllButtonText));
        CheckUpdatesCommand.NotifyCanExecuteChanged();
        UpdateAllCommand.NotifyCanExecuteChanged();
    }

    private static string? NormalizeUpdateContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            return null;

        return contentType.Trim().ToLowerInvariant() switch
        {
            "mod" or "mods" => "mod",
            "resourcepack" or "resourcepacks" => "resourcepack",
            "shader" or "shaders" or "shaderpack" or "shaderpacks" => "shader",
            "datapack" or "datapacks" or "data pack" or "data packs" => "datapack",
            _ => null
        };
    }

    private static string NormalizePathKey(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    private bool CanCheckUpdates() => SupportsContentUpdates && !IsCheckingUpdates && !IsUpdatingAll;

    [RelayCommand(CanExecute = nameof(CanCheckUpdates))]
    public async Task CheckUpdatesAsync(CancellationToken cancellationToken = default)
    {
        if (!SupportsContentUpdates || _updateInstance == null || _updateContentType == null || _contentUpdateService == null)
            return;

        if (IsCheckingUpdates || IsUpdatingAll)
            return;

        IsCheckingUpdates = true;
        _showToast?.Invoke(L10n.T("fl_checking_updates"), "info");
        LauncherLog.Info($"[ContentUpdates] Checking updates for '{_folder}' (type={_updateContentType}, loader={_updateInstance.LoaderType}, mc={_updateInstance.Version})");
        CancellationTokenSource? linkedCts = null;
        try
        {
            linkedCts = ReplaceUpdatesCts(cancellationToken);
            var token = linkedCts.Token;

            if (_all.Count == 0)
                await RefreshAsync();

            var candidates = await _contentUpdateService.CheckUpdatesAsync(
                _updateInstance,
                _updateContentType,
                cancellationToken: token,
                world: _updateWorld);

            token.ThrowIfCancellationRequested();

            _pendingUpdatesByPath.Clear();
            foreach (var candidate in candidates)
            {
                if (!string.IsNullOrWhiteSpace(candidate.CurrentFilePath))
                    _pendingUpdatesByPath[NormalizePathKey(candidate.CurrentFilePath)] = candidate;
            }

            ReapplyPendingUpdates();
            LauncherLog.Info($"[ContentUpdates] Check finished for '{_folder}': {AvailableUpdatesCount} update(s) available.");

            if (AvailableUpdatesCount == 0)
                _showToast?.Invoke(L10n.T("fl_updates_none"), "success");
            else
                _showToast?.Invoke(string.Format(L10n.T("fl_updates_found"), AvailableUpdatesCount), "success");
        }
        catch (OperationCanceledException)
        {
            // Cancelled due to navigation, disposal, or superseded check.
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"[ContentUpdates] Failed to check updates for '{_folder}'", ex);
            _showToast?.Invoke(string.Format(L10n.T("fl_updates_check_failed"), ex.Message), "error");
        }
        finally
        {
            IsCheckingUpdates = false;
            if (linkedCts != null && ReferenceEquals(_updatesCts, linkedCts))
                _updatesCts = null;
            linkedCts?.Dispose();
        }
    }

    [RelayCommand]
    public async Task UpdateSingleEntryAsync(InstanceFileEntry? entry, CancellationToken cancellationToken = default)
    {
        if (entry == null || !SupportsContentUpdates || _updateInstance == null || _updateContentType == null || _contentUpdateService == null)
            return;

        var candidate = entry.AvailableUpdate;
        if (candidate == null || entry.IsUpdating || IsUpdatingAll)
            return;

        entry.IsUpdating = true;
        BeginSuppressWatcher();
        try
        {
            var result = await _contentUpdateService.ApplyUpdateAsync(
                _updateInstance,
                _updateContentType,
                candidate,
                cancellationToken,
                _updateWorld);

            if (result.Success)
            {
                _pendingUpdatesByPath.Remove(NormalizePathKey(candidate.CurrentFilePath));
                entry.AvailableUpdate = null;
                await RefreshAsync();
                if (result.MissingDependencies is { Count: > 0 })
                {
                    _showToast?.Invoke(
                        string.Format(L10n.T("fl_update_missing_deps"), entry.Title, string.Join(", ", result.MissingDependencies)),
                        "warning");
                }
                else if (result.InstalledDependencies is { Count: > 0 })
                {
                    _showToast?.Invoke(
                        string.Format(L10n.T("fl_update_single_deps"), entry.Title, candidate.LatestVersionNumber, result.InstalledDependencies.Count),
                        "success");
                }
                else
                {
                    _showToast?.Invoke(
                        string.Format(L10n.T("fl_update_single_done"), entry.Title, candidate.LatestVersionNumber),
                        "success");
                }
            }
            else
            {
                LauncherLog.Error($"[ContentUpdates] Failed to update '{entry.FullPath}': {result.Error}");
                _showToast?.Invoke(
                    string.Format(L10n.T("fl_update_failed"), result.Error ?? "Unknown error"),
                    "error");
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled.
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"[ContentUpdates] Unexpected error updating '{entry.FullPath}'", ex);
            _showToast?.Invoke(string.Format(L10n.T("fl_update_failed"), ex.Message), "error");
        }
        finally
        {
            EndSuppressWatcher();
            entry.IsUpdating = false;
        }
    }

    private bool CanUpdateAll() => SupportsContentUpdates && !IsCheckingUpdates && !IsUpdatingAll && AvailableUpdatesCount > 0;

    [RelayCommand(CanExecute = nameof(CanUpdateAll))]
    public async Task UpdateAllAsync(CancellationToken cancellationToken = default)
    {
        if (!SupportsContentUpdates || _updateInstance == null || _updateContentType == null || _contentUpdateService == null)
            return;

        if (IsCheckingUpdates || IsUpdatingAll)
            return;

        var outdatedEntries = _all.Where(e => e.AvailableUpdate != null).ToList();
        if (outdatedEntries.Count == 0)
            return;

        var candidates = outdatedEntries.Select(e => e.AvailableUpdate!).ToList();

        IsUpdatingAll = true;
        UpdateAllProgressText = string.Format(L10n.T("fl_updating_progress"), 0, candidates.Count);
        foreach (var entry in outdatedEntries)
            entry.IsUpdating = true;

        BeginSuppressWatcher();
        try
        {
            var progress = new Progress<ContentUpdateProgress>(p =>
            {
                UpdateAllProgressText = string.Format(L10n.T("fl_updating_progress"), p.Completed, p.Total);
            });

            var results = await _contentUpdateService.ApplyUpdatesAsync(
                _updateInstance,
                _updateContentType,
                candidates,
                progress,
                cancellationToken,
                _updateWorld);

            var succeededCount = 0;
            var failedCount = 0;
            var missingDeps = new List<string>();
            for (var i = 0; i < results.Count; i++)
            {
                var result = results[i];
                var candidatePath = i < candidates.Count ? candidates[i].CurrentFilePath : string.Empty;
                if (result.Success)
                {
                    succeededCount++;
                    if (!string.IsNullOrWhiteSpace(candidatePath))
                        _pendingUpdatesByPath.Remove(NormalizePathKey(candidatePath));
                    if (result.MissingDependencies is { Count: > 0 })
                        missingDeps.AddRange(result.MissingDependencies);
                }
                else
                {
                    failedCount++;
                    LauncherLog.Error($"[ContentUpdates] Batch update failed for '{candidatePath}': {result.Error}");
                }
            }

            await RefreshAsync();

            if (failedCount == 0 && missingDeps.Count == 0)
                _showToast?.Invoke(string.Format(L10n.T("fl_update_all_done"), succeededCount), "success");
            else if (failedCount == 0)
                _showToast?.Invoke(string.Format(L10n.T("fl_update_missing_deps"), succeededCount, string.Join(", ", missingDeps.Distinct())), "warning");
            else
            {
                var message = string.Format(L10n.T("fl_update_all_partial"), succeededCount, failedCount);
                if (missingDeps.Count > 0)
                    message += "\n" + string.Format(L10n.T("fl_update_missing_deps"), succeededCount, string.Join(", ", missingDeps.Distinct()));
                _showToast?.Invoke(message, "warning");
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled.
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"[ContentUpdates] Unexpected error during UpdateAll for '{_folder}'", ex);
            _showToast?.Invoke(string.Format(L10n.T("fl_update_failed"), ex.Message), "error");
        }
        finally
        {
            EndSuppressWatcher();
            foreach (var entry in _all)
                entry.IsUpdating = false;
            UpdateAllProgressText = null;
            IsUpdatingAll = false;
        }
    }

    internal void ClearPendingUpdates()
    {
        _pendingUpdatesByPath.Clear();
        foreach (var entry in _all)
        {
            if (entry.AvailableUpdate != null)
                entry.AvailableUpdate = null;
        }
        AvailableUpdatesCount = 0;
    }

    private void ReapplyPendingUpdates()
    {
        var activeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var count = 0;

        foreach (var entry in _all)
        {
            var key = NormalizePathKey(entry.FullPath);
            activeKeys.Add(key);

            if (_pendingUpdatesByPath.TryGetValue(key, out var candidate))
            {
                entry.AvailableUpdate = candidate;
                count++;
            }
            else if (entry.AvailableUpdate != null)
            {
                entry.AvailableUpdate = null;
            }
        }

        if (_pendingUpdatesByPath.Count > 0)
        {
            var staleKeys = _pendingUpdatesByPath.Keys.Where(k => !activeKeys.Contains(k)).ToList();
            foreach (var staleKey in staleKeys)
                _pendingUpdatesByPath.Remove(staleKey);
        }

        AvailableUpdatesCount = count;
    }

    private CancellationTokenSource ReplaceUpdatesCts(CancellationToken externalToken)
    {
        var previous = _updatesCts;
        if (previous != null)
        {
            try { previous.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        var linked = externalToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(externalToken)
            : new CancellationTokenSource();
        _updatesCts = linked;
        return linked;
    }

    private void DisposeUpdates()
    {
        var cts = _updatesCts;
        _updatesCts = null;
        if (cts != null)
        {
            try
            {
                cts.Cancel();
                cts.Dispose();
            }
            catch (ObjectDisposedException) { }
        }

        _pendingUpdatesByPath.Clear();
    }
}
