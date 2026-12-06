using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels.Components;

/// <summary>
/// Prism-style multi-source instance import modal state, validation,
/// custom icon preview, and import execution commands.
/// </summary>
public partial class InstancesViewModel
{
    [ObservableProperty] private bool _isImportPickerOpen;
    [ObservableProperty] private string _importSourceTab = "Single";
    [ObservableProperty] private string _importProfileName = "";
    [ObservableProperty] private string _importProfileGroup = "";
    [ObservableProperty] private string _importCustomIconPath = "";
    [ObservableProperty] private Bitmap? _importCustomIconPreview;
    [ObservableProperty] private string _importSourceInput = "";
    [ObservableProperty] private string _importPreviewText = "";
    [ObservableProperty] private string _importErrorText = "";
    [ObservableProperty] private bool _isImporting;
    private string _lastAutoImportName = "";

    public bool IsImportTabSingle => ImportSourceTab == "Single";
    public bool IsImportTabModrinth => ImportSourceTab == "Modrinth";
    public bool IsImportTabCurseForge => ImportSourceTab == "CurseForge";
    public bool IsImportTabMultiMC => ImportSourceTab == "MultiMC";
    public bool IsImportTabPrism => ImportSourceTab == "Prism";
    public bool HasImportCustomIcon => ImportCustomIconPreview != null;
    public bool HasImportPreview => !string.IsNullOrWhiteSpace(ImportPreviewText);
    public bool HasImportError => !string.IsNullOrWhiteSpace(ImportErrorText);

    public bool IsImportUrlSupportedTab => ImportSourceTab is "Single" or "Modrinth" or "CurseForge";

    public string ImportTabHeading => ImportSourceTab switch
    {
        "Modrinth" => L10n.T("imp_src_modrinth"),
        "CurseForge" => L10n.T("imp_src_curseforge"),
        "MultiMC" => L10n.T("imp_mmc_t"),
        "Prism" => L10n.T("imp_prism_t"),
        _ => L10n.T("imp_single_t")
    };

    public string ImportTabDescription => ImportSourceTab switch
    {
        "Modrinth" => L10n.T("imp_desc_modrinth"),
        "CurseForge" => L10n.T("imp_desc_curseforge"),
        "MultiMC" => L10n.T("imp_mmc_d"),
        "Prism" => L10n.T("imp_prism_d"),
        _ => L10n.T("imp_desc_single")
    };

    public string ImportInputWatermark => ImportSourceTab switch
    {
        "Modrinth" => L10n.T("imp_ph_modrinth"),
        "CurseForge" => L10n.T("imp_ph_curseforge"),
        "MultiMC" => L10n.T("imp_ph_multimc"),
        "Prism" => L10n.T("imp_ph_prism"),
        _ => L10n.T("imp_ph_single")
    };

    public bool CanConfirmImport =>
        !IsImporting &&
        !string.IsNullOrWhiteSpace(ImportSourceInput) &&
        string.IsNullOrWhiteSpace(ImportErrorText);

    partial void OnImportSourceTabChanged(string value)
    {
        OnPropertyChanged(nameof(IsImportTabSingle));
        OnPropertyChanged(nameof(IsImportTabModrinth));
        OnPropertyChanged(nameof(IsImportTabCurseForge));
        OnPropertyChanged(nameof(IsImportTabMultiMC));
        OnPropertyChanged(nameof(IsImportTabPrism));
        OnPropertyChanged(nameof(IsImportUrlSupportedTab));
        OnPropertyChanged(nameof(ImportTabHeading));
        OnPropertyChanged(nameof(ImportTabDescription));
        OnPropertyChanged(nameof(ImportInputWatermark));
        EvaluateImportSourceInput();
    }

    partial void OnImportSourceInputChanged(string value) => EvaluateImportSourceInput();

    partial void OnImportPreviewTextChanged(string value) => OnPropertyChanged(nameof(HasImportPreview));

