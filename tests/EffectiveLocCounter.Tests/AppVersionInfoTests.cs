using EffectiveLocCounter.Core;
using EffectiveLocCounter.WinForms;

namespace EffectiveLocCounter.Tests;

public sealed class AppVersionInfoTests
{
    [Theory]
    [InlineData("1.0.0-rc.1+4a2c08b1234567890abcdef1234567890abcdef", "1.0.0-rc.1")]
    [InlineData("1.0.0+4a2c08b", "1.0.0")]
    [InlineData("1.0.0-rc.1", "1.0.0-rc.1")]
    [InlineData("  2.3.4-beta.2+build.123  ", "2.3.4-beta.2")]
    [InlineData("1.2.3+", "1.2.3")]
    public void FormatDisplayVersion_StripsBuildMetadata(string informational, string expected)
    {
        Assert.Equal(expected, AppVersionInfo.FormatDisplayVersion(informational, new Version(9, 9, 9, 0)));
    }

    [Theory]
    [InlineData(null, 1, 2, 3, "1.2.3")]
    [InlineData("", 1, 2, 0, "1.2.0")]
    [InlineData("   ", 2, 0, 5, "2.0.5")]
    [InlineData("+4a2c08b", 1, 0, 0, "1.0.0")]
    public void FormatDisplayVersion_FallsBackToAssemblyVersion(
        string? informational, int major, int minor, int build, string expected)
    {
        Assert.Equal(expected, AppVersionInfo.FormatDisplayVersion(informational, new Version(major, minor, build, 0)));
    }

    [Fact]
    public void FormatDisplayVersion_ReturnsDefaultWhenBothMissing()
    {
        Assert.Equal("0.0.0", AppVersionInfo.FormatDisplayVersion(null, null));
        Assert.Equal("1.2.0", AppVersionInfo.FormatDisplayVersion(null, new Version(1, 2)));
    }

    [Theory]
    [InlineData("1.0.0-rc.1+4a2c08b1234567890abcdef1234567890abcdef", "1.0.0-rc.1+4a2c08b")]
    [InlineData("1.0.0-rc.1+ABCDEF0123", "1.0.0-rc.1+ABCDEF0")]
    [InlineData("1.0.0-rc.1+4a2c08b", "1.0.0-rc.1+4a2c08b")]
    [InlineData("1.0.0-rc.1+1234", "1.0.0-rc.1+1234")]
    [InlineData("1.0.0-rc.1+build.20260101", "1.0.0-rc.1+build.20260101")]
    [InlineData("1.0.0-rc.1+   ", "1.0.0-rc.1")]
    [InlineData("1.0.0-rc.1+", "1.0.0-rc.1")]
    [InlineData("1.0.0-rc.1", "1.0.0-rc.1")]
    public void FormatDetailedVersion_ShortensOnlyLongHexMetadata(string informational, string expected)
    {
        Assert.Equal(expected, AppVersionInfo.FormatDetailedVersion(informational, new Version(9, 9, 9, 0)));
    }

    [Fact]
    public void FormatDetailedVersion_FallsBackWhenInvalid()
    {
        Assert.Equal("1.2.3", AppVersionInfo.FormatDetailedVersion(null, new Version(1, 2, 3, 0)));
        Assert.Equal("1.2.3", AppVersionInfo.FormatDetailedVersion("   ", new Version(1, 2, 3, 0)));
        Assert.Equal("1.2.3", AppVersionInfo.FormatDetailedVersion("+4a2c08b", new Version(1, 2, 3, 0)));
        Assert.Equal("0.0.0", AppVersionInfo.FormatDetailedVersion(null, null));
    }

    [Fact]
    public void GetVersion_FromCoreAssembly_MatchesConfiguredVersion()
    {
        var display = AppVersionInfo.GetDisplayVersion(typeof(AppVersionInfo).Assembly);
        var detailed = AppVersionInfo.GetDetailedVersion(typeof(AppVersionInfo).Assembly);

        Assert.Equal("1.0.0-rc.1", display);
        Assert.StartsWith("1.0.0-rc.1", detailed);
    }

    [Fact]
    public void WindowTitleHelper_FormatsTitleWithAndWithoutVersion()
    {
        Assert.Equal(
            "EffectiveLocCounter v1.0.0-rc.1 - 実質的C#コード行数計測 (.NET 10)",
            WindowTitleHelper.FormatMainWindowTitle("1.0.0-rc.1"));
        Assert.Equal(
            "EffectiveLocCounter v1.0.0-rc.1 - 実質的C#コード行数計測 (.NET 10)",
            WindowTitleHelper.FormatMainWindowTitle("  1.0.0-rc.1  "));
        Assert.Equal(
            "EffectiveLocCounter - 実質的C#コード行数計測 (.NET 10)",
            WindowTitleHelper.FormatMainWindowTitle(null));
        Assert.Equal(
            "EffectiveLocCounter - 実質的C#コード行数計測 (.NET 10)",
            WindowTitleHelper.FormatMainWindowTitle("   "));
    }
}
