using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Instances;

namespace ZenithLauncher.ViewModels.Dialogs;

public sealed partial class OptionalPackFileRow : ObservableObject
{
    public ModrinthOptionalFile Source { get; }
    public string RelativePath => Source.RelativePath;
    public string FileName => Source.FileName;
    public string FolderLabel => Source.FolderLabel;
    public string SizeText { get; }

    [ObservableProperty] private bool _isSelected;

    public OptionalPackFileRow(ModrinthOptionalFile source)
    {
        Source = source;
        SizeText = source.FileSize is > 0 ? FormatBytes(source.FileSize.Value) : string.Empty;
    }

    internal static string FormatBytes(long bytes)
    {
        if (bytes >= 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):0.0} MB";
        if (bytes >= 1024) return $"{bytes / 1024.0:0} KB";
        return $"{bytes} B";
    }
}

public sealed partial class ManualDownloadFileRow : ObservableObject
{
    public CurseForgeManualFile Source { get; }
    public long FileId => Source.FileId;
    public string FileName => Source.FileName;
    public string DisplayName => Source.DisplayName;
    public string TargetFolder => Source.TargetFolder;
    public string BrowserUrl => Source.BrowserUrl;
    public string SizeText { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private string? _matchedPath;

    public bool IsMatched => !string.IsNullOrWhiteSpace(MatchedPath);
    public string StatusText => IsMatched ? L10n.T("pack_manual_ready") : L10n.T("pack_manual_missing");

    public ManualDownloadFileRow(CurseForgeManualFile source)
    {
        Source = source;
        SizeText = source.FileLength > 0 ? OptionalPackFileRow.FormatBytes(source.FileLength) : string.Empty;
    }

    partial void OnMatchedPathChanged(string? value) => OnPropertyChanged(nameof(IsMatched));

    [RelayCommand]
    private void OpenInBrowser()
    {
        if (string.IsNullOrWhiteSpace(BrowserUrl) ||
            !Uri.TryCreate(BrowserUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = uri.AbsoluteUri, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[PackInstall] Cannot open browser URL '{BrowserUrl}': {ex.Message}");
        }
    }
}

public sealed partial class PackInstallPromptCoordinator : ObservableObject
{
    private TaskCompletionSource<IReadOnlySet<string>?>? _optionalTcs;
    private TaskCompletionSource<ManualDownloadResolution>? _manualTcs;

    public ObservableCollection<OptionalPackFileRow> OptionalFiles { get; } = new();
    public ObservableCollection<ManualDownloadFileRow> ManualFiles { get; } = new();

    [ObservableProperty] private bool _isOptionalModalOpen;
    [ObservableProperty] private string _optionalPackName = string.Empty;
    [ObservableProperty] private bool _isManualModalOpen;
    [ObservableProperty] private string _manualPackName = string.Empty;
    [ObservableProperty] private string _manualStatusText = string.Empty;
    [ObservableProperty] private bool _isManualDragOver;

    public int MatchedManualCount => ManualFiles.Count(f => f.IsMatched);
    public bool CanContinueManual => MatchedManualCount > 0;
    public string ManualProgressSummary => string.Format(L10n.T("pack_manual_progress"), MatchedManualCount, ManualFiles.Count);

    public Task<IReadOnlySet<string>?> PromptOptionalFilesAsync(
        string packName,
        IReadOnlyList<ModrinthOptionalFile> files,
        CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<IReadOnlySet<string>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenRegistration reg = default;
        if (ct.CanBeCanceled)
        {
            reg = ct.Register(() =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(_optionalTcs, tcs))
                    {
                        _optionalTcs = null;
                        IsOptionalModalOpen = false;
                    }
                    tcs.TrySetResult(null);
                });
            });
            _ = tcs.Task.ContinueWith(_ => reg.Dispose(), TaskScheduler.Default);
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (ct.IsCancellationRequested || tcs.Task.IsCompleted)
                return;
            _optionalTcs?.TrySetResult(null);
            _optionalTcs = tcs;
            OptionalPackName = packName;
            OptionalFiles.Clear();
            foreach (var f in files)
                OptionalFiles.Add(new OptionalPackFileRow(f));
            IsOptionalModalOpen = true;
        });

        return tcs.Task;
    }

    public Task<ManualDownloadResolution> PromptManualDownloadsAsync(
        string packName,
        IReadOnlyList<CurseForgeManualFile> files,
        CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<ManualDownloadResolution>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenRegistration reg = default;
        if (ct.CanBeCanceled)
        {
            reg = ct.Register(() =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(_manualTcs, tcs))
                    {
                        _manualTcs = null;
                        IsManualModalOpen = false;
                    }
                    tcs.TrySetResult(new ManualDownloadResolution(ManualDownloadAction.Cancel, new Dictionary<long, string>()));
                });
            });
            _ = tcs.Task.ContinueWith(_ => reg.Dispose(), TaskScheduler.Default);
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (ct.IsCancellationRequested || tcs.Task.IsCompleted)
                return;
            _manualTcs?.TrySetResult(new ManualDownloadResolution(ManualDownloadAction.Cancel, new Dictionary<long, string>()));
            _manualTcs = tcs;
            ManualPackName = packName;
            ManualStatusText = string.Empty;
            ManualFiles.Clear();
            foreach (var f in files)
                ManualFiles.Add(new ManualDownloadFileRow(f));
            NotifyManualSummary();
            IsManualModalOpen = true;
            _ = ScanDownloadsCoreAsync(silentIfNone: true, expectedTcs: tcs);
        });

        return tcs.Task;
    }

    private void NotifyManualSummary()
    {
        OnPropertyChanged(nameof(MatchedManualCount));
        OnPropertyChanged(nameof(CanContinueManual));
        OnPropertyChanged(nameof(ManualProgressSummary));
    }

    [RelayCommand]
    private void SelectAllOptional()
    {
        foreach (var row in OptionalFiles) row.IsSelected = true;
    }

    [RelayCommand]
    private void ClearAllOptional()
    {
        foreach (var row in OptionalFiles) row.IsSelected = false;
    }

    [RelayCommand]
    private void ConfirmOptionalSelection()
    {
        var selected = OptionalFiles
            .Where(r => r.IsSelected)
            .Select(r => r.RelativePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tcs = _optionalTcs;
        _optionalTcs = null;
        IsOptionalModalOpen = false;
        tcs?.TrySetResult(selected);
    }

    [RelayCommand]
    private void CancelOptionalSelection()
    {
        var tcs = _optionalTcs;
        _optionalTcs = null;
        IsOptionalModalOpen = false;
        tcs?.TrySetResult(null);
    }

    [RelayCommand]
    public Task ScanDownloadsAsync() => ScanDownloadsCoreAsync(silentIfNone: false, expectedTcs: _manualTcs);

    private async Task ScanDownloadsCoreAsync(bool silentIfNone, TaskCompletionSource<ManualDownloadResolution>? expectedTcs)
    {
        var unmatched = ManualFiles.Where(f => !f.IsMatched).Select(f => f.Source).ToList();
        if (unmatched.Count == 0) return;

        var matched = await Task.Run(() => PackInstallPrompts.TryMatchFilesInDirectory(unmatched)).ConfigureAwait(false);
        Dispatcher.UIThread.Post(() =>
        {
            if (expectedTcs != null && !ReferenceEquals(_manualTcs, expectedTcs))
                return;
            foreach (var row in ManualFiles)
            {
                if (!row.IsMatched && matched.TryGetValue(row.FileId, out var path))
                    row.MatchedPath = path;
            }
            NotifyManualSummary();

            if (!silentIfNone)
            {
                ManualStatusText = matched.Count > 0
                    ? string.Format(L10n.T("pack_manual_matched_toast"), matched.Count)
                    : L10n.T("pack_manual_none_found");
            }
        });
    }

    public void ApplyDroppedFiles(IEnumerable<string> paths) => _ = ApplyDroppedFilesAsync(paths);

    private async Task ApplyDroppedFilesAsync(IEnumerable<string> paths)
    {
        var fileList = paths.Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p)).ToList();
        if (fileList.Count == 0) return;

        var expectedTcs = _manualTcs;
        var unmatched = ManualFiles.Where(f => !f.IsMatched).Select(f => f.Source).ToList();
        var matched = await Task.Run(() => PackInstallPrompts.TryMatchLocalFiles(unmatched, fileList)).ConfigureAwait(false);
        Dispatcher.UIThread.Post(() =>
        {
            if (expectedTcs != null && !ReferenceEquals(_manualTcs, expectedTcs))
                return;
            foreach (var row in ManualFiles)
            {
                if (!row.IsMatched && matched.TryGetValue(row.FileId, out var path))
                    row.MatchedPath = path;
            }
            NotifyManualSummary();
            ManualStatusText = matched.Count > 0
                ? string.Format(L10n.T("pack_manual_matched_toast"), matched.Count)
                : L10n.T("pack_manual_none_found");
        });
    }

    [RelayCommand]
    private async Task PickLocalFilesAsync()
    {
        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
        if (topLevel?.StorageProvider == null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L10n.T("pack_manual_pick_files"),
            AllowMultiple = true,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Minecraft Pack Files") { Patterns = new[] { "*.jar", "*.zip" } },
                FilePickerFileTypes.All
            }
        });
        if (files.Count > 0)
            ApplyDroppedFiles(files.Select(f => f.TryGetLocalPath() ?? string.Empty));
    }

    [RelayCommand]
    private void ContinueManualDownloads()
    {
        var matched = ManualFiles
            .Where(f => f.IsMatched && !string.IsNullOrWhiteSpace(f.MatchedPath))
            .ToDictionary(f => f.FileId, f => f.MatchedPath!);
        var tcs = _manualTcs;
        _manualTcs = null;
        IsManualModalOpen = false;
        tcs?.TrySetResult(new ManualDownloadResolution(ManualDownloadAction.RetryMatched, matched));
    }

    [RelayCommand]
    private void SkipManualDownloads()
    {
        var tcs = _manualTcs;
        _manualTcs = null;
        IsManualModalOpen = false;
        tcs?.TrySetResult(new ManualDownloadResolution(ManualDownloadAction.SkipRemaining, new Dictionary<long, string>()));
    }

    [RelayCommand]
    private void CancelManualDownloads()
    {
        var tcs = _manualTcs;
        _manualTcs = null;
        IsManualModalOpen = false;
        tcs?.TrySetResult(new ManualDownloadResolution(ManualDownloadAction.Cancel, new Dictionary<long, string>()));
    }

    public bool TryCloseOnEscape()
    {
        if (IsOptionalModalOpen)
        {
            CancelOptionalSelection();
            return true;
        }
        if (IsManualModalOpen)
        {
            CancelManualDownloads();
            return true;
        }
        return false;
    }
}
