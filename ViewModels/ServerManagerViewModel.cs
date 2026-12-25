using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels.Common;

namespace ZenithLauncher.ViewModels;

public partial class ServerManagerViewModel : ViewModelBase, IDisposable
{
    private readonly string _serversDatPath;

    public ObservableCollection<ServerEntry> Servers { get; } = new();

    [ObservableProperty] private string _statusText = "";

    [ObservableProperty] private bool _isEditorOpen;

    [ObservableProperty] private string _editorName = "";

    [ObservableProperty] private string _editorIp = "";

    [ObservableProperty] private bool _editorAcceptTextures;

    [ObservableProperty] private bool _editorHideAddress;

    private ServerEntry? _editing;
    private byte[] _editorIconBytes = Array.Empty<byte>();
    private bool _readFailed;

    public ServerManagerViewModel(string serversDatPath)
    {
        _serversDatPath = serversDatPath;
        Reload();
    }

    private void Reload()
    {
        Servers.Clear();
        try
        {
            foreach (var server in ServersDatService.Read(_serversDatPath))
                Servers.Add(server);
            _readFailed = false;
        }
        catch (Exception ex)
        {
            _readFailed = true;
            LauncherLog.Error("Failed to read servers.dat", ex);
            StatusText = string.Format(L10n.T("sm_load_failed"), ex.Message);
            return;
        }
        StatusText = Servers.Count == 0
            ? "No servers. Add your first server below."
            : $"{Servers.Count} server(s) in servers.dat";
    }

    private void ClearEditor()
    {
        _editing = null;
        _editorIconBytes = Array.Empty<byte>();
        EditorName = "";
        EditorIp = "";
        EditorAcceptTextures = false;
        EditorHideAddress = false;
        IsEditorOpen = false;
    }

    [RelayCommand]
    private void AddServer()
    {
        if (_readFailed) return;
        _editing = null;
        _editorIconBytes = Array.Empty<byte>();
        EditorName = "";
        EditorIp = "";
        EditorAcceptTextures = false;
        EditorHideAddress = false;
        IsEditorOpen = true;
    }

    [RelayCommand]
    private void EditServer(ServerEntry entry)
    {
        if (entry == null) return;
        _editing = entry;
        _editorIconBytes = entry.IconBytes is { Length: > 0 } ? entry.IconBytes.ToArray() : Array.Empty<byte>();
        EditorName = entry.Name;
        EditorIp = entry.Ip;
        EditorAcceptTextures = entry.AcceptTextures;
        EditorHideAddress = entry.HideAddress;
        IsEditorOpen = true;
    }

    [RelayCommand]
    private async Task CopyIpAsync(ServerEntry? entry)
    {
        if (entry == null || string.IsNullOrWhiteSpace(entry.Ip)) return;
        try
        {
            var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d ? d.MainWindow : null;
            if (topLevel?.Clipboard != null)
            {
                var transfer = new DataTransfer();
                transfer.Add(DataTransferItem.CreateText(entry.Ip));
                await topLevel.Clipboard.SetDataAsync(transfer);
                StatusText = string.Format(L10n.T("sm_copied_ip"), entry.Ip);
            }
        }
        catch { }
    }

    [RelayCommand]
    private void DeleteServer(ServerEntry entry)
    {
        if (entry == null) return;
        Servers.Remove(entry);
        Save();
    }

    [RelayCommand]
    private async Task PickIconAsync()
    {
        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
        if (topLevel?.StorageProvider == null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L10n.T("sm_select_icon"),
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType(L10n.T("ft_png_image")) { Patterns = new[] { "*.png" } } }
        });
        if (files.Count == 0) return;

        var localPath = files[0].TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(localPath))
        {
            StatusText = string.Format(L10n.T("sm_icon_load_failed"), "File is not local.");
            return;
        }

        try
        {
            await using var fs = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (fs.Length > ServersDatService.MaxIconRawBytes)
            {
                StatusText = L10n.T("sm_icon_too_large");
                return;
            }

            using var ms = new MemoryStream((int)Math.Min(fs.Length, ServersDatService.MaxIconRawBytes));
            var buffer = new byte[8192];
            int read;
            while ((read = await fs.ReadAsync(buffer)) > 0)
            {
                if (ms.Length + read > ServersDatService.MaxIconRawBytes)
                {
                    StatusText = L10n.T("sm_icon_too_large");
                    return;
                }
                ms.Write(buffer, 0, read);
            }
            TrySetEditorIconBytes(ms.ToArray());
        }
        catch (Exception ex)
        {
            StatusText = string.Format(L10n.T("sm_icon_load_failed"), ex.Message);
        }
    }

    internal bool TrySetEditorIconBytes(byte[] bytes)
    {
        if (!ServersDatService.IsIconWithinNbtLimit(bytes))
        {
            StatusText = L10n.T("sm_icon_too_large");
            return false;
        }
        _editorIconBytes = bytes.Length > 0 ? bytes.ToArray() : Array.Empty<byte>();
        StatusText = L10n.T("sm_icon_selected");
        return true;
    }

    [RelayCommand]
    private void CancelEdit()
    {
        ClearEditor();
    }

    [RelayCommand]
    private void SaveEditor()
    {
        if (_readFailed) return;
        if (string.IsNullOrWhiteSpace(EditorName) || string.IsNullOrWhiteSpace(EditorIp))
        {
            StatusText = L10n.T("sm_name_ip_required");
            return;
        }

        if (_editing == null)
        {
            Servers.Add(new ServerEntry
            {
                Name = EditorName.Trim(),
                Ip = EditorIp.Trim(),
                AcceptTextures = EditorAcceptTextures,
                HideAddress = EditorHideAddress,
                IconBytes = _editorIconBytes.Length > 0 ? _editorIconBytes.ToArray() : Array.Empty<byte>()
            });
        }
        else
        {
            _editing.Name = EditorName.Trim();
            _editing.Ip = EditorIp.Trim();
            _editing.AcceptTextures = EditorAcceptTextures;
            _editing.HideAddress = EditorHideAddress;
            _editing.IconBytes = _editorIconBytes.Length > 0 ? _editorIconBytes.ToArray() : Array.Empty<byte>();
        }

        Save();
        ClearEditor();
    }

    private void Save()
    {
        if (_readFailed) return;
        try
        {
            ServersDatService.Write(_serversDatPath, Servers.ToList());
            StatusText = string.Format(L10n.T("sm_saved_count"), Servers.Count);
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to save servers.dat", ex);
            Reload();
            _editing = null;
            if (!_readFailed) StatusText = string.Format(L10n.T("sm_save_failed"), ex.Message);
        }
    }

    public void Dispose()
    {
        ClearEditor();
        foreach (var s in Servers)
            s.IconBytes = Array.Empty<byte>();
        Servers.Clear();
    }
}