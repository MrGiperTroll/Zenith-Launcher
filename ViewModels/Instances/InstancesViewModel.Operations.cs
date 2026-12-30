using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Instances;
using ZenithLauncher.ViewModels.Pages;

namespace ZenithLauncher.ViewModels.Components;

/// <summary>
/// Profile management operations: shortcuts, editing, cloning, renaming, icons,
/// folder shortcuts, content browser navigation, exports, and deletion.
/// </summary>
public partial class InstancesViewModel
{
    private readonly System.Collections.Generic.Dictionary<string, string> _inlineRenamePreviousNames = new(StringComparer.OrdinalIgnoreCase);

    [RelayCommand]
    public Task CreateDesktopShortcutAsync(InstanceModel instance) =>
        CreateDesktopShortcutAsync(instance, extraLaunchArgs: null, suggestedName: null);

    public async Task CreateDesktopShortcutAsync(InstanceModel instance, string? extraLaunchArgs, string? suggestedName)
    {
        var inst = instance ?? SelectedInstance;
        if (inst == null) return;

        var shortcutLabel = string.IsNullOrWhiteSpace(suggestedName) ? inst.Name : suggestedName.Trim();
        var safeFileName = string.Concat(shortcutLabel.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        if (string.IsNullOrWhiteSpace(safeFileName)) safeFileName = inst.Name;

        try
        {
            if (!OperatingSystem.IsWindows())
            {
                OnStatusChanged?.Invoke(L10n.T("mw_status_shortcut_os"));
                return;
            }

            var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
                ? desktop.MainWindow
                : null;

            string shortcutPath;
            if (topLevel?.StorageProvider != null)
            {
                var desktopDir = await topLevel.StorageProvider.TryGetFolderFromPathAsync(
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));

                var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = L10n.T("btn_shortcut"),
                    SuggestedFileName = $"{safeFileName}.lnk",
                    DefaultExtension = "lnk",
                    SuggestedStartLocation = desktopDir,
                    FileTypeChoices = new[]
                    {
                        new FilePickerFileType("Shortcut (*.lnk)") { Patterns = new[] { "*.lnk" } }
                    }
                });

                if (file == null) return;
                shortcutPath = file.Path.LocalPath;
            }
            else
            {
                var desktopPath = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                shortcutPath = Path.Combine(desktopPath, $"{safeFileName}.lnk");
            }

            var exePath = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
            if (string.IsNullOrEmpty(exePath)) return;
            var workDir = AppDomain.CurrentDomain.BaseDirectory;