    partial void OnImportErrorTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasImportError));
        OnPropertyChanged(nameof(CanConfirmImport));
    }

    partial void OnIsImportingChanged(bool value) => OnPropertyChanged(nameof(CanConfirmImport));

    private void EvaluateImportSourceInput()
    {
        ImportErrorText = "";
        ImportPreviewText = "";
        var raw = ImportSourceInput?.Trim() ?? "";
        if (string.IsNullOrEmpty(raw))
        {
            OnPropertyChanged(nameof(CanConfirmImport));
            return;
        }

        if (raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            ImportPreviewText = L10n.T("imp_url_ready");
            OnPropertyChanged(nameof(CanConfirmImport));
            return;
        }

        if (!File.Exists(raw) && !Directory.Exists(raw))
        {
            ImportErrorText = L10n.T("imp_path_missing");
            OnPropertyChanged(nameof(CanConfirmImport));
            return;
        }

        if (File.Exists(raw) && Path.GetExtension(raw).Equals(".rar", StringComparison.OrdinalIgnoreCase))
        {
            ImportErrorText = L10n.T("imp_rar_unsupported");
            OnPropertyChanged(nameof(CanConfirmImport));
            return;
        }

        var found = InstanceImportService.Scan(raw);
        if (found.Count == 0)
        {
            ImportErrorText = L10n.T("imp_not_recognized");
        }
        else if (found.Count == 1)
        {
            var f = found[0];
            var verText = string.IsNullOrWhiteSpace(f.McVersion) ? "Minecraft" : f.McVersion;
            var loaderText = string.IsNullOrWhiteSpace(f.LoaderType) ? "Vanilla" : f.LoaderType;
            ImportPreviewText = $"{f.Name}  •  {verText}  •  {loaderText}";

            if (string.IsNullOrWhiteSpace(ImportProfileName) ||
                string.Equals(ImportProfileName, _lastAutoImportName, StringComparison.Ordinal))
            {
                _lastAutoImportName = f.Name;
                ImportProfileName = f.Name;
            }
        }
        else
        {
            ImportPreviewText = string.Format(L10n.T("imp_found_multiple"), found.Count);
        }

        OnPropertyChanged(nameof(CanConfirmImport));
    }

    private void SetImportCustomIconPreview(Bitmap? next)
    {
        var prev = ImportCustomIconPreview;
        ImportCustomIconPreview = next;
        OnPropertyChanged(nameof(HasImportCustomIcon));
        prev?.Dispose();
    }

    private void ResetImportModalState()
    {
        ImportSourceTab = "Single";
        ImportProfileName = "";
        _lastAutoImportName = "";
        ImportProfileGroup = string.IsNullOrEmpty(SelectedProfileGroup) ? "" : SelectedProfileGroup;
        ImportCustomIconPath = "";
        SetImportCustomIconPreview(null);
        ImportSourceInput = "";
        ImportPreviewText = "";
        ImportErrorText = "";
        IsImporting = false;
    }

    [RelayCommand]
    public async Task ImportInstancesAsync()
    {
        ResetImportModalState();
        IsImportPickerOpen = true;
        await Task.CompletedTask;
    }

    [RelayCommand]
    public void CloseImportPicker()
    {
        if (IsImporting) return;
        IsImportPickerOpen = false;
        SetImportCustomIconPreview(null);
    }

    [RelayCommand]
    public void SelectImportTab(string? tab)
    {
        if (string.IsNullOrWhiteSpace(tab)) return;
        ImportSourceTab = tab;
    }

    [RelayCommand]
    public void PickImportGroup(string? group)
    {
        ImportProfileGroup = group?.Trim() ?? "";
    }

    [RelayCommand]
    public async Task PickImportIconAsync()
    {
        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
        if (topLevel?.StorageProvider == null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L10n.T("imp_pick_icon_title"),
            AllowMultiple = false,
            FileTypeFilter = new[] { FilePickerFileTypes.ImageAll }
        });
        if (files.Count == 0) return;

        var path = files[0].Path.LocalPath;
        if (!File.Exists(path)) return;

        try
        {
            await using var fs = File.OpenRead(path);
            var bmp = Bitmap.DecodeToWidth(fs, 128, BitmapInterpolationMode.MediumQuality);
            ImportCustomIconPath = path;
            SetImportCustomIconPreview(bmp);
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Failed to load custom import icon: {ex.Message}");
        }
    }

    [RelayCommand]
    public void ClearImportIcon()
    {
        ImportCustomIconPath = "";
        SetImportCustomIconPreview(null);
    }

    [RelayCommand]
    public async Task BrowseImportFileAsync()
    {
        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
        if (topLevel?.StorageProvider == null) return;

        var patterns = ImportSourceTab == "Modrinth"
            ? new[] { "*.mrpack", "*.zip" }
            : ImportSourceTab == "CurseForge"
                ? new[] { "*.zip", "*.mrpack" }
                : new[] { "*.zip", "*.mrpack" };

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L10n.T("imp_browse_file"),
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Modpack / Instance Archive") { Patterns = patterns },
                FilePickerFileTypes.All
            }
        });
        if (files.Count > 0)
            ImportSourceInput = files[0].Path.LocalPath;
    }

    [RelayCommand]
    public async Task BrowseImportFolderAsync()
    {
        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
        if (topLevel?.StorageProvider == null) return;

        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = L10n.T("imp_browse_folder"),
            AllowMultiple = false
        });
        if (folders.Count > 0)
            ImportSourceInput = folders[0].Path.LocalPath;
    }

    [RelayCommand]
    public async Task ConfirmImportAsync()
    {
        var source = ImportSourceInput?.Trim() ?? "";
        if (string.IsNullOrEmpty(source) || IsImporting) return;

        var customName = ImportProfileName?.Trim();
        var customIcon = ImportCustomIconPath?.Trim();
        var group = ImportProfileGroup?.Trim();
        var cfApiKey = GetCurseForgeApiKey?.Invoke();

        IsImporting = true;
        ImportErrorText = "";
        OnStatusChanged?.Invoke(L10n.T("profile_importing"));
        try
        {
            ImportResult result;
            if (source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                source.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                result = await Task.Run(() =>
                    InstanceImportService.ImportFromUrlAsync(_instanceService, source, customName: customName, customIconPath: customIcon, group: group, curseForgeApiKey: cfApiKey));
            }
            else
            {
                var detected = InstanceImportService.Detect(source);
                if (detected == ImportSourceKind.None)
                {
                    ImportErrorText = L10n.T("imp_not_recognized");
                    return;
                }
                result = await Task.Run(() =>
                    InstanceImportService.ImportAsync(_instanceService, source, customName: customName, customIconPath: customIcon, group: group, curseForgeApiKey: cfApiKey));
            }

            if (result.Imported <= 0)
            {
                ImportErrorText = result.Warnings.Count > 0 ? result.Warnings[0] : L10n.T("profile_import_none");
                OnStatusChanged?.Invoke(ImportErrorText);
                return;
            }

            var msg = string.Format(L10n.T("profile_imported"), result.Imported, result.Skipped);
            if (result.Warnings.Count > 0)
                msg += " " + result.Warnings[0];

            IsImportPickerOpen = false;
            SetImportCustomIconPreview(null);
            OnStatusChanged?.Invoke(msg);
            RefreshStateRequested?.Invoke();
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Instance import failed", ex);
            ImportErrorText = ex.Message;
            OnStatusChanged?.Invoke(ex.Message);
        }
        finally
        {
            IsImporting = false;
        }
    }

    [RelayCommand]
    public async Task PickImportSingleAsync() => await BrowseImportFileAsync();

    [RelayCommand]
    public async Task PickImportFileAsync() => await BrowseImportFileAsync();

    [RelayCommand]
    public async Task PickImportFolderAsync(string? kind) => await BrowseImportFolderAsync();

    public async Task RunImportProcessAsync(string path)
    {
        var detected = InstanceImportService.Detect(path);
        if (detected == ImportSourceKind.None)
        {
            OnStatusChanged?.Invoke(L10n.T("imp_not_recognized"));
            return;
        }

        IsImportPickerOpen = false;
        OnStatusChanged?.Invoke(L10n.T("profile_importing"));
        try
        {
            var result = await Task.Run(() => InstanceImportService.ImportAsync(_instanceService, path));
            var msg = result.Imported > 0
                ? string.Format(L10n.T("profile_imported"), result.Imported, result.Skipped)
                : L10n.T("profile_import_none");
            if (result.Warnings.Count > 0)
                msg += " " + result.Warnings[0];
            OnStatusChanged?.Invoke(msg);
            RefreshStateRequested?.Invoke();
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Instance import failed", ex);
            OnStatusChanged?.Invoke(ex.Message);
        }
    }
}
