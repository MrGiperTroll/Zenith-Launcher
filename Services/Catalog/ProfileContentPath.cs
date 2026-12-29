using System;
using System.IO;

namespace ZenithLauncher.Services.Catalog;

internal static class ProfileContentPath
{
    internal static string Check(string root, string path)
    {
        var physicalRoot = WindowsPathSafety.ResolveFinalPathWithAncestors(root);
        var expected = Path.GetFullPath(Path.Combine(physicalRoot, Path.GetRelativePath(root, path)));
        var actual = WindowsPathSafety.ResolveFinalPathWithAncestors(path);
        if (!WindowsPathSafety.IsUnderDirectory(expected, physicalRoot) ||
            !string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"Content path redirects outside its intended location: '{path}'.");
        return path;
    }
}