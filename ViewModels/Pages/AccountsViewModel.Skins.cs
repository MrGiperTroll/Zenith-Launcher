using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Controls;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;

namespace ZenithLauncher.ViewModels.Pages;

public sealed partial class CapeOption : ObservableObject, IDisposable
{
    public string Id { get; }
    public string Alias { get; }
    public string Url { get; }
    public byte[]? TextureBytes { get; set; }
    [ObservableProperty] private Bitmap? _previewBitmap;
    public bool HasPreview => PreviewBitmap != null;

    public CapeOption(string id, string alias, string url = "")
    {
        Id = id;
        Alias = alias;
        Url = url;
    }

    partial void OnPreviewBitmapChanged(Bitmap? value) => OnPropertyChanged(nameof(HasPreview));
    public override string ToString() => Alias;
    public void Dispose()
    {
        PreviewBitmap?.Dispose();
        PreviewBitmap = null;
    }
}

public sealed partial class SavedSkinItemViewModel : ObservableObject, IDisposable
{
    public SavedSkinEntry Entry { get; }
    public string Id => Entry.Id;
    public string Name => Entry.Name;
    public string Variant => Entry.Variant;
    public bool IsSlim => string.Equals(Entry.Variant, "slim", StringComparison.OrdinalIgnoreCase);
    public bool IsCurrentAccountSkin { get; }
    public bool CanDelete => !IsCurrentAccountSkin;
    public byte[]? InlineBytes { get; }
    [ObservableProperty] private Bitmap? _thumbnail;
    [ObservableProperty] private bool _isSelected;
    public bool HasThumbnail => Thumbnail != null;

    public SavedSkinItemViewModel(SavedSkinEntry entry, Bitmap? thumbnail, bool isCurrentAccountSkin = false, byte[]? inlineBytes = null)
    {
        Entry = entry;
        _thumbnail = thumbnail;
        IsCurrentAccountSkin = isCurrentAccountSkin;
        InlineBytes = inlineBytes;
    }

    partial void OnThumbnailChanged(Bitmap? value) => OnPropertyChanged(nameof(HasThumbnail));
    public void Dispose()
    {
        Thumbnail?.Dispose();
        Thumbnail = null;
    }
}

public partial class AccountsViewModel
{
    private static readonly HttpClient SkinAssetHttp = new(NetworkUrlSafety.CreateSafeSocketsHttpHandler(
        pooledConnectionLifetime: TimeSpan.FromMinutes(2)))
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    public ObservableCollection<CapeOption> AvailableCapes { get; } = new();
    public ObservableCollection<SavedSkinItemViewModel> SavedSkins { get; } = new();

    [ObservableProperty] private bool _isSkinManagerOpen;
    [ObservableProperty] private AccountModel? _skinTargetAccount;
    [ObservableProperty] private byte[]? _previewSkinBytes;
    [ObservableProperty] private byte[]? _previewCapeBytes;
    [ObservableProperty] private bool _isPreviewSlim;
    [ObservableProperty] private bool _isPreviewElytra;
    [ObservableProperty] private CapeOption? _selectedCape;
    [ObservableProperty] private SavedSkinItemViewModel? _selectedSavedSkin;
    [ObservableProperty] private bool _isSkinBusy;
    [ObservableProperty] private string _skinStatusText = string.Empty;
    [ObservableProperty] private string _skinErrorText = string.Empty;
    [ObservableProperty] private bool _isSkinUrlModalOpen;
    [ObservableProperty] private bool _isSkinUsernameModalOpen;
    [ObservableProperty] private string _skinImportInput = string.Empty;
    [ObservableProperty] private string _skinImportName = string.Empty;
    [ObservableProperty] private bool _isCapeDropdownOpen;

    private bool _skinChangedForUpload;
    private string? _initialCapeId;
    private string? _initialVariant;
    private bool _capeTouched;
    private byte[]? _currentAccountSkinBytes;
    private bool _currentAccountSkinSlim;
    private CancellationTokenSource? _skinLoadCts;
    private int _skinLoadGeneration;

