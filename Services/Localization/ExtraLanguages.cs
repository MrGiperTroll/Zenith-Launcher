using System;
using System.Collections.Generic;
using System.Linq;

namespace ZenithLauncher.Services.Localization;

public enum ExtraLanguageCategory
{
    Community,
    Scripts,
    Exotic
}

public sealed record ExtraLanguageDefinition(
    string Code,
    string NativeName,
    string EnglishName,
    ExtraLanguageCategory Category,
    string SampleChars,
    IReadOnlyDictionary<string, string> Strings);

/// <summary>
/// Catalog of optional community, global-script, and exotic/novelty languages that users
/// can add from the Language Picker modal without bloating core release locale parity.
/// Missing keys automatically fall back to English via <see cref="L10n.T"/>.
/// </summary>
public static class ExtraLanguages
{
    public static readonly IReadOnlyList<ExtraLanguageDefinition> All =
    [
        // Community
        new("it", "Italiano", "Italian", ExtraLanguageCategory.Community, "àèéìòù", ExtraLanguageTranslations.Italian),
        new("cs", "Čeština", "Czech", ExtraLanguageCategory.Community, "ěščřžýáíéůú", ExtraLanguageTranslations.Czech),
        new("kk", "Қазақша", "Kazakh", ExtraLanguageCategory.Community, "әғқңөұүһі", ExtraLanguageTranslations.Kazakh),
        new("be", "Беларуская", "Belarusian", ExtraLanguageCategory.Community, "ёіў", ExtraLanguageTranslations.Belarusian),
        new("id", "Bahasa Indonesia", "Indonesian", ExtraLanguageCategory.Community, "ABCabc", ExtraLanguageTranslations.Indonesian),
        new("lt", "Lietuvių", "Lithuanian", ExtraLanguageCategory.Community, "ąčęėįšųūž", ExtraLanguageTranslations.Lithuanian),
        new("vi", "Tiếng Việt", "Vietnamese", ExtraLanguageCategory.Community, "ăâđêôơưệ", ExtraLanguageTranslations.Vietnamese),

        // Global Scripts (test real glyph coverage across fonts)
        new("zh-CN", "简体中文", "Chinese (Simplified)", ExtraLanguageCategory.Scripts, "简体中文我的世界", ExtraLanguageTranslations.ChineseSimplified),
        new("ja", "日本語", "Japanese", ExtraLanguageCategory.Scripts, "日本語マインクラフト", ExtraLanguageTranslations.Japanese),
        new("ko", "한국어", "Korean", ExtraLanguageCategory.Scripts, "한국어마인크래프트", ExtraLanguageTranslations.Korean),
        new("el", "Ελληνικά", "Greek", ExtraLanguageCategory.Scripts, "Ελληνικά", ExtraLanguageTranslations.Greek),
        new("ar", "العربية", "Arabic", ExtraLanguageCategory.Scripts, "العربية", ExtraLanguageTranslations.Arabic),
        new("he", "עברית", "Hebrew", ExtraLanguageCategory.Scripts, "עברית", ExtraLanguageTranslations.Hebrew),
        new("th", "ไทย", "Thai", ExtraLanguageCategory.Scripts, "ไทย", ExtraLanguageTranslations.Thai),
        new("hi", "हिन्दी", "Hindi", ExtraLanguageCategory.Scripts, "हिन्दी", ExtraLanguageTranslations.Hindi),

        // Exotic & Fun
        new("tlh", "tlhIngan Hol", "Klingon (Latin)", ExtraLanguageCategory.Exotic, "tlhIngan Hol", ExtraLanguageTranslations.KlingonLatin),
        new("tlh-Piqd", " ", "Klingon (pIqaD)", ExtraLanguageCategory.Exotic, "\uF8D0\uF8D1\uF8E9\uF8D7\uF8E3\uF8DC", ExtraLanguageTranslations.KlingonPiqad),
        new("en-PT", "Pirate Speak", "Pirate Speak", ExtraLanguageCategory.Exotic, "Ahoy Matey", ExtraLanguageTranslations.Pirate),
        new("en-LOL", "LOLCAT", "LOLCAT", ExtraLanguageCategory.Exotic, "Kitteh Craft", ExtraLanguageTranslations.Lolcat),
        new("eo", "Esperanto", "Esperanto", ExtraLanguageCategory.Exotic, "ĉĝĥĵŝŭ", ExtraLanguageTranslations.Esperanto),
        new("la", "Latina", "Latin", ExtraLanguageCategory.Exotic, "Latina", ExtraLanguageTranslations.Latin),
        new("non-Runr", "ᚠᚢᚦᚨᚱᚲ", "Runic (Elder Futhark)", ExtraLanguageCategory.Exotic, "ᚠᚢᚦᚨᚱᚲ", ExtraLanguageTranslations.Runic),
    ];

    private static readonly Dictionary<string, ExtraLanguageDefinition> ByCode =
        All.ToDictionary(x => x.Code, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, ExtraLanguageDefinition> ByNativeName =
        All.ToDictionary(x => x.NativeName, StringComparer.Ordinal);

    public static ExtraLanguageDefinition? FindByCode(string? code) =>
        !string.IsNullOrWhiteSpace(code) && ByCode.TryGetValue(code.Trim(), out var def) ? def : null;

    public static ExtraLanguageDefinition? FindByDisplayName(string? displayName) =>
        !string.IsNullOrWhiteSpace(displayName) && ByNativeName.TryGetValue(displayName.Trim(), out var def) ? def : null;

    public static ExtraLanguageDefinition? Find(string? codeOrDisplay) =>
        FindByCode(codeOrDisplay) ?? FindByDisplayName(codeOrDisplay);
}
