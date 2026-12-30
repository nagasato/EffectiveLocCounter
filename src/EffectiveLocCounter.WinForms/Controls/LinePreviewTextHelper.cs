namespace EffectiveLocCounter.WinForms.Controls;

/// <summary>
/// <c>LinePreviewListView</c> のコード表示・幅計測で共通利用するタブ展開と概算幅計算ヘルパー。
/// </summary>
internal static class LinePreviewTextHelper
{
    public const int TabWidth = 4;
    public const string TabSpaces = "    ";
    public const int AsciiMin = 0x20;
    public const int AsciiMax = 0x7E;
    public const int AsciiCount = AsciiMax - AsciiMin + 1;

    /// <summary>
    /// タブ文字を 4 スペースへ展開し、実描画と横スクロール幅計測の表示内容を一致させる。
    /// </summary>
    public static string ExpandTabs(string text)
    {
        return text.Replace("\t", TabSpaces, StringComparison.Ordinal);
    }

    /// <summary>
    /// 等幅フォントにおける表示桁数の概算値を返す（タブは 4 桁、U+00FF 超は 2 桁、それ以外は 1 桁）。
    /// </summary>
    public static int EstimateMonospaceColumns(string text)
    {
        var cols = 0;
        foreach (var ch in text)
        {
            if (ch == '\t') cols += TabWidth;
            else if (ch > 0xFF) cols += 2;
            else cols += 1;
        }
        return cols;
    }

    /// <summary>
    /// 文字幅テーブルを使ってピクセル幅を概算する（比例幅フォントの候補抽出用）。
    /// </summary>
    public static int EstimatePixelWidth(string text, ReadOnlySpan<int> asciiWidths, int wideCharWidth)
    {
        var wide = Math.Max(1, wideCharWidth);
        if (asciiWidths.Length < AsciiCount)
        {
            return EstimateMonospaceColumns(text) * Math.Max(1, wide / 2);
        }

        var spaceWidth = Math.Max(1, asciiWidths[0]);
        var tabWidth = TabWidth * spaceWidth;
        var width = 0;
        foreach (var ch in text)
        {
            if (ch == '\t')
            {
                width += tabWidth;
            }
            else if (ch is >= (char)AsciiMin and <= (char)AsciiMax)
            {
                width += Math.Max(1, asciiWidths[ch - AsciiMin]);
            }
            else if (ch > 0xFF)
            {
                width += wide;
            }
            else
            {
                width += spaceWidth;
            }
        }
        return width;
    }
}