    private (int Generation, CancellationTokenSource Cts) BeginSkinLoad()
    {
        CancelSkinLoad();
        var cts = new CancellationTokenSource();
        _skinLoadCts = cts;
        return (++_skinLoadGeneration, cts);
    }

    private void CancelSkinLoad()
    {
        _skinLoadGeneration++;
        var prev = _skinLoadCts;
        _skinLoadCts = null;
        if (prev != null)
        {
            try { prev.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    public string SkinTargetName => SkinTargetAccount?.Username ?? string.Empty;
    public bool IsSkinTargetMicrosoft => SkinTargetAccount?.Type == AccountType.Microsoft;
    public bool IsSkinTargetElyBy => SkinTargetAccount?.Type == AccountType.ElyBy;
    public bool IsSkinTargetOffline => SkinTargetAccount == null || SkinTargetAccount.Type == AccountType.Offline;
    public bool IsPreviewClassic
    {
        get => !IsPreviewSlim;
        set { if (value) IsPreviewSlim = false; }
    }
    public string SelectedCapeLabel => SelectedCape?.Alias ?? L10n.T("acc_cape_none");
    public Bitmap? SelectedCapePreview => SelectedCape?.PreviewBitmap;
    public bool HasSelectedCapePreview => SelectedCape?.PreviewBitmap != null;
    public bool HasNoSavedSkins => SavedSkins.Count == 0;

    partial void OnIsPreviewSlimChanged(bool value) => OnPropertyChanged(nameof(IsPreviewClassic));

    partial void OnSelectedCapeChanged(CapeOption? value)
    {
        PreviewCapeBytes = value?.TextureBytes;
        OnPropertyChanged(nameof(SelectedCapeLabel));
        OnPropertyChanged(nameof(SelectedCapePreview));
        OnPropertyChanged(nameof(HasSelectedCapePreview));
    }

    partial void OnSkinTargetAccountChanged(AccountModel? value)
    {
        OnPropertyChanged(nameof(SkinTargetName));
        OnPropertyChanged(nameof(IsSkinTargetMicrosoft));
        OnPropertyChanged(nameof(IsSkinTargetElyBy));
        OnPropertyChanged(nameof(IsSkinTargetOffline));
    }

    [RelayCommand]
    public async Task OpenSkinManagerAsync(AccountModel? account)
    {
        var target = account ?? SelectedAccount ?? _accountService.GetActiveAccount();
        if (target == null || _disposed) return;

        var (gen, loadCts) = BeginSkinLoad();
        SkinTargetAccount = target;
        SkinStatusText = string.Empty;
        SkinErrorText = string.Empty;
        _skinChangedForUpload = false;
        _capeTouched = false;
        _initialCapeId = null;
        _initialVariant = null;
        _currentAccountSkinBytes = null;
        _currentAccountSkinSlim = false;
        IsPreviewElytra = false;
        IsSkinUrlModalOpen = false;
        IsSkinUsernameModalOpen = false;
        IsCapeDropdownOpen = false;
        PreviewSkinBytes = null;
        PreviewCapeBytes = null;
        ClearCapes();
        ReloadSavedSkinsLibrary();
        IsSkinManagerOpen = true;

        await LoadAccountSkinAndCapesAsync(target, gen, loadCts, manageBusy: true);
    }

    [RelayCommand]
    public void CloseSkinManager()
    {
        CancelSkinLoad();
        IsSkinUrlModalOpen = false;
        IsSkinUsernameModalOpen = false;
        IsCapeDropdownOpen = false;
        IsSkinManagerOpen = false;
        IsSkinBusy = false;
        SkinStatusText = string.Empty;
        SkinErrorText = string.Empty;
    }

    private void ClearCapes()
    {
        foreach (var c in AvailableCapes) c.Dispose();
        AvailableCapes.Clear();
        SelectedCape = null;
    }

    private void ReloadSavedSkinsLibrary()
    {
        var previousSelectedId = SelectedSavedSkin?.Id;
        foreach (var s in SavedSkins) s.Dispose();
        SavedSkins.Clear();

        var entries = MinecraftSkinLibrary.LoadAll();
        string? currentHash = _currentAccountSkinBytes is { Length: > 0 }
            ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(_currentAccountSkinBytes))
            : null;
        bool currentMatchesSaved = false;

        SavedSkinItemViewModel? restoredSelection = null;
        foreach (var entry in entries)
        {
            var bytes = MinecraftSkinLibrary.ReadBytes(entry);
            if (currentHash != null && bytes is { Length: > 0 } &&
                string.Equals(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), currentHash, StringComparison.Ordinal))
            {
                currentMatchesSaved = true;
            }
            var thumb = MinecraftSkin3DControl.RenderSkinThumbnail(bytes, string.Equals(entry.Variant, "slim", StringComparison.OrdinalIgnoreCase));
            var item = new SavedSkinItemViewModel(entry, thumb);
            if (previousSelectedId != null && string.Equals(item.Id, previousSelectedId, StringComparison.Ordinal))
            {
                item.IsSelected = true;
                restoredSelection = item;
            }
            SavedSkins.Add(item);
        }

        if (_currentAccountSkinBytes is { Length: > 0 } && !currentMatchesSaved)
        {
            var curEntry = new SavedSkinEntry
            {
                Id = "__current__",
                Name = SkinTargetAccount?.Username ?? "Current",
                Variant = _currentAccountSkinSlim ? "slim" : "classic"
            };
            var curThumb = MinecraftSkin3DControl.RenderSkinThumbnail(_currentAccountSkinBytes, _currentAccountSkinSlim);
            var curItem = new SavedSkinItemViewModel(curEntry, curThumb, isCurrentAccountSkin: true, inlineBytes: _currentAccountSkinBytes)
            {
                IsSelected = !_skinChangedForUpload
            };
            SavedSkins.Insert(0, curItem);
            if (curItem.IsSelected && restoredSelection == null)
                restoredSelection = curItem;
        }
        else if (!_skinChangedForUpload && currentHash != null)
        {
            foreach (var item in SavedSkins)
            {
                var bytes = MinecraftSkinLibrary.ReadBytes(item.Entry);
                if (bytes is { Length: > 0 } &&
                    string.Equals(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), currentHash, StringComparison.Ordinal))
                {
                    item.IsSelected = true;
                    if (restoredSelection == null)
                        restoredSelection = item;
                    break;
                }
            }
        }

        SelectedSavedSkin = restoredSelection;
        OnPropertyChanged(nameof(HasNoSavedSkins));
    }

