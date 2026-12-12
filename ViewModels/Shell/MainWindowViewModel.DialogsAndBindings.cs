using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.UI.Theming;
using ZenithLauncher.ViewModels.Components;
using ZenithLauncher.ViewModels.Pages;

namespace ZenithLauncher.ViewModels;

public partial class MainWindowViewModel
{
    #region Console Proxies
    public string ConsoleLogs { get => Console.ConsoleLogs; set => Console.ConsoleLogs = value; }
    public bool IsConsoleDialogOpen { get => Console.IsConsoleDialogOpen; set => Console.IsConsoleDialogOpen = value; }
    public IRelayCommand OpenConsoleDialogCommand => Console.OpenConsoleDialogCommand;
    public IRelayCommand CloseConsoleDialogCommand => Console.CloseConsoleDialogCommand;
    public IAsyncRelayCommand CopyConsoleLogsCommand => Console.CopyConsoleLogsCommand;
    #endregion

    #region Launch Proxies
    public bool IsLaunching { get => Launch.IsLaunching; set => Launch.IsLaunching = value; }
    public double LaunchProgress { get => Launch.LaunchProgress; set => Launch.LaunchProgress = value; }
    public string CurrentDownloadFile { get => Launch.CurrentDownloadFile; set => Launch.CurrentDownloadFile = value; }
    public bool CanLaunch => Launch.CanLaunch;
    public bool CanLaunchOrCancel => Launch.CanLaunchOrCancel;
    public string LaunchButtonText => Launch.LaunchButtonText;
    public IAsyncRelayCommand LaunchOrCancelCommand => Launch.LaunchOrCancelCommand;
    public IAsyncRelayCommand LaunchGameCommand => Launch.LaunchGameCommand;
    public Task LaunchGameAsync() => Launch.LaunchGameAsync();
    public Task LaunchGameWithArgsAsync(string? extraArgs) => Launch.LaunchGameWithArgsAsync(extraArgs);
    public string CustomJavaPath { get => Launch.CustomJavaPath; set => Launch.CustomJavaPath = value; }
    public string CurrentJavaDisplay => Launch.CurrentJavaDisplay;
    public string ResolvedJavaPath => Launch.ResolvedJavaPath;
    public bool IsCustomJavaMode => Launch.IsCustomJavaMode;
    public string JvmArgs { get => Launch.JvmArgs; set => Launch.JvmArgs = value; }
    public int MinRamMb { get => Launch.MinRamMb; set => Launch.MinRamMb = value; }
    public int RamMb { get => Launch.RamMb; set => Launch.RamMb = value; }
    public int MaxRamMb { get => Launch.MaxRamMb; set => Launch.MaxRamMb = value; }
    public string SelectedLaunchBehavior { get => Launch.SelectedLaunchBehavior; set => Launch.SelectedLaunchBehavior = value; }
    public ObservableCollection<string> LaunchBehaviors => Launch.LaunchBehaviors;
    public int GameWidth { get => Launch.GameWidth; set => Launch.GameWidth = value; }
    public int GameHeight { get => Launch.GameHeight; set => Launch.GameHeight = value; }
    public bool IsFullscreen { get => Launch.IsFullscreen; set => Launch.IsFullscreen = value; }
    public bool IsLockAspectRatio { get => Launch.IsLockAspectRatio; set => Launch.IsLockAspectRatio = value; }
    public bool IsElyByErrorOpen { get => Launch.IsElyByErrorOpen; set => Launch.IsElyByErrorOpen = value; }
    public string ElyByErrorMessage { get => Launch.ElyByErrorMessage; set => Launch.ElyByErrorMessage = value; }
    public string JavaDownloadStatus => Launch.JavaDownloadStatus;
    public int IsJavaDownloading { get => Launch.IsJavaDownloading; set => Launch.IsJavaDownloading = value; }
    public bool CanDownloadJava => Launch.CanDownloadJava;
    public bool IsJavaInstallerOpen { get => Launch.IsJavaInstallerOpen; set => Launch.IsJavaInstallerOpen = value; }
    public bool IsEffectiveJavaPathInvalid { get => Launch.IsEffectiveJavaPathInvalid; set => Launch.IsEffectiveJavaPathInvalid = value; }
    public string EffectiveJavaPath { get => Launch.EffectiveJavaPath; set => Launch.EffectiveJavaPath = value; }
    public bool IsDownloading => Launch.IsDownloading;
    public bool IsLaunchProgressIndeterminate => Launch.IsLaunchProgressIndeterminate;
    public IRelayCommand StepMinRamDownCommand => Launch.StepMinRamDownCommand;
    public IRelayCommand StepMinRamUpCommand => Launch.StepMinRamUpCommand;
    public IRelayCommand StepRamDownCommand => Launch.StepRamDownCommand;
    public IRelayCommand StepRamUpCommand => Launch.StepRamUpCommand;
    public IAsyncRelayCommand<object?> DownloadJavaCommand => Launch.DownloadJavaCommand;
    public IRelayCommand OpenJavaInstallerCommand => Launch.OpenJavaInstallerCommand;
    public IRelayCommand CloseJavaInstallerCommand => Launch.CloseJavaInstallerCommand;
    public IAsyncRelayCommand PickCustomJavaCommand => Launch.PickCustomJavaCommand;
    public IAsyncRelayCommand BrowseJavaPathCommand => Launch.BrowseJavaPathCommand;
    public IAsyncRelayCommand SwitchToOfflineAccountCommand => Launch.SwitchToOfflineAccountCommand;
    public IAsyncRelayCommand<InstanceModel> LaunchSpecificInstanceCommand => Launch.LaunchSpecificInstanceCommand;
    public IRelayCommand<InstanceModel> KillInstanceCommand => Launch.KillInstanceCommand;
    public void UpdateJavaDisplay() => Launch.UpdateJavaDisplay();
    public Task<bool> DownloadJavaCoreAsync(object? parameter, bool force = false, IProgress<double>? progress = null) => Launch.DownloadJavaCoreAsync(parameter, force, progress);
    public Task<string?> ResolveJavaForEditorAsync(string? instanceVersion) => Launch.ResolveJavaForEditorAsync(instanceVersion);
    public Task<bool> CheckCommandLineLaunchAsync(string[]? args) => Launch.CheckCommandLineLaunchAsync(args);
    public bool HasProfile(string idOrName) => Launch.HasProfile(idOrName);
    public Task LaunchSpecificInstanceWithArgsAsync(InstanceModel? instance, string? extraArgs) => Launch.LaunchSpecificInstanceWithArgsAsync(instance, extraArgs);
    public void OpenJavaInstaller() => Launch.OpenJavaInstaller();
    public void CloseJavaInstaller() => Launch.CloseJavaInstaller();
    #endregion

