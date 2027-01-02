using EffectiveLocCounter.Core.Analyzers.CSharp;
using EffectiveLocCounter.Core.Models;

namespace EffectiveLocCounter.Tests.TestSupport;

/// <summary>
/// C# 行解析テスト共通の実行・不変条件検証ヘルパー。
/// </summary>
internal static class CSharpAnalyzerTestHelper
{
    private static readonly CSharpLineAnalyzer Analyzer = new();

    public static FileAnalysisResult Analyze(
        string code,
        AnalysisOptions? options = null,
        string fileName = "Sample.cs",
        bool includeLineDetails = true)
    {
        var opts = options ?? new AnalysisOptions();
        var result = Analyzer.Analyze($"/repo/{fileName}", "/repo", code, "UTF-8", opts, includeLineDetails);
        AssertInvariants(result, opts);
        return result;
    }

    public static void AssertInvariants(FileAnalysisResult result, AnalysisOptions options)
    {
        Assert.Equal(result.TotalLines, result.EffectiveLines + result.Breakdown.TotalExcluded);
        Assert.Equal(result.EffectiveLines, result.Breakdown.LogicLines + result.Breakdown.SqlRepresentativeLines);

        if (result.LineDetails is not null)
        {
            Assert.Equal(result.TotalLines, result.LineDetails.Count);
            Assert.Equal(result.EffectiveLines, result.LineDetails.Count(l => l.IsCounted));
        }

        if (!options.ExcludeBlankLines) Assert.Equal(0, result.Breakdown.BlankLines);
        if (!options.ExcludeComments) Assert.Equal(0, result.Breakdown.CommentLines);
        if (!options.ExcludeSymbolOnlyLines) Assert.Equal(0, result.Breakdown.SymbolOnlyLines);
        if (!options.ExcludeUsingDirectives) Assert.Equal(0, result.Breakdown.UsingDirectiveLines);
        if (!options.ExcludePreprocessorDirectives) Assert.Equal(0, result.Breakdown.PreprocessorDirectiveLines);
        if (!options.CompressMultiLineSqlToOneLine)
        {
            Assert.Equal(0, result.Breakdown.SqlRepresentativeLines);
            Assert.Equal(0, result.Breakdown.SqlCompressedLines);
        }
    }
}
