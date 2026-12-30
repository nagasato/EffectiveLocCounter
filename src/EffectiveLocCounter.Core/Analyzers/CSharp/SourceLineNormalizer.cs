using Microsoft.CodeAnalysis.Text;

namespace EffectiveLocCounter.Core.Analyzers.CSharp;

internal readonly record struct NormalizedSourceLine(
    int LineNumber,
    TextSpan Span,
    string Text);

/// <summary>
/// Roslyn SourceText.Lines の終端改行ダミー行（+1行バグ）および0バイト空ファイルを正規化する。
/// </summary>
internal static class SourceLineNormalizer
{
    public static int CountNormalizedLines(SourceText sourceText, string content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return 0;
        }

        var lines = sourceText.Lines;
        var effectiveCount = lines.Count;

        // 最終 TextLine が「直前行の改行コード終端による長さ0のダミー行」であれば除外する
        if (effectiveCount > 0)
        {
            var lastLine = lines[effectiveCount - 1];
            if (lastLine.Span.Length == 0 && lastLine.Start == sourceText.Length)
            {
                effectiveCount--;
            }
        }

        return effectiveCount;
    }

    public static NormalizedSourceLine[] Normalize(SourceText sourceText, string content)
    {
        var effectiveCount = CountNormalizedLines(sourceText, content);
        if (effectiveCount == 0)
        {
            return [];
        }

        var lines = sourceText.Lines;
        var result = new NormalizedSourceLine[effectiveCount];
        for (var i = 0; i < effectiveCount; i++)
        {
            var textLine = lines[i];
            result[i] = new NormalizedSourceLine(
                LineNumber: i + 1,
                Span: textLine.Span,
                Text: textLine.ToString());
        }

        return result;
    }
}