    #region Theming Proxies
    public ObservableCollection<ThemePreset> AvailableThemes => ThemeSettingsVm.AvailableThemes;
    public string CurrentAccentHex { get => ThemeSettingsVm.CurrentAccentHex; set => ThemeSettingsVm.CurrentAccentHex = value; }
    public string CustomThemeHex { get => ThemeSettingsVm.CustomThemeHex; set => ThemeSettingsVm.CustomThemeHex = value; }
    public string SimpleAccentHex { get => ThemeSettingsVm.SimpleAccentHex; set => ThemeSettingsVm.SimpleAccentHex = value; }
    public string BgHex { get => ThemeSettingsVm.BgHex; set => ThemeSettingsVm.BgHex = value; }
    public string SurfaceHex { get => ThemeSettingsVm.SurfaceHex; set => ThemeSettingsVm.SurfaceHex = value; }
    public string PanelHex { get => ThemeSettingsVm.PanelHex; set => ThemeSettingsVm.PanelHex = value; }
    public string FieldHex { get => ThemeSettingsVm.FieldHex; set => ThemeSettingsVm.FieldHex = value; }
    public string HoverHex { get => ThemeSettingsVm.HoverHex; set => ThemeSettingsVm.HoverHex = value; }
    public string SidebarBgHex { get => ThemeSettingsVm.SidebarBgHex; set => ThemeSettingsVm.SidebarBgHex = value; }
    public string CardHex { get => ThemeSettingsVm.CardHex; set => ThemeSettingsVm.CardHex = value; }
    public string TextPrimaryHex { get => ThemeSettingsVm.TextPrimaryHex; set => ThemeSettingsVm.TextPrimaryHex = value; }
    public string TextSecondaryHex { get => ThemeSettingsVm.TextSecondaryHex; set => ThemeSettingsVm.TextSecondaryHex = value; }
    public string BorderDarkHex { get => ThemeSettingsVm.BorderDarkHex; set => ThemeSettingsVm.BorderDarkHex = value; }
    public IBrush PreviewAccentBrush => ThemeSettingsVm.PreviewAccentBrush;
    public IBrush PreviewAccentHoverBrush => ThemeSettingsVm.PreviewAccentHoverBrush;
    public IBrush PreviewAccentDimBrush => ThemeSettingsVm.PreviewAccentDimBrush;
    public IBrush PreviewAccentBorderBrush => ThemeSettingsVm.PreviewAccentBorderBrush;
    public bool IsThemeDiscardConfirmOpen { get => ThemeSettingsVm.IsThemeDiscardConfirmOpen; set => ThemeSettingsVm.IsThemeDiscardConfirmOpen = value; }
    public bool IsApplyButtonHighlighted { get => ThemeSettingsVm.IsApplyButtonHighlighted; set => ThemeSettingsVm.IsApplyButtonHighlighted = value; }
    public string ThemeSubTab { get => ThemeSettingsVm.ThemeSubTab; set => ThemeSettingsVm.ThemeSubTab = value; }
    public bool IsThemeSubTabSimple => ThemeSettingsVm.IsThemeSubTabSimple;
    public bool IsThemeSubTabAdvanced => ThemeSettingsVm.IsThemeSubTabAdvanced;
    public IRelayCommand ChooseThemeCommand => ThemeSettingsVm.ChooseThemeCommand;
    public IRelayCommand SelectThemeCommand => ThemeSettingsVm.SelectThemeCommand;
    public IRelayCommand RequestApplyThemeCommand => ThemeSettingsVm.RequestApplyThemeCommand;
    public IRelayCommand ConfirmDiscardThemeChangesCommand => ThemeSettingsVm.ConfirmDiscardThemeChangesCommand;
    public IRelayCommand CancelDiscardThemeChangesCommand => ThemeSettingsVm.CancelDiscardThemeChangesCommand;
    public IRelayCommand ApplyCustomThemeCommand => ThemeSettingsVm.ApplyCustomThemeCommand;
    public IRelayCommand SwitchThemeSubTabCommand => ThemeSettingsVm.SwitchThemeSubTabCommand;
    public IRelayCommand CloseThemeEditorCommand => ThemeSettingsVm.CloseThemeEditorCommand;
    public void SnapshotCurrentSavedTheme() => ThemeSettingsVm.SnapshotCurrentSavedTheme();
    public bool HasUnsavedThemeChanges() => ThemeSettingsVm.HasUnsavedThemeChanges();
    public void ApplySimpleTheme(string hex) => ThemeSettingsVm.ApplySimpleTheme(hex);
    public void ApplyAdvancedSavedTheme() => ThemeSettingsVm.ApplyAdvancedSavedTheme();
    public void ApplySimpleSavedTheme() => ThemeSettingsVm.ApplySimpleSavedTheme();
    public void RevertThemeToSaved() => ThemeSettingsVm.RevertThemeToSaved();
    public void ChooseTheme(string hex) => ThemeSettingsVm.ChooseTheme(hex);
    public void SelectTheme(string hex) => ThemeSettingsVm.SelectTheme(hex);
    public void RequestApplyTheme(string? hex = null) => ThemeSettingsVm.RequestApplyTheme(hex);
    public void SwitchThemeSubTab(string tab) => ThemeSettingsVm.SwitchThemeSubTab(tab);
    #endregion

