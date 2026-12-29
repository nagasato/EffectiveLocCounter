using EffectiveLocCounter.Core.Models;

namespace EffectiveLocCounter.WinForms;

/// <summary>
/// スキャン完了時のプログレスバー確定値とプレビュー読込不可表示を算出する UI 非依存ヘルパー。
/// </summary>
internal static class ScanDisplayHelper
{
    /// <summary>
    /// スキャン正常完了時の ProgressBar の Maximum と Value を計算する。
    /// 進捗通知が UI スレッドへ未到着のまま完了した場合でも Maximum と Value が発見ファイル数に揃うようにする。
    /// </summary>
    public static (int Maximum, int Value) ComputeCompletedProgress(int discoveredFileCount, int currentMaximum)
    {
        if (discoveredFileCount > 0)
        {
            return (discoveredFileCount, discoveredFileCount);
        }

        return (Math.Max(1, currentMaximum), 0);
    }

    /// <summary>
    /// プレビュー再解析が結果を返さなかった場合のヘッダ表示文言を生成する。
    /// </summary>
    public static string FormatPreviewUnavailableText(
        string relativeFolderPath,
        string fileName,
        FailedFileInfo? failed)
    {
        var displayPath = $"{relativeFolderPath}\\{fileName}";
        return failed is not null && !string.IsNullOrWhiteSpace(failed.Message)
            ? $"プレビュー読込不可: {displayPath} ({failed.Message})"
            : $"プレビュー読込不可: {displayPath}";
    }
}
