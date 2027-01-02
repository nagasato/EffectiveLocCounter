using EffectiveLocCounter.WinForms;

namespace EffectiveLocCounter.Tests.WinForms;

public sealed class WindowTitleHelperTests
{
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
