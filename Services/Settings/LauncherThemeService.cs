using ZenithLauncher.Models;
using ZenithLauncher.UI.Theming;

namespace ZenithLauncher.Services;

public interface ILauncherThemeService
{
    void Apply(LauncherConfigData config);
}

internal sealed class LauncherThemeService : ILauncherThemeService
{
    public void Apply(LauncherConfigData config) => ZenithTheme.Apply(config);
}