    #region Navigation Proxies
    public LauncherNavPage CurrentPage => Navigation.CurrentPage;
    public string CurrentPageKey => Navigation.CurrentPage.ToString();
    public bool IsProfilesView => Navigation.IsProfilesView;
    public bool IsModpacksView => Navigation.IsModpacksView;
    public bool IsEditInstanceView => Navigation.IsEditInstanceView;
    public bool IsContentBrowserView => Navigation.IsContentBrowserView;
    public bool IsSettingsView => Navigation.IsSettingsView;
    public bool IsServerManagerView => Navigation.IsServerManagerView;
    public bool IsAccountsView => Navigation.IsAccountsView;
    public bool IsCreateProfileView => Navigation.IsCreateProfileView;
    public bool IsCreateServerView => Navigation.IsCreateServerView;
    public bool IsPluginPageView => Navigation.IsPluginPageView;
    public bool IsLaunchBarVisible => Navigation.IsLaunchBarVisible;
    public bool IsSidebarExpanded
    {
        get => Navigation?.IsSidebarExpanded ?? false;
        set { if (Navigation != null) Navigation.IsSidebarExpanded = value; }
    }
    public double SidebarWidth => Navigation?.SidebarWidth ?? 220;
    public bool CanGoBack => Navigation.CanGoBack;
    public bool CanGoForward => Navigation.CanGoForward;
    public ObservableCollection<BreadcrumbItem> Breadcrumbs => Navigation.Breadcrumbs;
    public EditInstanceViewModel? CurrentEditInstanceVm { get => Navigation.CurrentEditInstanceVm; set => Navigation.CurrentEditInstanceVm = value; }
    public ContentBrowserViewModel? CurrentContentBrowserVm { get => Navigation.CurrentContentBrowserVm; set => Navigation.CurrentContentBrowserVm = value; }
    public ServerManagerViewModel? CurrentServerManagerVm { get => Navigation.CurrentServerManagerVm; set => Navigation.CurrentServerManagerVm = value; }
    public CreateProfileViewModel? CreateProfileVm { get => Navigation.CreateProfileVm; set => Navigation.CreateProfileVm = value; }
    public CreateServerViewModel? CreateServerVm { get => Navigation.CreateServerVm; set => Navigation.CreateServerVm = value; }
    public string CurrentSettingsTab { get => Navigation.CurrentSettingsTab; set => Navigation.CurrentSettingsTab = value; }
    public bool IsSettingsTabGame => Navigation.IsSettingsTabGame;
    public bool IsSettingsTabGeneral => Navigation.IsSettingsTabGeneral;
    public bool IsSettingsTabAppearance => Navigation.IsSettingsTabAppearance;
    public bool IsSettingsTabTheme => Navigation.IsSettingsTabTheme;
    public bool IsSettingsTabLauncher => Navigation.IsSettingsTabLauncher;
    public bool IsServerUnderDevDialogOpen { get => Navigation.IsServerUnderDevDialogOpen; set => Navigation.IsServerUnderDevDialogOpen = value; }
    public bool HasExistingServers => Navigation.HasExistingServers;
    public IRelayCommand GoBackCommand => Navigation.GoBackCommand;
    public IRelayCommand GoForwardCommand => Navigation.GoForwardCommand;
    public IRelayCommand ToggleSidebarCommand => Navigation.ToggleSidebarCommand;
    public IRelayCommand ShowProfilesCommand => Navigation.ShowProfilesCommand;
    public IRelayCommand ShowModpacksCommand => Navigation.ShowModpacksCommand;
    public IRelayCommand SwitchSettingsTabCommand => Navigation.SwitchSettingsTabCommand;
    public void SwitchSettingsTab(string tab) => Navigation.SwitchSettingsTab(tab);
    public IRelayCommand NavigateToCreateServerCommand => Navigation.NavigateToCreateServerCommand;
    public IRelayCommand OpenServersDirectoryCommand => Navigation.OpenServersDirectoryCommand;
    public IRelayCommand NavigateToBreadcrumbCommand => Navigation.NavigateToBreadcrumbCommand;
    public void NavigateToProfiles() => Navigation.NavigateToProfiles();
    public void NavigateToModpacks() => Navigation.NavigateToModpacks();
    public void NavigateToInstanceCatalog(InstanceModel instance, string contentType = "mod", string? selectedWorld = null, string? sourceInstanceTab = null, Action? onInstanceContentChanged = null)
        => Navigation.NavigateToInstanceCatalog(instance, contentType, selectedWorld, sourceInstanceTab, onInstanceContentChanged);
    public void NavigateToSettings() => Navigation.NavigateToSettings();
    public void NavigateToAccounts() => Navigation.NavigateToAccounts();
    public void NavigateToCreateProfile() => Navigation.NavigateToCreateProfile();
    public void NavigateToCreateServer() => Navigation.NavigateToCreateServer();
    public void NavigateToEditInstance(InstanceModel i, string? tab = "Overview") => Navigation.NavigateToEditInstance(i, tab);
    public void NavigateToContentBrowser(ContentBrowserViewModel vm, InstanceModel? instance, string parentTitle, string sectionTitle, EditInstanceViewModel? editVm) => Navigation.NavigateToContentBrowser(vm, instance, parentTitle, sectionTitle, editVm);
    public void NavigateToServerManager(ServerManagerViewModel vm, InstanceModel? instance, EditInstanceViewModel? editVm) => Navigation.NavigateToServerManager(vm, instance, editVm);
    public void UpdateActiveInstanceTab(string n, string t) => Navigation.UpdateActiveInstanceTab(n, t);
    public void GoBack() => Navigation.GoBack();
    public void GoForward() => Navigation.GoForward();
    public void ToggleSidebar() => Navigation.ToggleSidebar();

