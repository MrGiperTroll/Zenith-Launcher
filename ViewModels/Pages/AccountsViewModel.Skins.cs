using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels.Pages;

public sealed record CapeOption(string Id, string Alias)
{
    public override string ToString() => Alias;
}

public partial class AccountsViewModel
{
    public ObservableCollection<string> SkinVariants { get; } = new(new[] { "Classic", "Slim" });
    public ObservableCollection<CapeOption> AvailableCapes { get; } = new();

    [ObservableProperty] private string _selectedSkinVariant = "Classic";
    [ObservableProperty] private CapeOption? _selectedCape;
    [ObservableProperty] private bool _isSkinBusy;
    [ObservableProperty] private string _skinStatusText = string.Empty;
    [ObservableProperty] private string _skinErrorText = string.Empty;

    public bool IsActiveMicrosoft => SelectedAccount?.Type == AccountType.Microsoft;
    public bool IsActiveElyBy => SelectedAccount?.Type == AccountType.ElyBy;
    public bool IsActiveOffline => SelectedAccount == null || SelectedAccount.Type == AccountType.Offline;
    public bool HasCapesLoaded => AvailableCapes.Count > 0;

    private string? _lastLoadedCapeAccountId;

    partial void OnSelectedAccountChanged(AccountModel? value)
    {
        OnPropertyChanged(nameof(IsActiveMicrosoft));
        OnPropertyChanged(nameof(IsActiveElyBy));
        OnPropertyChanged(nameof(IsActiveOffline));
        SkinStatusText = string.Empty;
        SkinErrorText = string.Empty;

        if (value?.Type == AccountType.Microsoft &&
            !string.Equals(_lastLoadedCapeAccountId, value.Id, StringComparison.Ordinal))
        {
            _lastLoadedCapeAccountId = value.Id;
            _ = LoadCapesAsync();
        }
        else if (value?.Type != AccountType.Microsoft)
        {
            _lastLoadedCapeAccountId = null;
            AvailableCapes.Clear();
            SelectedCape = null;
            OnPropertyChanged(nameof(HasCapesLoaded));
        }
    }

    [RelayCommand]
    public async Task LoadCapesAsync()
    {
        var acc = SelectedAccount;
        if (acc == null || acc.Type != AccountType.Microsoft || IsSkinBusy || _disposed) return;

        IsSkinBusy = true;
        SkinErrorText = string.Empty;
        try
        {
            var fresh = await _accountService.EnsureSessionFreshAsync(acc.Id) ?? acc;
            var profile = await MinecraftSkinService.GetProfileAsync(fresh.AccessToken);
            if (_disposed || SelectedAccount?.Id != acc.Id) return;

            SelectedSkinVariant = string.Equals(profile.ActiveVariant, "slim", StringComparison.OrdinalIgnoreCase)
                ? "Slim" : "Classic";

            AvailableCapes.Clear();
            var noneOpt = new CapeOption(string.Empty, L10n.T("acc_cape_none"));
            AvailableCapes.Add(noneOpt);
            CapeOption? active = noneOpt;
            foreach (var cape in profile.Capes)
            {
                var opt = new CapeOption(cape.Id, cape.Alias);
                AvailableCapes.Add(opt);
                if (cape.IsActive) active = opt;
            }
            SelectedCape = active;
            OnPropertyChanged(nameof(HasCapesLoaded));
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[Skins] Failed loading Minecraft profile for '{acc.Username}': {ex.Message}");
            SkinErrorText = L10n.T("acc_skin_load_failed");
        }
        finally
        {
            IsSkinBusy = false;
        }
    }

    [RelayCommand]
    public async Task UploadSkinAsync()
    {
        var acc = SelectedAccount;
        if (acc == null || acc.Type != AccountType.Microsoft || IsSkinBusy || _disposed) return;

        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
        if (topLevel?.StorageProvider == null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L10n.T("acc_skin_upload"),
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("PNG Skin") { Patterns = new[] { "*.png" } } }
        });
        if (files.Count == 0) return;

        var path = files[0].TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

        IsSkinBusy = true;
        SkinStatusText = string.Empty;
        SkinErrorText = string.Empty;
        try
        {
            var bytes = await File.ReadAllBytesAsync(path);
            var (valid, err) = MinecraftSkinService.ValidateSkinPng(bytes);
            if (!valid)
            {
                SkinErrorText = err ?? L10n.T("acc_skin_invalid_file");
                return;
            }

            var fresh = await _accountService.EnsureSessionFreshAsync(acc.Id) ?? acc;
            var variant = string.Equals(SelectedSkinVariant, "Slim", StringComparison.OrdinalIgnoreCase) ? "slim" : "classic";
            await MinecraftSkinService.UploadSkinAsync(fresh.AccessToken, bytes, variant);

            AccountRow.InvalidateCache(acc.Username);
            var row = AccountRows.FirstOrDefault(r => r.Model.Id == acc.Id);
            if (row != null) _ = row.LoadHeadAsync();
            SkinStatusText = L10n.T("acc_skin_uploaded");
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"[Skins] Failed uploading skin for '{acc.Username}'", ex);
            SkinErrorText = ex.Message;
        }
        finally
        {
            IsSkinBusy = false;
        }
    }

    [RelayCommand]
    public async Task ApplyCapeAsync()
    {
        var acc = SelectedAccount;
        if (acc == null || acc.Type != AccountType.Microsoft || IsSkinBusy || _disposed) return;

        IsSkinBusy = true;
        SkinStatusText = string.Empty;
        SkinErrorText = string.Empty;
        try
        {
            var fresh = await _accountService.EnsureSessionFreshAsync(acc.Id) ?? acc;
            await MinecraftSkinService.SetActiveCapeAsync(fresh.AccessToken, SelectedCape?.Id);
            SkinStatusText = L10n.T("acc_cape_updated");
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"[Skins] Failed updating cape for '{acc.Username}'", ex);
            SkinErrorText = ex.Message;
        }
        finally
        {
            IsSkinBusy = false;
        }
    }

    [RelayCommand]
    private void OpenElySkinsPage()
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = MinecraftSkinService.ElySkinsUrl, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[Skins] Cannot open Ely.by skins page: {ex.Message}");
        }
    }
}