            var created = InstanceShortcutService.CreateWindowsShortcut(inst, shortcutPath, exePath, workDir, extraLaunchArgs, shortcutLabel);
            OnStatusChanged?.Invoke(created
                ? string.Format(L10n.T("mw_status_shortcut_done"), shortcutLabel)
                : L10n.T("mw_status_shortcut_failed"));
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to create shortcut", ex);
            OnStatusChanged?.Invoke(L10n.T("mw_status_shortcut_failed"));
        }
    }

    [RelayCommand]
    public void EditInstance(InstanceModel instance)
    {
        var inst = instance ?? SelectedInstance;
        if (inst == null) return;
        SelectInstance(inst);
        OpenEditInstanceWindow(inst);
    }

    public void OpenEditInstanceWindow(InstanceModel instance)
    {
        _getNavigation().NavigateToEditInstance(instance);
    }

    public void CloseEditInstanceWindow(EditInstanceViewModel viewModel)
    {
        _getNavigation().GoBack();
    }

    [RelayCommand]
    public async Task OpenCopyDialog(InstanceModel instance)
    {
        var inst = instance ?? SelectedInstance;
        if (inst == null) return;

        var existingNames = _instanceService.GetInstances().Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var suffix = L10n.T("inst_copy_suffix");
        string copyName = $"{inst.Name} ({suffix})";
        int counter = 2;
        while (existingNames.Contains(copyName))
        {
            copyName = $"{inst.Name} ({suffix} {counter})";
            counter++;
        }

        OnStatusChanged?.Invoke(string.Format(L10n.T("mw_status_cloning"), inst.Name));
        InstanceModel created;
        try
        {
            using var sourceLease = _instanceService.BeginProfileUse(inst, editing: true);
            using var stage = new ProfileStage(copyName, inst.Version, inst.LoaderType, inst.LoaderVersion);
            stage.Profile.Group = inst.Group;
            var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(inst.Path)) + Path.DirectorySeparatorChar;
            if (stage.Profile.Path.StartsWith(source, StringComparison.OrdinalIgnoreCase))
                throw new IOException(source);
            await Task.Run(() => CopyTree(source, stage.Profile.Path));
            InstanceVersionMigrationService.CopyProfileSettings(inst, stage.Profile);
            if (inst.HasModpackIdentity)
            {
                stage.Profile.ModpackId = inst.ModpackId;
                stage.Profile.ModpackSource = inst.ModpackSource;
                stage.Profile.ModpackVersion = inst.ModpackVersion;
            }
            created = stage.Publish(_instanceService, default, inst.Id);
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to clone profile '{inst.Name}'", ex);
            OnStatusChanged?.Invoke(string.Format(L10n.T("mp_create_failed"), copyName));
            return;
        }

        Instances.Add(created);
        RefreshGroupsAndFilter();
        SelectedInstance = created;
        OnStatusChanged?.Invoke(string.Format(L10n.T("mw_status_cloned"), copyName));
    }

    private static void CopyTree(string sourceDir, string destinationDir)
    {
        var dir = new DirectoryInfo(sourceDir);
        if (!dir.Exists) throw new DirectoryNotFoundException(sourceDir);
        if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException(sourceDir);

        Directory.CreateDirectory(destinationDir);
        foreach (var file in dir.GetFiles())
        {
            if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            if (file.Name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) continue;
            file.CopyTo(Path.Combine(destinationDir, file.Name), true);
        }

        foreach (var subDir in dir.GetDirectories())
        {
            if (subDir.Name.Equals(".fabric", StringComparison.OrdinalIgnoreCase) ||
                subDir.Name.Equals(".quilt", StringComparison.OrdinalIgnoreCase) ||
                subDir.Name.Equals("crash-reports", StringComparison.OrdinalIgnoreCase))
                continue;

            CopyTree(subDir.FullName, Path.Combine(destinationDir, subDir.Name));
        }
    }

    [RelayCommand]
    public void StartRenameInstance(InstanceModel instance)
    {
        if (instance == null || instance.IsRunning || instance.IsLaunching || _getLaunch().IsInstanceLaunching(instance.Id)) return;
        _inlineRenamePreviousNames[instance.Id] = instance.Name;
        instance.IsEditingName = true;
    }

    [RelayCommand]
    public async Task FinishRenameInstanceAsync(InstanceModel instance)
    {
        if (instance == null) return;
        instance.IsEditingName = false;

        var requestedName = instance.Name;
        bool hasReliablePrevious = _inlineRenamePreviousNames.Remove(instance.Id, out var previousName);
        if (!hasReliablePrevious && ReferenceEquals(SelectedInstance, instance) && _preRenameName != null)
        {
            previousName = _preRenameName;
            hasReliablePrevious = true;
        }
        if (!hasReliablePrevious)
        {
            var savedName = _instanceService.GetInstances()
                .FirstOrDefault(i => string.Equals(i.Id, instance.Id, StringComparison.OrdinalIgnoreCase))?.Name;
            if (savedName != null && !string.Equals(savedName, requestedName, StringComparison.Ordinal))
                previousName = savedName;
        }

        var trimmed = requestedName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            instance.Name = previousName ?? requestedName ?? string.Empty;
            OnStatusChanged?.Invoke(L10n.T("rename_empty"));
            return;
        }

        if (hasReliablePrevious && string.Equals(trimmed, previousName, StringComparison.Ordinal))
        {
            instance.Name = previousName!;
            return;
        }

        if (WindowsPathSafety.IsWindowsReservedName(trimmed))
        {
            instance.Name = previousName ?? requestedName ?? string.Empty;
            OnStatusChanged?.Invoke(L10n.T("rename_error"));
            return;
        }

        try
        {
            var (ok, error) = await _instanceService.RenameInstanceAsync(instance, trimmed);
            if (!ok)
            {
                instance.Name = previousName ?? requestedName ?? string.Empty;
                OnStatusChanged?.Invoke(error ?? L10n.T("rename_error"));
                return;
            }
            if (ReferenceEquals(SelectedInstance, instance))
                _preRenameName = instance.Name;
            RefreshStateRequested?.Invoke();
        }
        catch (OperationCanceledException)
        {
            instance.Name = previousName ?? requestedName ?? string.Empty;
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to rename profile '{requestedName}'", ex);
            instance.Name = previousName ?? requestedName ?? string.Empty;
            OnStatusChanged?.Invoke(L10n.T("rename_error"));
        }
    }

    [RelayCommand]
    public async Task ChangeInstanceIconAsync(InstanceModel instance)
    {
        var inst = instance ?? SelectedInstance;
        if (inst == null) return;

        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;

        if (topLevel?.StorageProvider != null)
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = L10n.T("imp_pick_icon_title"),
                AllowMultiple = false,
                FileTypeFilter = new[] { FilePickerFileTypes.ImageAll }
            });

            if (files.Count > 0)
            {
                var srcFile = files[0].TryGetLocalPath();
                if (string.IsNullOrWhiteSpace(srcFile)) return;
                try
                {
                    var destIcon = InstanceEditorFiles.CopyIconFile(inst.Path, srcFile);
                    inst.IconPath = destIcon;
                    await _instanceService.SaveInstanceAsync(inst);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    LauncherLog.Error($"Failed to change icon for profile '{inst.Name}'", ex);
                    OnStatusChanged?.Invoke(ex.Message);
                    return;
                }
                RefreshStateRequested?.Invoke();
            }
        }
    }

    [RelayCommand]
    public void OpenProfileFolder(InstanceModel instance)
    {
        var inst = instance ?? SelectedInstance;
        var targetDir = FolderOpener.ResolveInstanceFolderPath(inst);
        if (string.IsNullOrWhiteSpace(targetDir)) return;

        try
        {
            if (FolderOpener.EnsureAndOpen(targetDir, FolderOpenHandler)
                && inst != null
                && string.IsNullOrWhiteSpace(inst.Path))
            {
                inst.Path = targetDir;
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to open profile folder '{targetDir}': {ex.Message}");
        }
    }

    [RelayCommand]
    public void OpenProfileBrowseMods(InstanceModel instance)
    {
        var inst = instance ?? SelectedInstance;
        if (inst == null) return;
        SelectInstance(inst);

        var contentType = ModpacksBrowserViewModel.IsLoaderWithModsSupport(inst.LoaderType)
            ? "mod"
            : "resourcepack";
        var sourceTab = contentType == "mod" ? "Mods" : "Resource Packs";
        _getNavigation().NavigateToInstanceCatalog(inst, contentType, selectedWorld: null, sourceInstanceTab: sourceTab);
    }

    [RelayCommand]
    public void OpenProfileServerManager(InstanceModel instance)
    {
        var inst = instance ?? SelectedInstance;
        if (inst == null) return;
        SelectInstance(inst);

        var editVm = new EditInstanceViewModel(inst, _getHost(), _instanceService);
        var path = Path.Combine(inst.Path, "servers.dat");
        var vm = new ServerManagerViewModel(path);
        _getNavigation().NavigateToServerManager(vm, inst, editVm);
    }

    [RelayCommand]
    public void OpenProfileSectionMods(InstanceModel instance) => OpenProfileWithSection(instance, "Mods");

    [RelayCommand]
    public void OpenProfileSectionResourcePacks(InstanceModel instance) => OpenProfileWithSection(instance, "Resource Packs");

    [RelayCommand]
    public void OpenProfileSectionShaderPacks(InstanceModel instance) => OpenProfileWithSection(instance, "Shader Packs");

    [RelayCommand]
    public void OpenProfileSectionWorlds(InstanceModel instance) => OpenProfileWithSection(instance, "Worlds");

    [RelayCommand]
    public void OpenProfileSectionScreenshots(InstanceModel instance) => OpenProfileWithSection(instance, "Screenshots");

    [RelayCommand]
    public void OpenProfileSectionLogs(InstanceModel instance) => OpenProfileWithSection(instance, "Logs");

    public void OpenProfileWithSection(InstanceModel? instance, string tab)
    {
        var inst = instance ?? SelectedInstance;
        if (inst == null) return;
        SelectInstance(inst);
        _getNavigation().NavigateToEditInstance(inst, tab);
    }

    [RelayCommand]
    public void OpenProfileModsFolder(InstanceModel instance) => OpenInstanceSubfolder(instance, "mods");

    [RelayCommand]
    public void OpenProfileResourcePacksFolder(InstanceModel instance) => OpenInstanceSubfolder(instance, "resourcepacks");

    [RelayCommand]
    public void OpenProfileShaderPacksFolder(InstanceModel instance) => OpenInstanceSubfolder(instance, "shaderpacks");

    [RelayCommand]
    public void OpenProfileWorldsFolder(InstanceModel instance) => OpenInstanceSubfolder(instance, "saves");

    [RelayCommand]
    public void OpenProfileScreenshotsFolder(InstanceModel instance) => OpenInstanceSubfolder(instance, "screenshots");

    [RelayCommand]
    public void OpenProfileLogsFolder(InstanceModel instance) => OpenInstanceSubfolder(instance, "logs");

    public void OpenInstanceSubfolder(InstanceModel? instance, string subfolder)
    {
        if (!WindowsPathSafety.IsSinglePathSegment(subfolder)) return;
        var inst = instance ?? SelectedInstance;
        var baseDir = FolderOpener.ResolveInstanceFolderPath(inst);
        if (string.IsNullOrWhiteSpace(baseDir)) return;
        try
        {
            var targetDir = Path.Combine(baseDir, subfolder);
            if (!WindowsPathSafety.IsDirectChildOf(targetDir, baseDir)) return;
            FolderOpener.EnsureAndOpen(targetDir, FolderOpenHandler);
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to open subfolder '{subfolder}': {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task ExportCurseForgeAsync(InstanceModel instance)
    {
        var inst = instance ?? SelectedInstance;
        if (inst == null) return;
        await ExportZipArchiveAsync(inst, "CurseForge", $"{inst.Name}-CurseForge.zip");
    }

    [RelayCommand]
    public async Task ExportModrinthAsync(InstanceModel instance)
    {
        var inst = instance ?? SelectedInstance;
        if (inst == null) return;
        await ExportZipArchiveAsync(inst, "Modrinth", $"{inst.Name}.mrpack");
    }

    [RelayCommand]
    public async Task ExportPrismAsync(InstanceModel instance)
    {
        var inst = instance ?? SelectedInstance;
        if (inst == null) return;
        await ExportZipArchiveAsync(inst, "Prism", $"{inst.Name}-Prism.zip");
    }

    public async Task ExportZipArchiveAsync(InstanceModel instance, string format, string defaultFileName)
    {
        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;

        if (topLevel?.StorageProvider != null)
        {
            var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = string.Format(L10n.T("dlg_export_fmt"), format),
                SuggestedFileName = defaultFileName
            });

            if (file != null)
            {
                var targetPath = file.Path.LocalPath;
                try
                {
                    OnStatusChanged?.Invoke(string.Format(L10n.T("inst_exporting"), instance.Name, format));
                    await InstanceExportService.ExportAsync(instance, format, targetPath, GetCurseForgeApiKey?.Invoke());
                    OnStatusChanged?.Invoke(string.Format(L10n.T("inst_exported"), Path.GetFileName(targetPath)));
                }
                catch (Exception ex)
                {
                    LauncherLog.Error($"Export to {format} failed for {instance.Name}", ex);
                    OnStatusChanged?.Invoke(string.Format(L10n.T("inst_export_failed"), format, ex.Message));
                }
            }
        }
    }

    [RelayCommand]
    public async Task ConfirmDeleteProfileAsync()
    {
        var inst = PendingDeleteInstance;
        if (inst == null) return;
        IsDeleteConfirmOpen = false;
        PendingDeleteInstance = null;
        OnStatusChanged?.Invoke(string.Format(L10n.T("inst_deleting"), inst.Name));

        try
        {
            await _instanceService.DeleteInstanceAsync(inst.Id);
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to delete profile '{inst.Name}'", ex);
            OnStatusChanged?.Invoke(string.Format(L10n.T("cs_delete_error"), ex.Message));
            return;
        }
        _getNavigation().ReleaseInstancePages(inst.Id, inst.Path);
        OnStatusChanged?.Invoke(string.Format(L10n.T("cb_deleted"), inst.Name));
        RefreshStateRequested?.Invoke();
        _getHost().ModpacksBrowser?.UpdateInstalledFlags();
    }

    [RelayCommand]
    public void CancelDeleteProfile()
    {
        IsDeleteConfirmOpen = false;
        PendingDeleteInstance = null;
    }

    [RelayCommand]
    public void RequestDeleteProfile(InstanceModel instance)
    {
        var inst = instance ?? SelectedInstance;
        if (inst == null) return;
        PendingDeleteInstance = inst;
        IsDeleteConfirmOpen = true;
    }

    [RelayCommand]
    public void OpenRootDirectory()
    {
        try
        {
            FolderOpener.EnsureAndOpen(ZenithPaths.AppDataDir, FolderOpenHandler);
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to open root directory: {ex.Message}");
        }
    }
}
