using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels.Components;

public partial class NavigationViewModel
{
    public void UpdateActiveInstanceTab(string instanceName, string tab)
    {
        if (_historyIndex >= 0 && _historyIndex < _navHistory.Count)
        {
            var cur = _navHistory[_historyIndex];
            if (cur.Page == LauncherNavPage.EditInstance)
            {
                cur.SubTitle = tab;
                RebuildBreadcrumbs(cur);
            }
        }
    }

    public void RebuildActiveBreadcrumbs()
    {
        if (_historyIndex >= 0 && _historyIndex < _navHistory.Count)
            RebuildBreadcrumbs(_navHistory[_historyIndex]);
    }

    public void RebuildBreadcrumbs(HistoryEntry entry)
    {
        Breadcrumbs.Clear();
        var homeItem = new BreadcrumbItem
        {
            Title = L10n.T("nav_home"),
            IsLast = entry.Page == LauncherNavPage.Profiles,
            OnClick = () => NavigateToProfiles()
        };
        Breadcrumbs.Add(homeItem);

        switch (entry.Page)
        {
            case LauncherNavPage.Modpacks:
                var modpacks = GetModpacksBrowser?.Invoke();
                bool hasInstanceContext = entry.Instance != null;
                if (hasInstanceContext)
                {
                    var targetTab = entry.SourceInstanceTab ?? entry.SubTitle ?? "Overview";
                    Breadcrumbs.Add(new BreadcrumbItem
                    {
                        Title = entry.Instance!.Name,
                        IsLast = false,
                        OnClick = () => NavigateBackToInstance(entry, targetTab)
                    });
                }

                if (modpacks?.SelectedProject != null)
                {
                    bool isAuthor = modpacks.IsAuthorProfileOpen && modpacks.CurrentAuthorProfileVm != null;
                    Breadcrumbs.Add(new BreadcrumbItem
                    {
                        Title = L10n.T("nav_catalog"),
                        IsLast = false,
                        OnClick = () =>
                        {
                            modpacks.CloseAuthorProfile();
                            modpacks.SelectedProject = null;
                        }
                    });
                    Breadcrumbs.Add(new BreadcrumbItem
                    {
                        Title = modpacks.SelectedProject.Title,
                        IsLast = !isAuthor,
                        OnClick = () => modpacks.CloseAuthorProfile()
                    });
                    if (isAuthor)
                    {
                        var authorName = !string.IsNullOrWhiteSpace(modpacks.CurrentAuthorProfileVm!.Username)
                            ? modpacks.CurrentAuthorProfileVm.Username
                            : modpacks.SelectedProject.Author;
                        Breadcrumbs.Add(new BreadcrumbItem
                        {
                            Title = authorName,
                            IsLast = true
                        });
                    }
                }
                else
                {
                    Breadcrumbs.Add(new BreadcrumbItem
                    {
                        Title = L10n.T("nav_catalog"),
                        IsLast = true,
                        OnClick = hasInstanceContext ? null : () => NavigateToModpacks()
                    });
                }
                break;

            case LauncherNavPage.EditInstance:
                var instName = entry.Instance?.Name ?? entry.Title;
                var currentTab = string.IsNullOrWhiteSpace(entry.SubTitle) ? "Overview" : entry.SubTitle;
                Breadcrumbs.Add(new BreadcrumbItem
                {
                    Title = instName,
                    IsLast = false,
                    OnClick = () => entry.EditInstanceVm?.SelectTab("Overview")
                });
                Breadcrumbs.Add(new BreadcrumbItem
                {
                    Title = GetLocalizedTabTitle(currentTab),
                    IsLast = true,
                    OnClick = () => entry.EditInstanceVm?.SelectTab(currentTab)
                });
                break;

            case LauncherNavPage.ContentBrowser:
                var parentName = entry.Title;
                Breadcrumbs.Add(new BreadcrumbItem
                {
                    Title = parentName,
                    IsLast = false,
                    OnClick = () => NavigateBackToInstance(entry, "Overview")
                });

                if (!string.IsNullOrWhiteSpace(entry.SubTitle) && entry.SubTitle != "Overview")
                {
                    Breadcrumbs.Add(new BreadcrumbItem
                    {
                        Title = GetLocalizedTabTitle(entry.SubTitle),
                        IsLast = false,
                        OnClick = () => NavigateBackToInstance(entry, entry.SubTitle)
                    });
                }

                var hasSelectedProj = CurrentContentBrowserVm?.SelectedProject != null;
                bool isAuthorContent = hasSelectedProj && CurrentContentBrowserVm!.IsAuthorProfileOpen && CurrentContentBrowserVm.CurrentAuthorProfileVm != null;
                Breadcrumbs.Add(new BreadcrumbItem
                {
                    Title = L10n.T("cb_title"),
                    IsLast = !hasSelectedProj,
                    OnClick = () =>
                    {
                        if (CurrentContentBrowserVm != null)
                        {
                            CurrentContentBrowserVm.CloseAuthorProfile();
                            CurrentContentBrowserVm.SelectedProject = null;
                        }
                    }
                });

                if (hasSelectedProj && CurrentContentBrowserVm?.SelectedProject != null)
                {
                    Breadcrumbs.Add(new BreadcrumbItem
                    {
                        Title = CurrentContentBrowserVm.SelectedProject.Title,
                        IsLast = !isAuthorContent,
                        OnClick = () => CurrentContentBrowserVm?.CloseAuthorProfile()
                    });

                    if (isAuthorContent)
                    {
                        var authorName = !string.IsNullOrWhiteSpace(CurrentContentBrowserVm.CurrentAuthorProfileVm!.Username)
                            ? CurrentContentBrowserVm.CurrentAuthorProfileVm.Username
                            : CurrentContentBrowserVm.SelectedProject.Author;
                        Breadcrumbs.Add(new BreadcrumbItem
                        {
                            Title = authorName,
                            IsLast = true
                        });
                    }
                }
                break;

            case LauncherNavPage.Settings:
                Breadcrumbs.Add(new BreadcrumbItem
                {
                    Title = L10n.T("nav_settings"),
                    IsLast = true,
                    OnClick = () => NavigateToSettings()
                });
                break;

            case LauncherNavPage.Accounts:
                Breadcrumbs.Add(new BreadcrumbItem
                {
                    Title = L10n.T("acc_manage"),
                    IsLast = true,
                    OnClick = () => NavigateToAccounts()
                });
                break;

            case LauncherNavPage.CreateProfile:
                Breadcrumbs.Add(new BreadcrumbItem
                {
                    Title = L10n.T("cp_title"),
                    IsLast = true,
                    OnClick = () => NavigateToCreateProfile()
                });
                break;

            case LauncherNavPage.CreateServer:
                Breadcrumbs.Add(new BreadcrumbItem
                {
                    Title = L10n.T("nav_create_server"),
                    IsLast = false,
                    OnClick = () =>
                    {
                        if (CreateServerVm != null && CreateServerVm.ExistingServers.Count > 0)
                        {
                            CreateServerVm.IsDashboardMode = true;
                            CreateServerVm.IsCreatingNewServer = false;
                        }
                        RebuildBreadcrumbs(entry);
                    }
                });

                if (CreateServerVm != null && CreateServerVm.IsDashboardMode && !CreateServerVm.IsCreatingNewServer && !string.IsNullOrWhiteSpace(CreateServerVm.SelectedServerName))
                {
                    Breadcrumbs.Add(new BreadcrumbItem
                    {
                        Title = CreateServerVm.SelectedServerName,
                        IsLast = false,
                        OnClick = () =>
                        {
                            CreateServerVm.SelectedTab = 0;
                            RebuildBreadcrumbs(entry);
                        }
                    });

                    string tabTitle = CreateServerVm.SelectedTab switch
                    {
                        0 => L10n.T("cs_tab_overview"),
                        1 => L10n.T("cs_tab_properties"),
                        2 => CreateServerVm.PluginsTabTitle,
                        3 => L10n.T("cs_tab_settings"),
                        4 => L10n.T("cs_tab_players"),
                        5 => L10n.T("cs_tab_files"),
                        6 => L10n.T("cs_tab_console"),
                        7 => L10n.T("cs_tab_world"),
                        _ => L10n.T("nav_create_server")
                    };

                    Breadcrumbs.Add(new BreadcrumbItem
                    {
                        Title = tabTitle,
                        IsLast = true
                    });
                }
                else
                {
                    Breadcrumbs.Add(new BreadcrumbItem
                    {
                        Title = L10n.T("cs_title"),
                        IsLast = true
                    });
                }
                break;

            case LauncherNavPage.ServerManager:
                if (entry.Instance != null)
                {
                    Breadcrumbs.Add(new BreadcrumbItem
                    {
                        Title = entry.Instance.Name,
                        IsLast = false,
                        OnClick = () =>
                        {
                            entry.EditInstanceVm?.RefreshServers();
                            NavigateBackToInstance(entry, "Servers");
                        }
                    });
                }
                Breadcrumbs.Add(new BreadcrumbItem
                {
                    Title = L10n.T("tab_servers"),
                    IsLast = true
                });
                break;

            case LauncherNavPage.PluginPage:
                Breadcrumbs.Add(new BreadcrumbItem
                {
                    Title = entry.Title,
                    IsLast = true
                });
                break;
        }

        for (int i = 0; i < Breadcrumbs.Count; i++)
        {
            Breadcrumbs[i].ShowSeparator = (i > 0);
        }
    }

    private static string GetLocalizedTabTitle(string tab) => tab switch
    {
        "Overview" => L10n.T("tab_overview"),
        "Logs" => L10n.T("tab_logs"),
        "Mods" => L10n.T("tab_mods"),
        "Resource Packs" => L10n.T("tab_resourcepacks"),
        "Shader Packs" => L10n.T("tab_shaders"),
        "Data Packs" => L10n.T("tab_datapacks"),
        "Worlds" => L10n.T("tab_worlds"),
        "Servers" => L10n.T("tab_servers"),
        "Screenshots" => L10n.T("tab_screenshots"),
        "Settings" or "General" => L10n.T("tab_settings"),
        _ => tab
    };

    [RelayCommand]
    public void NavigateToBreadcrumb(BreadcrumbItem? item)
    {
        if (item == null || item.IsLast) return;
        item.OnClick?.Invoke();
    }
}