    private static void DisposeCtsAfterTasks(CancellationTokenSource cts, List<Task> tasks)
    {
        if (tasks.Count == 0)
        {
            cts.Dispose();
            return;
        }
        _ = Task.WhenAll(tasks).ContinueWith(static (_, state) =>
        {
            ((CancellationTokenSource)state!).Dispose();
        }, cts, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private async Task LoadAccountSkinAndCapesAsync(AccountModel acc, int gen, CancellationTokenSource loadCts, bool manageBusy, List<Task>? externalCapeTasks = null)
    {
        var ct = loadCts.Token;
        var capeTasks = externalCapeTasks ?? new List<Task>();
        if (manageBusy)
            IsSkinBusy = true;
        try
        {
            if (acc.Type == AccountType.Microsoft)
            {
                var fresh = await _accountService.EnsureSessionFreshAsync(acc.Id, ct: ct) ?? acc;
                ct.ThrowIfCancellationRequested();
                var profile = await MinecraftSkinService.GetProfileAsync(fresh.AccessToken, ct);
                if (_disposed || ct.IsCancellationRequested || gen != _skinLoadGeneration || SkinTargetAccount?.Id != acc.Id) return;

                IsPreviewSlim = string.Equals(profile.ActiveVariant, "slim", StringComparison.OrdinalIgnoreCase);
                _initialVariant = IsPreviewSlim ? "slim" : "classic";

                if (MinecraftSkinLibrary.TryNormalizeSkinTextureUrl(profile.ActiveSkinUrl, out var skinUri) && skinUri != null)
                {
                    try
                    {
                        var skinBytes = await MinecraftSkinLibrary.ReadBoundedBytesAsync(
                            SkinAssetHttp, skinUri, MinecraftSkinLibrary.MaxAssetDownloadBytes, ct);
                        if (_disposed || ct.IsCancellationRequested || gen != _skinLoadGeneration || SkinTargetAccount?.Id != acc.Id) return;
                        _currentAccountSkinBytes = skinBytes;
                        _currentAccountSkinSlim = IsPreviewSlim;
                        PreviewSkinBytes = skinBytes;
                        ReloadSavedSkinsLibrary();
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception ex) { LauncherLog.Warn($"[Skins] Failed loading active skin image: {ex.Message}"); }
                }

                var noneOpt = new CapeOption(string.Empty, L10n.T("acc_cape_none"));
                AvailableCapes.Add(noneOpt);
                CapeOption active = noneOpt;

                foreach (var cape in profile.Capes)
                {
                    var opt = new CapeOption(cape.Id, cape.Alias, cape.Url);
                    AvailableCapes.Add(opt);
                    if (cape.IsActive)
                    {
                        active = opt;
                        _initialCapeId = cape.Id;
                    }
                    capeTasks.Add(LoadCapeTextureAsync(opt, acc.Id, gen, ct));
                }

                _initialCapeId ??= string.Empty;
                SelectedCape = active;
            }
            else if (!string.IsNullOrWhiteSpace(acc.Username))
            {
                try
                {
                    var preferElyBy = acc.Type == AccountType.ElyBy;
                    var (bytes, variant) = await MinecraftSkinLibrary.FetchByUsernameAsync(acc.Username, preferElyBy, ct);
                    if (_disposed || ct.IsCancellationRequested || gen != _skinLoadGeneration || SkinTargetAccount?.Id != acc.Id) return;
                    _currentAccountSkinBytes = bytes;
                    _currentAccountSkinSlim = string.Equals(variant, "slim", StringComparison.OrdinalIgnoreCase);
                    PreviewSkinBytes = bytes;
                    IsPreviewSlim = _currentAccountSkinSlim;
                    ReloadSavedSkinsLibrary();
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    LauncherLog.Warn($"[Skins] Failed loading skin for '{acc.Username}': {ex.Message}");
                    SkinErrorText = L10n.T("acc_skin_load_failed");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!_disposed && gen == _skinLoadGeneration)
            {
                LauncherLog.Warn($"[Skins] Failed loading skin/capes for '{acc.Username}': {ex.Message}");
                SkinErrorText = L10n.T("acc_skin_load_failed");
            }
        }
        finally
        {
            if (manageBusy)
            {
                if (!_disposed && gen == _skinLoadGeneration)
                    IsSkinBusy = false;
                if (ReferenceEquals(_skinLoadCts, loadCts))
                    _skinLoadCts = null;
                DisposeCtsAfterTasks(loadCts, capeTasks);
            }
        }
    }

    private async Task LoadCapeTextureAsync(CapeOption opt, string accountId, int gen, CancellationToken ct)
    {
        if (!MinecraftSkinLibrary.TryNormalizeSkinTextureUrl(opt.Url, out var capeUri) || capeUri == null) return;
        try
        {
            var bytes = await MinecraftSkinLibrary.ReadBoundedBytesAsync(
                SkinAssetHttp, capeUri, MinecraftSkinLibrary.MaxAssetDownloadBytes, ct);
            if (_disposed || ct.IsCancellationRequested || gen != _skinLoadGeneration || bytes.Length == 0 || SkinTargetAccount?.Id != accountId) return;
            var preview = MinecraftSkin3DControl.RenderCapePreview(bytes, scaleFactor: 10);
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (_disposed || ct.IsCancellationRequested || gen != _skinLoadGeneration ||
                    SkinTargetAccount?.Id != accountId || !AvailableCapes.Contains(opt))
                {
                    preview?.Dispose();
                    return;
                }
                opt.TextureBytes = bytes;
                opt.PreviewBitmap = preview;
                if (ReferenceEquals(SelectedCape, opt))
                {
                    PreviewCapeBytes = bytes;
                    OnPropertyChanged(nameof(SelectedCapePreview));
                    OnPropertyChanged(nameof(HasSelectedCapePreview));
                }
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { LauncherLog.Warn($"[Skins] Failed loading cape texture '{opt.Alias}': {ex.Message}"); }
    }

    [RelayCommand]
    private void SelectCape(CapeOption? option)
    {
        if (option == null) return;
        SelectedCape = option;
        _capeTouched = true;
        IsCapeDropdownOpen = false;
    }

    [RelayCommand]
    private void SelectSavedSkin(SavedSkinItemViewModel? item)
    {
        if (item == null) return;
        foreach (var s in SavedSkins) s.IsSelected = ReferenceEquals(s, item);
        SelectedSavedSkin = item;
        var bytes = item.IsCurrentAccountSkin ? item.InlineBytes : MinecraftSkinLibrary.ReadBytes(item.Entry);
        if (bytes != null)
        {
            PreviewSkinBytes = bytes;
            IsPreviewSlim = item.IsSlim;
            _skinChangedForUpload = !item.IsCurrentAccountSkin;
        }
    }

    [RelayCommand]
    private void DeleteSavedSkin(SavedSkinItemViewModel? item)
    {
        if (item == null || item.IsCurrentAccountSkin) return;
        MinecraftSkinLibrary.Delete(item.Id);
        SavedSkins.Remove(item);
        item.Dispose();
        if (ReferenceEquals(SelectedSavedSkin, item)) SelectedSavedSkin = null;
        OnPropertyChanged(nameof(HasNoSavedSkins));
    }

    [RelayCommand]
    private void OpenSkinsFolder() => MinecraftSkinLibrary.OpenFolder();

    [RelayCommand]
    private void OpenSkinUrlModal()
    {
        SkinImportInput = string.Empty;
        SkinImportName = string.Empty;
        IsSkinUsernameModalOpen = false;
        IsSkinUrlModalOpen = true;
    }

    [RelayCommand]
    private void OpenSkinUsernameModal()
    {
        SkinImportInput = string.Empty;
        SkinImportName = string.Empty;
        IsSkinUrlModalOpen = false;
        IsSkinUsernameModalOpen = true;
    }

    [RelayCommand]
    private void CloseSkinImportModals()
    {
        IsSkinUrlModalOpen = false;
        IsSkinUsernameModalOpen = false;
    }

    [RelayCommand]
    private async Task ConfirmImportSkinUrlAsync()
    {
        if (IsSkinBusy || _disposed) return;
        var url = SkinImportInput?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(url)) return;
        IsSkinBusy = true;
        SkinErrorText = string.Empty;
        try
        {
            var bytes = await MinecraftSkinLibrary.DownloadFromUrlAsync(url);
            var label = string.IsNullOrWhiteSpace(SkinImportName) ? "Imported skin" : SkinImportName.Trim();
            var entry = MinecraftSkinLibrary.AddFromBytes(bytes, label, IsPreviewSlim ? "slim" : "classic");
            ReloadSavedSkinsLibrary();
            var created = SavedSkins.FirstOrDefault(s => s.Id == entry.Id);
            if (created != null) SelectSavedSkin(created);
            IsSkinUrlModalOpen = false;
            SkinStatusText = L10n.T("acc_skin_imported");
        }
        catch (InvalidDataException ex)
        {
            SkinErrorText = ex.Message;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[Skins] URL import failed for '{url}': {ex.Message}");
            SkinErrorText = L10n.T(ex is InvalidOperationException ? "imp_url_invalid" : "acc_skin_load_failed");
        }
        finally
        {
            IsSkinBusy = false;
        }
    }

    [RelayCommand]
    private async Task ConfirmImportSkinUsernameAsync()
    {
        if (IsSkinBusy || _disposed) return;
        var name = SkinImportInput?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(name)) return;
        IsSkinBusy = true;
        SkinErrorText = string.Empty;
        try
        {
            var (bytes, variant) = await MinecraftSkinLibrary.FetchByUsernameAsync(name, preferElyBy: IsSkinTargetElyBy);
            var label = string.IsNullOrWhiteSpace(SkinImportName) ? name : SkinImportName.Trim();
            var entry = MinecraftSkinLibrary.AddFromBytes(bytes, label, variant);
            ReloadSavedSkinsLibrary();
            var created = SavedSkins.FirstOrDefault(s => s.Id == entry.Id);
            if (created != null) SelectSavedSkin(created);
            IsSkinUsernameModalOpen = false;
            SkinStatusText = L10n.T("acc_skin_imported");
        }
        catch (InvalidDataException ex)
        {
            SkinErrorText = ex.Message;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[Skins] Username import failed for '{name}': {ex.Message}");
            SkinErrorText = L10n.T("acc_skin_load_failed");
        }
        finally
        {
            IsSkinBusy = false;
        }
    }

    [RelayCommand]
    private async Task ImportSkinFromFileAsync()
    {
        if (IsSkinBusy || _disposed) return;
        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
        if (topLevel?.StorageProvider == null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L10n.T("acc_skin_import_file"),
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("PNG Skin") { Patterns = new[] { "*.png" } } }
        });
        if (files.Count == 0) return;
        var path = files[0].TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

        SkinErrorText = string.Empty;
        try
        {
            var info = new FileInfo(path);
            if (info.Length > 2 * 1024 * 1024)
            {
                SkinErrorText = L10n.T("acc_skin_too_large");
                return;
            }
            var bytes = await File.ReadAllBytesAsync(path);
            var entry = MinecraftSkinLibrary.AddFromBytes(bytes, Path.GetFileNameWithoutExtension(path), IsPreviewSlim ? "slim" : "classic");
            ReloadSavedSkinsLibrary();
            var created = SavedSkins.FirstOrDefault(s => s.Id == entry.Id);
            if (created != null) SelectSavedSkin(created);
            SkinStatusText = L10n.T("acc_skin_imported");
        }
        catch (InvalidDataException ex)
        {
            SkinErrorText = ex.Message;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[Skins] File import failed for '{path}': {ex.Message}");
            SkinErrorText = L10n.T("acc_skin_invalid_file");
        }
    }