    private void WireNavigationEvents()
    {
        Navigation.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Navigation.CurrentPage))
            {
                OnPropertyChanged(nameof(CurrentPage));
                OnPropertyChanged(nameof(CurrentPageKey));
                OnPropertyChanged(nameof(CurrentWeatherContextKey));
                OnPropertyChanged(nameof(IsProfilesView));
                OnPropertyChanged(nameof(IsModpacksView));
                OnPropertyChanged(nameof(IsEditInstanceView));
                OnPropertyChanged(nameof(IsContentBrowserView));
                OnPropertyChanged(nameof(IsSettingsView));
                OnPropertyChanged(nameof(IsServerManagerView));
                OnPropertyChanged(nameof(IsAccountsView));
                OnPropertyChanged(nameof(IsCreateProfileView));
                OnPropertyChanged(nameof(IsCreateServerView));
                OnPropertyChanged(nameof(IsPluginPageView));
                OnPropertyChanged(nameof(IsLaunchBarVisible));
                SyncActivePluginSidebarPage();
            }
            else if (e.PropertyName == nameof(Navigation.IsLaunchBarVisible))
                OnPropertyChanged(nameof(IsLaunchBarVisible));
            else if (e.PropertyName == nameof(Navigation.ActivePluginPageId))
                SyncActivePluginSidebarPage();
            else if (e.PropertyName == nameof(Navigation.SidebarWidth))
                OnPropertyChanged(nameof(SidebarWidth));
            else if (e.PropertyName == nameof(Navigation.IsSidebarExpanded))
                OnPropertyChanged(nameof(IsSidebarExpanded));
            else if (e.PropertyName == nameof(Navigation.CanGoBack))
                OnPropertyChanged(nameof(CanGoBack));
            else if (e.PropertyName == nameof(Navigation.CanGoForward))
                OnPropertyChanged(nameof(CanGoForward));
            else if (e.PropertyName == nameof(Navigation.CurrentEditInstanceVm))
            {
                OnPropertyChanged(nameof(CurrentEditInstanceVm));
                HookActiveEditInstanceContext();
                OnPropertyChanged(nameof(CurrentWeatherContextKey));
            }
            else if (e.PropertyName == nameof(Navigation.CurrentContentBrowserVm))
            {
                OnPropertyChanged(nameof(CurrentContentBrowserVm));
                OnPropertyChanged(nameof(CurrentWeatherContextKey));
            }
            else if (e.PropertyName == nameof(Navigation.CurrentServerManagerVm))
                OnPropertyChanged(nameof(CurrentServerManagerVm));
            else if (e.PropertyName == nameof(Navigation.CreateProfileVm))
                OnPropertyChanged(nameof(CreateProfileVm));
            else if (e.PropertyName == nameof(Navigation.CreateServerVm))
                OnPropertyChanged(nameof(CreateServerVm));
            else if (e.PropertyName == nameof(Navigation.CurrentSettingsTab))
            {
                OnPropertyChanged(nameof(CurrentSettingsTab));
                OnPropertyChanged(nameof(IsSettingsTabGame));
                OnPropertyChanged(nameof(IsSettingsTabGeneral));
                OnPropertyChanged(nameof(IsSettingsTabAppearance));
                OnPropertyChanged(nameof(IsSettingsTabTheme));
                OnPropertyChanged(nameof(IsSettingsTabLauncher));
                OnPropertyChanged(nameof(CurrentWeatherContextKey));
            }
        };
    }
    #endregion

    #region Instances Proxies
    public ObservableCollection<InstanceModel> Instances => InstancesManager.Instances;
    public ObservableCollection<InstanceModel> FilteredInstances => InstancesManager.FilteredInstances;
    public ObservableCollection<InstanceGroupSection> GroupedInstances => InstancesManager.GroupedInstances;
    public ObservableCollection<string> ProfileGroups => InstancesManager.ProfileGroups;
    public bool HasProfileGroups => InstancesManager.HasProfileGroups;
    public string SelectedProfileGroup { get => InstancesManager.SelectedProfileGroup; set => InstancesManager.SelectedProfileGroup = value; }
    public string SelectedProfileGroupDisplay => InstancesManager.SelectedProfileGroupDisplay;
    public bool IsAllGroupsSelected => InstancesManager.IsAllGroupsSelected;
    public InstanceModel? SelectedInstance
    {
        get => InstancesManager?.SelectedInstance;
        set { if (InstancesManager != null) InstancesManager.SelectedInstance = value; }
    }
    public string SelectedInstanceId { get => InstancesManager.SelectedInstanceId; set => InstancesManager.SelectedInstanceId = value; }
    public string SelectedInstanceName { get => InstancesManager.SelectedInstanceName; set => InstancesManager.SelectedInstanceName = value; }
    public string SelectedInstanceDetails { get => InstancesManager.SelectedInstanceDetails; set => InstancesManager.SelectedInstanceDetails = value; }
    public bool HasInstances { get => InstancesManager.HasInstances; set => InstancesManager.HasInstances = value; }
    public bool ShowReleases { get => InstancesManager.ShowReleases; set => InstancesManager.ShowReleases = value; }
    public bool ShowSnapshots { get => InstancesManager.ShowSnapshots; set => InstancesManager.ShowSnapshots = value; }
    public bool ShowBetas { get => InstancesManager.ShowBetas; set => InstancesManager.ShowBetas = value; }
    public bool ShowAlphas { get => InstancesManager.ShowAlphas; set => InstancesManager.ShowAlphas = value; }
    public bool UseFlatVersionList { get => InstancesManager.UseFlatVersionList; set => InstancesManager.UseFlatVersionList = value; }
    public ObservableCollection<string> AvailableVersions => InstancesManager.AvailableVersions;
    public string SelectedVersion { get => InstancesManager.SelectedVersion; set => InstancesManager.SelectedVersion = value; }
    public bool CanCreateInstance => InstancesManager.CanCreateInstance;
    public ObservableCollection<string> AvailableLoaders => InstancesManager.AvailableLoaders;
    public string SelectedLoader { get => InstancesManager.SelectedLoader; set => InstancesManager.SelectedLoader = value; }
    public ObservableCollection<string> AvailableLoaderBuilds => InstancesManager.AvailableLoaderBuilds;
    public string SelectedLoaderBuild { get => InstancesManager.SelectedLoaderBuild; set => InstancesManager.SelectedLoaderBuild = value; }
    public bool ShowLoaderBuilds { get => InstancesManager.ShowLoaderBuilds; set => InstancesManager.ShowLoaderBuilds = value; }
    public string LoaderError => InstancesManager.LoaderError;
    public bool LoaderErrorVisible => InstancesManager.LoaderErrorVisible;
    public bool IsLoaderTypesVisible => InstancesManager.IsLoaderTypesVisible;
    public bool IsLoaderBuildsVisible => InstancesManager.IsLoaderBuildsVisible;
    public bool CanSwapLoader => InstancesManager.CanSwapLoader;
    public ObservableCollection<string> DirectoryModes { get => InstancesManager.DirectoryModes; set => InstancesManager.DirectoryModes = value; }
    public string SelectedDirectoryMode { get => InstancesManager.SelectedDirectoryMode; set => InstancesManager.SelectedDirectoryMode = value; }
    public ObservableCollection<string> JavaModes { get => InstancesManager.JavaModes; set => InstancesManager.JavaModes = value; }
    [ObservableProperty] private string _selectedJavaMode = "Recommended";
    public bool IsRightSidebarOpen { get => InstancesManager.IsRightSidebarOpen; set => InstancesManager.IsRightSidebarOpen = value; }
    public bool IsVersionPickerOpen { get => InstancesManager.IsVersionPickerOpen; set => InstancesManager.IsVersionPickerOpen = value; }
    public bool IsCreateDialogOpen { get => InstancesManager.IsCreateDialogOpen; set => InstancesManager.IsCreateDialogOpen = value; }
    public bool IsImportPickerOpen { get => InstancesManager.IsImportPickerOpen; set => InstancesManager.IsImportPickerOpen = value; }
    public string NewInstanceName { get => InstancesManager.NewInstanceName; set => InstancesManager.NewInstanceName = value; }
    public bool IsNewInstanceNameDuplicate => InstancesManager.IsNewInstanceNameDuplicate;
    public IRelayCommand<InstanceModel> SelectInstanceCommand => InstancesManager.SelectInstanceCommand;
    public IRelayCommand CloseRightSidebarCommand => InstancesManager.CloseRightSidebarCommand;
    public IAsyncRelayCommand<InstanceModel> CreateDesktopShortcutCommand => InstancesManager.CreateDesktopShortcutCommand;
    public IRelayCommand<InstanceModel> EditInstanceCommand => InstancesManager.EditInstanceCommand;
    public IAsyncRelayCommand<InstanceModel> OpenCopyDialogCommand => InstancesManager.OpenCopyDialogCommand;
    public IRelayCommand<InstanceModel> StartRenameInstanceCommand => InstancesManager.StartRenameInstanceCommand;
    public IAsyncRelayCommand<InstanceModel> FinishRenameInstanceCommand => InstancesManager.FinishRenameInstanceCommand;
    public IAsyncRelayCommand<InstanceModel> ChangeInstanceIconCommand => InstancesManager.ChangeInstanceIconCommand;
    public IRelayCommand<string?> SelectProfileGroupCommand => InstancesManager.SelectProfileGroupCommand;
    public IRelayCommand<InstanceModel?> OpenGroupDialogCommand => InstancesManager.OpenGroupDialogCommand;
    public IRelayCommand<InstanceModel> OpenProfileFolderCommand => InstancesManager.OpenProfileFolderCommand;
    public IRelayCommand<InstanceModel> OpenProfileBrowseModsCommand => InstancesManager.OpenProfileBrowseModsCommand;
    public IRelayCommand<InstanceModel> OpenProfileServerManagerCommand => InstancesManager.OpenProfileServerManagerCommand;
    public IRelayCommand<InstanceModel> OpenProfileSectionModsCommand => InstancesManager.OpenProfileSectionModsCommand;
    public IRelayCommand<InstanceModel> OpenProfileSectionResourcePacksCommand => InstancesManager.OpenProfileSectionResourcePacksCommand;
    public IRelayCommand<InstanceModel> OpenProfileSectionShaderPacksCommand => InstancesManager.OpenProfileSectionShaderPacksCommand;
    public IRelayCommand<InstanceModel> OpenProfileSectionWorldsCommand => InstancesManager.OpenProfileSectionWorldsCommand;
    public IRelayCommand<InstanceModel> OpenProfileSectionScreenshotsCommand => InstancesManager.OpenProfileSectionScreenshotsCommand;
    public IRelayCommand<InstanceModel> OpenProfileSectionLogsCommand => InstancesManager.OpenProfileSectionLogsCommand;
    public IRelayCommand<InstanceModel> OpenProfileModsFolderCommand => InstancesManager.OpenProfileModsFolderCommand;
    public IRelayCommand<InstanceModel> OpenProfileResourcePacksFolderCommand => InstancesManager.OpenProfileResourcePacksFolderCommand;
    public IRelayCommand<InstanceModel> OpenProfileShaderPacksFolderCommand => InstancesManager.OpenProfileShaderPacksFolderCommand;
    public IRelayCommand<InstanceModel> OpenProfileWorldsFolderCommand => InstancesManager.OpenProfileWorldsFolderCommand;
    public IRelayCommand<InstanceModel> OpenProfileScreenshotsFolderCommand => InstancesManager.OpenProfileScreenshotsFolderCommand;
    public IRelayCommand<InstanceModel> OpenProfileLogsFolderCommand => InstancesManager.OpenProfileLogsFolderCommand;
    public IAsyncRelayCommand<InstanceModel> ExportCurseForgeCommand => InstancesManager.ExportCurseForgeCommand;
    public IAsyncRelayCommand<InstanceModel> ExportModrinthCommand => InstancesManager.ExportModrinthCommand;
    public IAsyncRelayCommand<InstanceModel> ExportPrismCommand => InstancesManager.ExportPrismCommand;
    public IRelayCommand<InstanceModel> RequestDeleteProfileCommand => InstancesManager.RequestDeleteProfileCommand;
    public IAsyncRelayCommand ConfirmDeleteProfileCommand => InstancesManager.ConfirmDeleteProfileCommand;
    public IRelayCommand CancelDeleteProfileCommand => InstancesManager.CancelDeleteProfileCommand;
    public IRelayCommand OpenRootDirectoryCommand => InstancesManager.OpenRootDirectoryCommand;
    public IRelayCommand ToggleVersionPickerCommand => InstancesManager.ToggleVersionPickerCommand;
    public IRelayCommand<string> SelectVersionCommand => InstancesManager.SelectVersionCommand;
    public IRelayCommand ClearVersionCommand => InstancesManager.ClearVersionCommand;
    public IAsyncRelayCommand ImportInstancesCommand => InstancesManager.ImportInstancesCommand;
    public IRelayCommand CloseImportPickerCommand => InstancesManager.CloseImportPickerCommand;
    public IAsyncRelayCommand PickImportSingleCommand => InstancesManager.PickImportSingleCommand;
    public IAsyncRelayCommand PickImportFileCommand => InstancesManager.PickImportFileCommand;
    public IAsyncRelayCommand<string?> PickImportFolderCommand => InstancesManager.PickImportFolderCommand;
    public IRelayCommand OpenNewInstanceDialogCommand => InstancesManager.OpenNewInstanceDialogCommand;
    public IAsyncRelayCommand ConfirmCreateInstanceCommand => InstancesManager.ConfirmCreateInstanceCommand;
    public IRelayCommand ToggleLoaderBuildsCommand => InstancesManager.ToggleLoaderBuildsCommand;
    public void SelectInstance(InstanceModel i) => InstancesManager.SelectInstance(i);
    public void ReorderInstance(string movedId, string targetId, bool dropAfter, bool save = true) => InstancesManager.ReorderInstance(movedId, targetId, dropAfter, save);
    public void PersistInstanceOrder() => InstancesManager.PersistInstanceOrder();
    public void FilterVersions() => InstancesManager.FilterVersions();
    public Task LoadMojangVersionsAsync() => InstancesManager.LoadMojangVersionsAsync();
    public Task UpdateAvailableLoadersAsync(string version) => InstancesManager.UpdateAvailableLoadersAsync(version);
    public void OnInstanceNameLostFocus() => InstancesManager.OnInstanceNameLostFocus();
    public void CloseEditInstanceWindow(EditInstanceViewModel vm) => InstancesManager.CloseEditInstanceWindow(vm);

    private void WireInstancesManagerEvents()
    {
        InstancesManager.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(InstancesManager.SelectedInstance))
            {
                OnPropertyChanged(nameof(SelectedInstance));
                OnPropertyChanged(nameof(SelectedInstanceName));
                OnPropertyChanged(nameof(SelectedInstanceDetails));
                OnPropertyChanged(nameof(SelectedInstanceId));
                OnPropertyChanged(nameof(HasInstances));
                _ = PluginsManager.InvokeInstanceSelectedAsync(SelectedInstance);
            }
            else if (e.PropertyName == nameof(InstancesManager.SelectedInstanceName))
                OnPropertyChanged(nameof(SelectedInstanceName));
            else if (e.PropertyName == nameof(InstancesManager.SelectedInstanceDetails))
                OnPropertyChanged(nameof(SelectedInstanceDetails));
            else if (e.PropertyName == nameof(InstancesManager.HasInstances))
                OnPropertyChanged(nameof(HasInstances));
            else if (e.PropertyName == nameof(InstancesManager.IsRightSidebarOpen))
                OnPropertyChanged(nameof(IsRightSidebarOpen));
            else if (e.PropertyName == nameof(InstancesManager.IsVersionPickerOpen))
                OnPropertyChanged(nameof(IsVersionPickerOpen));
            else if (e.PropertyName == nameof(InstancesManager.IsCreateDialogOpen))
                OnPropertyChanged(nameof(IsCreateDialogOpen));
            else if (e.PropertyName == nameof(InstancesManager.IsImportPickerOpen))
                OnPropertyChanged(nameof(IsImportPickerOpen));
            else if (e.PropertyName == nameof(InstancesManager.EffectiveJavaPath))
                OnPropertyChanged(nameof(EffectiveJavaPath));
            else if (e.PropertyName == nameof(InstancesManager.SelectedVersion))
                OnPropertyChanged(nameof(SelectedVersion));
            else if (e.PropertyName == nameof(InstancesManager.SelectedLoader))
                OnPropertyChanged(nameof(SelectedLoader));
            else if (e.PropertyName == nameof(InstancesManager.SelectedLoaderBuild))
                OnPropertyChanged(nameof(SelectedLoaderBuild));
            else if (e.PropertyName == nameof(InstancesManager.ShowLoaderBuilds))
                OnPropertyChanged(nameof(ShowLoaderBuilds));
            else if (e.PropertyName == nameof(InstancesManager.CanCreateInstance))
                OnPropertyChanged(nameof(CanCreateInstance));
            else if (e.PropertyName == nameof(InstancesManager.CanSwapLoader))
                OnPropertyChanged(nameof(CanSwapLoader));
            else if (e.PropertyName == nameof(InstancesManager.LoaderError))
                OnPropertyChanged(nameof(LoaderError));
            else if (e.PropertyName == nameof(InstancesManager.LoaderErrorVisible))
                OnPropertyChanged(nameof(LoaderErrorVisible));
            else if (e.PropertyName == nameof(InstancesManager.IsLoaderTypesVisible))
                OnPropertyChanged(nameof(IsLoaderTypesVisible));
            else if (e.PropertyName == nameof(InstancesManager.IsLoaderBuildsVisible))
                OnPropertyChanged(nameof(IsLoaderBuildsVisible));
            else if (e.PropertyName == nameof(InstancesManager.ShowReleases))
                OnPropertyChanged(nameof(ShowReleases));
            else if (e.PropertyName == nameof(InstancesManager.ShowSnapshots))
                OnPropertyChanged(nameof(ShowSnapshots));
            else if (e.PropertyName == nameof(InstancesManager.ShowBetas))
                OnPropertyChanged(nameof(ShowBetas));
            else if (e.PropertyName == nameof(InstancesManager.ShowAlphas))
                OnPropertyChanged(nameof(ShowAlphas));
            else if (e.PropertyName == nameof(InstancesManager.UseFlatVersionList))
                OnPropertyChanged(nameof(UseFlatVersionList));
            else if (e.PropertyName == nameof(InstancesManager.SelectedDirectoryMode))
                OnPropertyChanged(nameof(SelectedDirectoryMode));
            else if (e.PropertyName == nameof(InstancesManager.SelectedJavaMode))
                OnPropertyChanged(nameof(SelectedJavaMode));
            else if (e.PropertyName == nameof(InstancesManager.HasProfileGroups))
                OnPropertyChanged(nameof(HasProfileGroups));
            else if (e.PropertyName == nameof(InstancesManager.SelectedProfileGroup))
                OnPropertyChanged(nameof(SelectedProfileGroup));
            else if (e.PropertyName == nameof(InstancesManager.SelectedProfileGroupDisplay))
                OnPropertyChanged(nameof(SelectedProfileGroupDisplay));
            else if (e.PropertyName == nameof(InstancesManager.IsAllGroupsSelected))
                OnPropertyChanged(nameof(IsAllGroupsSelected));
        };
    }
    #endregion

    #region Accounts & Modal Dialogs
    public ObservableCollection<AccountModel> Accounts => AccountsVm.Accounts;
    public AccountModel? SelectedAccount { get => AccountsVm.SelectedAccount; set => AccountsVm.SelectedAccount = value; }
    public string ActiveAccountName => AccountsVm.ActiveAccountName;
    public string ActiveAccountType => AccountsVm.ActiveAccountType;
    public ObservableCollection<AccountRow> AccountRows => AccountsVm.AccountRows;
    public AccountRow? ActiveAccountRow => AccountsVm.ActiveAccountRow;

    [ObservableProperty] private bool _isDeleteConfirmOpen;
    [ObservableProperty] private InstanceModel? _pendingDeleteInstance;
    [ObservableProperty] private bool _isCloneDialogOpen;
    [ObservableProperty] private CloneProfileViewModel? _cloneDialogVm;

    [ObservableProperty] private bool _isInfoDialogOpen;
    [ObservableProperty] private string _infoDialogTitle = "";
    [ObservableProperty] private string _infoDialogMessage = "";

    [RelayCommand]
    private void CloseInfoDialog() => IsInfoDialogOpen = false;

    public void ShowInfoDialog(string title, string message)
    {
        InfoDialogTitle = title;
        InfoDialogMessage = message;
        IsInfoDialogOpen = true;
    }

    [ObservableProperty] private bool _isToastVisible;
    [ObservableProperty] private string _toastMessage = string.Empty;
    [ObservableProperty] private bool _isSuccessToast = true;
    [ObservableProperty] private bool _isErrorToast;
    [ObservableProperty] private bool _isWarningToast;
    private CancellationTokenSource? _toastCts;

    public void ShowToast(string message, string? kind = null)
    {
        _toastCts?.Cancel();
        _toastCts?.Dispose();
        _toastCts = new CancellationTokenSource();
        var token = _toastCts.Token;

        var normalizedKind = (kind ?? "success").Trim().ToLowerInvariant();
        IsErrorToast = normalizedKind is "error" or "danger" or "fail" or "failed";
        IsWarningToast = normalizedKind is "warning" or "warn";
        IsSuccessToast = !IsErrorToast && !IsWarningToast;

        ToastMessage = message;
        IsToastVisible = true;
        int durationMs = IsErrorToast ? 3500 : 2500;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(durationMs, token);
                if (!token.IsCancellationRequested)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!token.IsCancellationRequested)
                            IsToastVisible = false;
                    });
                }
            }
            catch (TaskCanceledException)
            {
                // Ignored - superseded by subsequent toast
            }
        });
    }

    [ObservableProperty] private bool _isSwitchAccountsMenuOpen;

    [RelayCommand]
    public void OpenSwitchAccountsMenu() => IsSwitchAccountsMenuOpen = true;

    [RelayCommand]
    public void CloseSwitchAccountsMenu() => IsSwitchAccountsMenuOpen = false;

    [RelayCommand]
    public void ToggleSwitchAccountsMenu() => IsSwitchAccountsMenuOpen = !IsSwitchAccountsMenuOpen;

    [RelayCommand]
    public void SwitchAccount(AccountModel? account)
    {
        if (account == null) return;
        AccountsVm.SwitchAccount(account);
        RefreshState();
        OnPropertyChanged(nameof(ActiveAccountName));
        OnPropertyChanged(nameof(ActiveAccountType));
        OnPropertyChanged(nameof(ActiveAccountRow));
        ShowToast(string.Format(L10n.T("acc_switched_toast"), account.Username));
    }

    [RelayCommand]
    public async Task CopyActiveUsernameAsync()
    {
        if (string.IsNullOrWhiteSpace(ActiveAccountName)) return;
        try
        {
            if (await TryCopyTextToClipboardAsync(ActiveAccountName))
                ShowToast(string.Format(L10n.T("acc_copied_toast"), ActiveAccountName));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to copy username: {ex.Message}");
        }
    }

    private static async Task<bool> TryCopyTextToClipboardAsync(string text)
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } window })
        {
            var topLevel = TopLevel.GetTopLevel(window);
            if (topLevel?.Clipboard != null)
            {
                var transfer = new DataTransfer();
                transfer.Add(DataTransferItem.CreateText(text));
                await topLevel.Clipboard.SetDataAsync(transfer);
                return true;
            }
        }
        return false;
    }

    [ObservableProperty] private bool _isDeleteAccountConfirmOpen;
    [ObservableProperty] private string _pendingDeleteAccountName = string.Empty;
    [ObservableProperty] private AccountModel? _pendingDeleteAccount;

    [RelayCommand]
    public void RequestDeleteActiveAccount()
    {
        var active = ActiveAccountRow?.Model
            ?? AccountsVm.SelectedAccount
            ?? _accountService.GetActiveAccount()
            ?? _accountService.GetAccounts().FirstOrDefault(a => a.Username == ActiveAccountName)
            ?? _accountService.GetAccounts().FirstOrDefault();

        if (active == null)
        {
            ShowToast(L10n.T("acc_no_active_toast"));
            return;
        }

        PendingDeleteAccount = active;
        PendingDeleteAccountName = active.Username;
        IsDeleteAccountConfirmOpen = true;
    }

    [RelayCommand]
    private void CancelDeleteAccountConfirm()
    {
        IsDeleteAccountConfirmOpen = false;
        PendingDeleteAccount = null;
        PendingDeleteAccountName = string.Empty;
    }

    [RelayCommand]
    private void ConfirmDeleteAccount()
    {
        if (PendingDeleteAccount != null)
        {
            var name = PendingDeleteAccount.Username;
            AccountsVm.DeleteAccount(PendingDeleteAccount);
            RefreshState();
            OnPropertyChanged(nameof(ActiveAccountName));
            OnPropertyChanged(nameof(ActiveAccountType));
            OnPropertyChanged(nameof(ActiveAccountRow));
            ShowToast(string.Format(L10n.T("acc_deleted_toast"), name));
        }
        IsDeleteAccountConfirmOpen = false;
        PendingDeleteAccount = null;
        PendingDeleteAccountName = string.Empty;
    }

    [RelayCommand]
    private void CloseDialogs()
    {
        if (PluginModals.RequestEscapeClose())
            return;

        SaveLauncherConfig();
        IsCreateDialogOpen = false;
        IsJavaInstallerOpen = false;
        IsVersionPickerOpen = false;
        IsElyByErrorOpen = false;
        IsDeleteConfirmOpen = false;
        if (IsHardwareAccelConfirmOpen)
            CancelHardwareAccelRestart();
        if (IsPluginTrustModalOpen)
            CancelPluginTrust();
        if (IsPluginDetailsModalOpen)
            ClosePluginDetails();
        IsCloneDialogOpen = false;
        IsServerUnderDevDialogOpen = false;
        InstancesManager.IsGroupDialogOpen = false;
        PendingDeleteInstance = null;
        FilterVersions();
    }
    #endregion
}
