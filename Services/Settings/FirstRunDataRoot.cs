using System;
using System.IO;
using System.Linq;

namespace ZenithLauncher.Services.Settings;

internal static class FirstRunDataRoot
{
    public static string? Validate(string destination)
    {
        if (ZenithPaths.IsDataDirOverridden) return null;
        return ValidateEmptyFolder(ZenithPaths.AppDataDir, destination);
    }

    internal static string? ValidateEmptyFolder(string source, string destination)
    {
        if (!Path.IsPathFullyQualified(destination)) return null;
        if (string.Equals(Path.GetPathRoot(destination), destination, StringComparison.OrdinalIgnoreCase))
            destination = Path.Combine(destination, ".zenith");
        var (valid, folder) = ZenithPaths.ValidateDataRootCandidate(source, destination);
        if (!valid || folder == null) return null;
        return Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any() ? null : folder;
    }

    public static string? Copy(string destination)
    {
        // Recheck after plugin approval and the final config write, before committing the pointer.
        if (Validate(destination) == null) return L10n.T("setup_invalid_folder");
        var result = ZenithPaths.CopyDataRootSafely(ZenithPaths.AppDataDir, destination);
        if (!result.Ok || !File.Exists(Path.Combine(destination, "launcher_config.json")))
            return result.Error ?? L10n.T("setup_invalid_folder");
        ZenithPaths.SaveConfiguredDataRoot(destination);
        return null;
    }
}
