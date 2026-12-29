using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Launch;

namespace ZenithLauncher.ViewModels.Components;

public partial class LaunchViewModel
{
    private enum Work { Play, Repair, Offline }
    private readonly Dictionary<string, string> _names = new();
    private readonly Dictionary<string, Work> _jobs = new();
    private readonly Dictionary<string, Work> _resume = new();
    private readonly Dictionary<string, TransferState> _states = new();
    private InstanceModel? Selected => GetSelectedInstance?.Invoke() ?? _instanceService.GetSelectedInstance();
    private bool HasContinuation => Selected is { } current && _resume.ContainsKey(current.Id);
    public bool CanPrepare => Selected is { IsRunning: false } current && !IsInstanceLaunching(current.Id);
    public bool CanPause => Selected is { } current && _jobs.TryGetValue(current.Id, out var work)
        && work != Work.Offline && IsInstanceLaunching(current.Id);
    public string TransferSummary { get; private set; } = "";
    public string TransferQueue { get; private set; } = "";

    private Preparation Track(string id, CancellationTokenSource owner, bool offline) =>
        new Preparation(offline, state => Dispatcher.UIThread.Post(() =>
        {
            if (!_launchCtsMap.TryGetValue(id, out var live) || live != owner) return;
            _states[id] = state;
            RefreshTransfer();
        })).Enter();

    private void RefreshTransfer()
    {
        var id = Selected?.Id;
        var state = id != null ? _states.GetValueOrDefault(id) : default;
        CurrentDownloadFile = state.File ?? "";
        LaunchProgress = state.Total == 0 ? 0 : 100d * state.Done / state.Total;
        TransferSummary = state.Total == 0 ? "" : $"{state.Done} / {state.Total}";
        if (state.BytesPerSecond > 0 && state.Done < state.Total)
        {
            TransferSummary += $"    {state.BytesPerSecond / 1048576:F2} MiB/s";
            if (state.Seconds is > 0 and < 86400)
                TransferSummary += $"    ~{TimeSpan.FromSeconds(Math.Ceiling(state.Seconds)):g}";
        }
        TransferQueue = string.Join(Environment.NewLine, _jobs.Keys.Where(key => key != id)
            .Select(key => _names.GetValueOrDefault(key, key)));
        OnPropertyChanged(nameof(TransferSummary));
        OnPropertyChanged(nameof(TransferQueue));
        OnPropertyChanged(nameof(CanPrepare));
        OnPropertyChanged(nameof(CanPause));
    }

    [RelayCommand]
    private void PausePreparation()
    {
        if (Selected is not { } current || !CanPause || !_launchCtsMap.TryGetValue(current.Id, out var owner)) return;
        _resume[current.Id] = _jobs[current.Id];
        owner.Cancel();
        StatusText = L10n.T("prep_paused");
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task RepairProfileAsync(InstanceModel? profile)
    {
        if (profile == null || profile.IsRunning || IsInstanceLaunching(profile.Id)) return Task.CompletedTask;
        SelectInstanceRequested?.Invoke(profile);
        return Selected?.Id == profile.Id ? RepairAsync() : Task.CompletedTask;
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task RepairAsync() => PrepareAsync(false);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task CheckOfflineAsync() => PrepareAsync(true);

    private async Task PrepareAsync(bool offline)
    {
        if (Selected is not { } instance || !CanPrepare ||
            Services.Plugins.PluginServiceRegistry.Original(_launchService) is not LaunchService service) return;
        using var owner = new CancellationTokenSource();
        if (!_launchCtsMap.TryAdd(instance.Id, owner)) return;
        _jobs[instance.Id] = offline ? Work.Offline : Work.Repair;
        _names[instance.Id] = instance.Name;
        if (!offline) _resume.Remove(instance.Id);
        using var job = Track(instance.Id, owner, offline);
        try
        {
            instance.IsLaunching = true;
            NotifyInstanceChanged();
            StatusText = L10n.T("prep_checking");
            if (!offline && !await EnsureOptiFineMirrorAcceptedAsync(instance, owner.Token))
            {
                StatusText = L10n.T("mw_status_launch_cancelled");
                return;
            }
            var account = _accountService.GetActiveAccount();
            if (offline && account == null) { StatusText = L10n.T("mw_status_account_required"); return; }
            var result = await Task.Run(() => service.PrepareOnlyAsync(instance, owner.Token, account?.Type), owner.Token);
            owner.Token.ThrowIfCancellationRequested();
            StatusText = offline ? L10n.T("prep_ready") : string.Format(L10n.T("prep_result"), result.Fixed, result.Skipped);
        }
        catch (Exception) when (owner.IsCancellationRequested)
        {
            // Pause or cancel sets the status before the worker returns.
            return;
        }
        catch (Exception ex)
        {
            if (!offline) _resume[instance.Id] = Work.Repair;
            LauncherLog.Error($"Preparation failed for {instance.Name}", ex);
            StatusText = string.Format(L10n.T(offline ? "prep_unavailable" : "mw_status_launch_failed"), ex.Message);
        }
        finally
        {
            if (_launchCtsMap.TryRemove(new KeyValuePair<string, CancellationTokenSource>(instance.Id, owner)))
            {
                _jobs.Remove(instance.Id);
                _names.Remove(instance.Id);
                _states.Remove(instance.Id);
                instance.IsLaunching = false;
                NotifyInstanceChanged();
            }
        }
    }
}