    [RelayCommand]
    private async Task ResetSkinAsync()
    {
        var acc = SkinTargetAccount;
        if (acc == null || IsSkinBusy || _disposed) return;

        if (acc.Type != AccountType.Microsoft)
        {
            PreviewSkinBytes = null;
            SkinStatusText = L10n.T("acc_skin_reset_done");
            return;
        }

        var (gen, loadCts) = BeginSkinLoad();
        var ct = loadCts.Token;
        var capeTasks = new List<Task>();
        IsSkinBusy = true;
        SkinErrorText = string.Empty;
        SkinStatusText = string.Empty;
        try
        {
            var fresh = await _accountService.EnsureSessionFreshAsync(acc.Id, ct: ct) ?? acc;
            ct.ThrowIfCancellationRequested();
            await MinecraftSkinService.ResetSkinAsync(fresh.AccessToken, ct);
            if (_disposed || ct.IsCancellationRequested || gen != _skinLoadGeneration) return;
            AccountRow.InvalidateCache(acc.Type, acc.Username);
            var row = AccountRows.FirstOrDefault(r => r.Model.Id == acc.Id);
            if (row != null) _ = row.LoadHeadAsync();
            ClearCapes();
            _currentAccountSkinBytes = null;
            _currentAccountSkinSlim = false;
            _initialCapeId = null;
            _initialVariant = null;
            _capeTouched = false;
            PreviewSkinBytes = null;
            PreviewCapeBytes = null;
            await LoadAccountSkinAndCapesAsync(acc, gen, loadCts, manageBusy: false, capeTasks);
            if (_disposed || ct.IsCancellationRequested || gen != _skinLoadGeneration) return;
            _skinChangedForUpload = false;
            SkinStatusText = L10n.T("acc_skin_reset_done");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!_disposed && gen == _skinLoadGeneration)
            {
                LauncherLog.Warn($"[Skins] Reset failed for '{acc.Username}': {ex.Message}");
                SkinErrorText = L10n.T("acc_skin_load_failed");
            }
        }
        finally
        {
            if (!_disposed && gen == _skinLoadGeneration)
                IsSkinBusy = false;
            if (ReferenceEquals(_skinLoadCts, loadCts))
                _skinLoadCts = null;
            DisposeCtsAfterTasks(loadCts, capeTasks);
        }
    }

    [RelayCommand]
    private async Task ApplySkinAndCapeAsync()
    {
        var acc = SkinTargetAccount;
        if (acc == null || IsSkinBusy || _disposed) return;

        if (acc.Type != AccountType.Microsoft)
        {
            CloseSkinManager();
            return;
        }

        IsSkinBusy = true;
        SkinErrorText = string.Empty;
        SkinStatusText = string.Empty;
        try
        {
            var fresh = await _accountService.EnsureSessionFreshAsync(acc.Id) ?? acc;
            if (string.IsNullOrWhiteSpace(fresh.AccessToken))
            {
                SkinErrorText = L10n.T("acc_skin_load_failed");
                return;
            }
            bool changedAny = false;
            var currentVariant = IsPreviewSlim ? "slim" : "classic";
            bool variantChanged = _initialVariant != null &&
                                  !string.Equals(currentVariant, _initialVariant, StringComparison.OrdinalIgnoreCase);

            if ((_skinChangedForUpload || variantChanged) && PreviewSkinBytes is { Length: > 0 })
            {
                await MinecraftSkinService.UploadSkinAsync(fresh.AccessToken, PreviewSkinBytes, currentVariant);
                _skinChangedForUpload = false;
                _initialVariant = currentVariant;
                _currentAccountSkinBytes = PreviewSkinBytes;
                _currentAccountSkinSlim = IsPreviewSlim;
                AccountRow.InvalidateCache(acc.Type, acc.Username);
                var row = AccountRows.FirstOrDefault(r => r.Model.Id == acc.Id);
                if (row != null) _ = row.LoadHeadAsync();
                changedAny = true;
            }

            if (_capeTouched || !string.Equals(SelectedCape?.Id ?? string.Empty, _initialCapeId ?? string.Empty, StringComparison.Ordinal))
            {
                await MinecraftSkinService.SetActiveCapeAsync(fresh.AccessToken, SelectedCape?.Id);
                changedAny = true;
            }

            OnStatusMessage?.Invoke(L10n.T(changedAny ? "acc_skin_uploaded" : "acc_skin_saved_no_changes"));
            CloseSkinManager();
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"[Skins] Failed applying skin/cape for '{acc.Username}'", ex);
            SkinErrorText = L10n.T("acc_skin_load_failed");
        }
        finally
        {
            IsSkinBusy = false;
        }
    }

    [RelayCommand]
    private void OpenElySkinsPage()
    {
        CatalogDownloadHelper.OpenUrlExternal(MinecraftSkinService.ElySkinsUrl, "Open Ely.by skins page");
    }
}
