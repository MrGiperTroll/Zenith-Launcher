using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Jint;
using Xunit;
using static ZenithLauncher.Tests.PluginTestHelpers;

namespace ZenithLauncher.Tests;

public class CrashDoctorLocalizationTests
{
    [Fact]
    public void CrashDoctorFormatterPreservesReplacementTokensAndDoesNotReparseArguments()
    {
        var source = File.ReadAllText(Path.Combine(ResolveBundledPluginsDir(), "crash-doctor.js"));
        var start = source.IndexOf("  function normalizeLang(", StringComparison.Ordinal);
        var end = source.IndexOf("  function formatCauseText(", start, StringComparison.Ordinal);
        var engine = new Engine();
        engine.Execute("const I18N = { en: { test: '{0}|{1}|{0}|{2}' } }; let currentLang = 'en';" + source[start..end]);
        Assert.Equal("$&$1|next|$&$1|{2}", engine.Evaluate("t('test', '$&$1', 'next')").AsString());
        Assert.Equal("pt-BR", engine.Evaluate("normalizeLang('pt_BR')").AsString());
        Assert.Equal("en", engine.Evaluate("normalizeLang('unknown')").AsString());
    }

    [Fact]
    public void CrashDoctor_AllCoreLocalesHaveIdenticalI18nKeysAndFormatArguments()
    {
        var path = Path.Combine(ResolveBundledPluginsDir(), "crash-doctor.js");
        var jsSource = File.ReadAllText(path);

        int idx = jsSource.IndexOf("const I18N = {", StringComparison.Ordinal);
        int endIdx = jsSource.IndexOf("export function register", StringComparison.Ordinal);
        Assert.True(idx >= 0 && endIdx > idx);

        string i18nChunk = jsSource[idx..endIdx];
        var engine = new Engine();
        engine.Execute(i18nChunk);
        var keysByLang = engine.Evaluate("""
            (function() {
              const langs = Object.keys(I18N).sort();
              const out = {};
              for (const l of langs) out[l] = Object.keys(I18N[l]).sort();
              return JSON.stringify(out);
            })()
            """).AsString();

        using var doc = JsonDocument.Parse(keysByLang);
        var expectedLocales = new[] { "de", "en", "es", "fr", "pl", "pt-BR", "ru", "tr", "uk" };
        Assert.Equal(expectedLocales, doc.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToArray());

        var enKeys = doc.RootElement.GetProperty("en").EnumerateArray().Select(e => e.GetString()!).ToArray();
        var placeholdersJson = engine.Evaluate("""
            (function() {
              const out = {};
              for (const l of Object.keys(I18N)) {
                out[l] = {};
                for (const k of Object.keys(I18N[l])) {
                  const matches = String(I18N[l][k]).match(/\{\d+\}/g) || [];
                  out[l][k] = Array.from(new Set(matches)).sort();
                }
              }
              return JSON.stringify(out);
            })()
            """).AsString();
        using var phDoc = JsonDocument.Parse(placeholdersJson);

        foreach (var loc in expectedLocales)
        {
            var locKeys = doc.RootElement.GetProperty(loc).EnumerateArray().Select(e => e.GetString()!).ToArray();
            Assert.Equal(enKeys, locKeys);
            foreach (var key in enKeys)
            {
                var enPh = phDoc.RootElement.GetProperty("en").GetProperty(key).EnumerateArray().Select(x => x.GetString()!).ToArray();
                var locPh = phDoc.RootElement.GetProperty(loc).GetProperty(key).EnumerateArray().Select(x => x.GetString()!).ToArray();
                Assert.Equal(enPh, locPh);
            }
        }
    }
}
