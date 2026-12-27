using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace ZenithLauncher.Services.Localization;

/// <summary>
/// Optional live translation editor mode for reviewing and fixing UI strings directly inside
/// the launcher. Enabled in dedicated <c>TRANSLATION_EDITOR</c> builds or via <c>--edit-l10n</c>.
/// All edits are saved atomically to <c>translations_&lt;lang&gt;.txt</c> beside the executable
/// (or in the launcher data directory if the executable folder is read-only).
/// </summary>
public static class TranslationEditorService
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Dictionary<string, string>> Cache =
        new(StringComparer.OrdinalIgnoreCase);

#if !TRANSLATION_EDITOR
    private static bool? _cliEnabled;
#endif

    public static bool IsEnabled
    {
        get
        {
#if TRANSLATION_EDITOR
            return true;
#else
            if (_cliEnabled is { } cached)
                return cached;
            try
            {
                _cliEnabled = Environment.GetCommandLineArgs()
                    .Any(a => string.Equals(a, "--edit-l10n", StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                _cliEnabled = false;
            }
            return _cliEnabled.Value;
#endif
        }
    }

    public static string? OverrideDirectoryOverrideForTests { get; set; }

    public static string GetOverrideFilePath(string langCode)
    {
        var safeCode = string.Concat((langCode ?? "en").Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_'));
        if (string.IsNullOrEmpty(safeCode))
            safeCode = "en";
        var fileName = $"translations_{safeCode}.txt";

        if (!string.IsNullOrWhiteSpace(OverrideDirectoryOverrideForTests))
            return Path.Combine(OverrideDirectoryOverrideForTests, fileName);

        var exeDir = AppContext.BaseDirectory;
        if (IsDirectoryWritable(exeDir))
            return Path.Combine(exeDir, fileName);

        return Path.Combine(ZenithPaths.AppDataDir, fileName);
    }

    public static bool TryGetOverride(string langCode, string key, out string value)
    {
        lock (Gate)
        {
            var dict = LoadLocked(langCode);
            if (dict.TryGetValue(key, out var found) && !string.IsNullOrEmpty(found))
            {
                value = found;
                return true;
            }
        }
        value = string.Empty;
        return false;
    }

    public static bool HasOverride(string langCode, string key)
    {
        lock (Gate)
            return LoadLocked(langCode).ContainsKey(key);
    }

    public static string SetOverride(string langCode, string key, string newValue)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("Translation key cannot be empty.", nameof(key));

        string path;
        lock (Gate)
        {
            var dict = LoadLocked(langCode);
            dict[key] = newValue ?? string.Empty;
            path = SaveLocked(langCode, dict);
        }

        L10n.NotifyLanguageRefreshed();
        return path;
    }

    public static string RemoveOverride(string langCode, string key)
    {
        string path;
        lock (Gate)
        {
            var dict = LoadLocked(langCode);
            dict.Remove(key);
            path = SaveLocked(langCode, dict);
        }

        L10n.NotifyLanguageRefreshed();
        return path;
    }

    public static void ResetCacheForTests()
    {
        lock (Gate)
            Cache.Clear();
    }

    private static Dictionary<string, string> LoadLocked(string langCode)
    {
        if (Cache.TryGetValue(langCode, out var existing))
            return existing;

        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        var path = GetOverrideFilePath(langCode);
        if (File.Exists(path))
        {
            try
            {
                foreach (var rawLine in File.ReadAllLines(path, Encoding.UTF8))
                {
                    var line = rawLine.TrimEnd('\r', '\n');
                    var trimmed = line.TrimStart();
                    if (string.IsNullOrWhiteSpace(trimmed) || trimmed.StartsWith('#'))
                        continue;

                    var eqIdx = line.IndexOf('=');
                    if (eqIdx <= 0)
                        continue;

                    var key = line[..eqIdx].Trim();
                    var val = line[(eqIdx + 1)..];
                    if (val.StartsWith(' '))
                        val = val[1..];
                    if (!string.IsNullOrEmpty(key))
                        dict[key] = Unescape(val);
                }
            }
            catch (Exception ex)
            {
                LauncherLog.Warn($"[TranslationEditor] Failed to read '{path}': {ex.Message}");
            }
        }

        Cache[langCode] = dict;
        return dict;
    }

    private static string SaveLocked(string langCode, Dictionary<string, string> dict)
    {
        var path = GetOverrideFilePath(langCode);
        var sb = new StringBuilder();
        sb.AppendLine($"# Zenith Launcher translation overrides ({langCode})");
        sb.AppendLine("# Format: key = translated text (use \\n for newlines)");
        sb.AppendLine("# Double-click any UI text in the test build to edit and save here.");
        sb.AppendLine();

        foreach (var kvp in dict.OrderBy(k => k.Key, StringComparer.Ordinal))
            sb.Append(kvp.Key).Append(" = ").AppendLine(Escape(kvp.Value));

        AtomicFileWriter.WriteAllText(path, sb.ToString(), flushToDisk: true);
        return path;
    }

    private static string Escape(string value) =>
        (value ?? string.Empty)
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);

    private static string Unescape(string value)
    {
        if (!value.Contains('\\'))
            return value;

        var sb = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length)
            {
                var next = value[i + 1];
                if (next == 'n') { sb.Append('\n'); i++; continue; }
                if (next == 'r') { sb.Append('\r'); i++; continue; }
                if (next == '\\') { sb.Append('\\'); i++; continue; }
            }
            sb.Append(value[i]);
        }
        return sb.ToString();
    }

    private static bool IsDirectoryWritable(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, $".l10n_probe_{Guid.NewGuid():N}");
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
