using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ZenithLauncher.Services;

public record JvmValidationResult(
    bool HasIncompatibleFlags,
    IReadOnlyList<string> IncompatibleFlags,
    string WarningMessage,
    string CleanedArgs);

public static class JvmArgsValidator
{
    private static readonly string[] ObsoleteModernFlags =
    {
        "-XX:+UseConcMarkSweepGC",
        "-XX:-UseConcMarkSweepGC",
        "-XX:+CMSIncrementalMode",
        "-XX:-CMSIncrementalMode",
        "-XX:+CMSClassUnloadingEnabled",
        "-XX:-CMSClassUnloadingEnabled",
        "-XX:+CMSPermGenSweepingEnabled",
        "-XX:-CMSPermGenSweepingEnabled",
        "-XX:+UseParNewGC",
        "-XX:-UseParNewGC",
        "-Xincgc",
        "-XX:+AggressiveOpts",
        "-XX:-AggressiveOpts"
    };

    private static readonly string[] ObsoleteModernPrefixes =
    {
        "-XX:MaxPermSize=",
        "-XX:PermSize="
    };

    private static readonly string[] ModernOnlyPrefixes =
    {
        "--add-opens",
        "--add-exports",
        "--add-modules",
        "--add-reads",
        "--patch-module",
        "--illegal-access"
    };

    internal static bool RequiresSeparateOperand(string flag) =>
        ModernOnlyPrefixes.Contains(flag, StringComparer.OrdinalIgnoreCase);

    internal static bool IsIncompatible(string flag, int javaMajor)
    {
        if (javaMajor <= 0) return false;
        if (javaMajor >= 14 && (ObsoleteModernFlags.Contains(flag, StringComparer.OrdinalIgnoreCase) ||
            ObsoleteModernPrefixes.Any(prefix => flag.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))))
            return true;
        if (javaMajor < 9 && ModernOnlyPrefixes.Any(option =>
            flag.Equals(option, StringComparison.OrdinalIgnoreCase) ||
            flag.StartsWith(option + "=", StringComparison.OrdinalIgnoreCase)))
            return true;
        // JEP 12 and JEP 333 landed in Java 12 and 11 respectively.
        if (javaMajor < 12 && flag.Equals("--enable-preview", StringComparison.OrdinalIgnoreCase)) return true;
        if (javaMajor < 11 && (flag.Equals("-XX:+UseZGC", StringComparison.OrdinalIgnoreCase) ||
            flag.Equals("-XX:-UseZGC", StringComparison.OrdinalIgnoreCase))) return true;
        // Shenandoah is also available in vendor backports; do not reject it by major alone.
        return false;
    }

    public static JvmValidationResult Validate(string? jvmArgs, int javaMajor)
    {
        if (string.IsNullOrWhiteSpace(jvmArgs))
        {
            return new JvmValidationResult(false, Array.Empty<string>(), string.Empty, string.Empty);
        }

        var tokens = SplitArgs(jvmArgs, preserveSyntax: true);
        var incompatible = new List<string>();
        var tokensToRemove = new HashSet<int>();

        for (int i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i].Trim('"');
            if (!IsIncompatible(token, javaMajor)) continue;
            incompatible.Add(token);
            tokensToRemove.Add(i);
            if (RequiresSeparateOperand(token) && i + 1 < tokens.Count && !tokens[i + 1].TrimStart('"').StartsWith('-'))
                tokensToRemove.Add(++i);
        }

        if (incompatible.Count == 0)
        {
            return new JvmValidationResult(false, Array.Empty<string>(), string.Empty, jvmArgs.Trim());
        }

        var remaining = tokens.Where((_, index) => !tokensToRemove.Contains(index));
        var cleaned = string.Join(" ", remaining).Trim();

        var flagsList = string.Join(", ", incompatible.Distinct());
        var warning = $"{L10n.T("jvm_warn_incompatible")} {flagsList}";

        return new JvmValidationResult(true, incompatible, warning, cleaned);
    }

    // Windows quoting: only backslashes immediately before a quote are escapes.
    internal static List<string> SplitArgs(string args, bool preserveSyntax = false)
    {
        var result = new List<string>();
        var value = new StringBuilder();
        for (int i = 0; i < args.Length;)
        {
            if (char.IsWhiteSpace(args[i])) { i++; continue; }
            int start = i;
            bool quoted = false;
            value.Clear();
            while (i < args.Length && (quoted || !char.IsWhiteSpace(args[i])))
            {
                int slashStart = i;
                while (i < args.Length && args[i] == '\\') i++;
                int slashes = i - slashStart;
                if (i < args.Length && args[i] == '"')
                {
                    value.Append('\\', slashes / 2);
                    if (slashes % 2 == 0) quoted = !quoted;
                    else value.Append('"');
                    i++;
                }
                else
                {
                    value.Append('\\', slashes);
                    if (i < args.Length && (quoted || !char.IsWhiteSpace(args[i]))) value.Append(args[i++]);
                }
            }
            if (quoted && !preserveSyntax) throw new FormatException(L10n.T("jvm_unclosed_quote"));
            result.Add(preserveSyntax ? args[start..i] : value.ToString());
        }
        return result;
    }

    /// <summary>
    /// Compensates for CmlLib's KeyValueArgument.Escape, which wraps whitespace-containing
    /// tokens in quotes without doubling trailing backslashes and replaces '"' with '\"'
    /// without doubling preceding backslashes.
    /// </summary>
    internal static string PrepareTokenForCmlLib(string token)
    {
        if (string.IsNullOrEmpty(token))
            return token;

        bool hasWhitespace = token.Any(char.IsWhiteSpace);
        bool needsQuoteEscape = token.Contains("\\\"", StringComparison.Ordinal);
        bool needsTrailingEscape = hasWhitespace && token[^1] == '\\';
        if (!needsQuoteEscape && !needsTrailingEscape)
            return token;

        var sb = new StringBuilder(token.Length + 4);
        int i = 0;
        while (i < token.Length)
        {
            if (token[i] == '\\')
            {
                int slashStart = i;
                while (i < token.Length && token[i] == '\\') i++;
                int slashes = i - slashStart;
                bool beforeQuote = i < token.Length && token[i] == '"';
                bool trailingBeforeWrap = needsTrailingEscape && i == token.Length;
                if (beforeQuote || trailingBeforeWrap)
                    sb.Append('\\', slashes * 2);
                else
                    sb.Append('\\', slashes);
            }
            else
            {
                sb.Append(token[i++]);
            }
        }
        return sb.ToString();
    }
}
