namespace EffectiveLocCounter.WinForms;

/// <summary>
/// メインウィンドウのタイトル文字列を整形する UI 非依存ヘルパー。
/// </summary>
internal static class WindowTitleHelper
{
    public const string AppName = "EffectiveLocCounter";
    public const string AppSubtitle = "実質的C#コード行数計測 (.NET 10)";

    public static string FormatMainWindowTitle(string? displayVersion)
    {
        if (string.IsNullOrWhiteSpace(displayVersion))
        {
            return $"{AppName} - {AppSubtitle}";
        }

        return $"{AppName} v{displayVersion.Trim()} - {AppSubtitle}";
    }
}
