using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;

namespace ZenithLauncher.ViewModels;

public partial class EditInstanceViewModel
{
    [ObservableProperty] private bool _isUpdatingModpack;
    public bool CanUpdateModpack => Instance.HasModpackIdentity && !IsUpdatingModpack;

    partial void OnIsUpdatingModpackChanged(bool value) => OnPropertyChanged(nameof(CanUpdateModpack));

    [RelayCommand]
    public async Task UpdateModpackAsync()
    {
        if (!Instance.HasModpackIdentity || IsUpdatingModpack) return;
        IsUpdatingModpack = true;
        try
        {
            var apiKey = _host.LauncherSettingsVm?.CurseForgeApiKey;
            _host.ShowToast(L10n.T("mp_update_checking"));
            var available = await ModpackUpdateService.CheckForUpdateAsync(Instance, apiKey);
            if (available == null)
            {
                _host.ShowToast(L10n.T("mp_update_up_to_date"));
                return;
            }

            var result = await ModpackUpdateService.ApplyUpdateAsync(
                _instanceService,
                Instance,
                available,
                apiKey,
                msg =>
                {
                    if (Avalonia.Application.Current == null || Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
                        _host.StatusText = msg;
                    else
                        Avalonia.Threading.Dispatcher.UIThread.Post(() => _host.StatusText = msg);
                });

            if (result.Success)
            {
                OnPropertyChanged(nameof(Instance));
                _host.RefreshState();
                _host.ShowToast(string.Format(L10n.T("mp_update_done"), result.NewVersion));
            }
            else
            {
                _host.ShowToast(string.Format(L10n.T("mp_update_failed"), result.Error ?? "unknown"), "error");
            }
        }
        catch (OperationCanceledException)
        {
            _host.ShowToast(L10n.T("install_cancelled"));
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"[ModpackUpdate] Failed updating '{Instance.Name}'", ex);
            _host.ShowToast(string.Format(L10n.T("mp_update_failed"), ex.Message), "error");
        }
        finally
        {
            IsUpdatingModpack = false;
        }
    }
}
