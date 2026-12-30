using System.Text.Json;
using Xunit;
using ZenithLauncher.Models;

namespace ZenithLauncher.Tests;

public class RetiredCrashSettingsTests
{
    [Fact]
    public void OldCrashPreferencesAreIgnoredWithoutResettingOtherSettings()
    {
        const string legacy = """{"RamMb":8192,"GameWidth":1536,"AiCrashDoctorEnabled":true,"AiCrashDoctorConsentAsked":true}""";
        var typeInfo = LauncherJsonContext.Default.LauncherConfigData;
        var config = Assert.IsType<LauncherConfigData>(JsonSerializer.Deserialize(legacy, typeInfo));
        Assert.Equal(8192, config.RamMb);
        Assert.Equal(1536, config.GameWidth);
        using var saved = JsonDocument.Parse(JsonSerializer.Serialize(config, typeInfo));
        Assert.False(saved.RootElement.TryGetProperty("AiCrashDoctorEnabled", out _));
        Assert.False(saved.RootElement.TryGetProperty("AiCrashDoctorConsentAsked", out _));
    }
}
