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
    public const int Latin1PrintableMin = 0xA0;
    public const int Latin1Max = 0xFF;
    public const int CachedCharCount = Latin1Max - AsciiMin + 1;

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
    /// 文字幅テーブル（ASCII または U+0020..U+00FF）を使ってピクセル幅を概算する（比例幅フォントの候補抽出用）。
    /// </summary>
    public static int EstimatePixelWidth(string text, ReadOnlySpan<int> charWidths, int wideCharWidth)
    {
        var wide = Math.Max(1, wideCharWidth);
        if (charWidths.Length < AsciiCount)
        {
            return EstimateMonospaceColumns(text) * Math.Max(1, wide / 2);
        }

        var hasLatin1Table = charWidths.Length >= CachedCharCount;
        var spaceWidth = Math.Max(1, charWidths[0]);
        var tabWidth = TabWidth * spaceWidth;
        var maxAsciiWidth = spaceWidth;
        if (!hasLatin1Table)
        {
            for (var i = 0; i < AsciiCount; i++)
            {
                if (charWidths[i] > maxAsciiWidth)
                {
                    maxAsciiWidth = charWidths[i];
                }
            }
        }

        var width = 0;
        foreach (var ch in text)
        {
            if (ch == '\t')
            {
                width += tabWidth;
            }
            else if (ch is >= (char)AsciiMin and <= (char)AsciiMax)
            {
                width += Math.Max(1, charWidths[ch - AsciiMin]);
            }
            else if (ch is > (char)AsciiMax and <= (char)Latin1Max)
            {
                width += hasLatin1Table ? Math.Max(1, charWidths[ch - AsciiMin]) : maxAsciiWidth;
            }
            else if (ch > (char)Latin1Max)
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
