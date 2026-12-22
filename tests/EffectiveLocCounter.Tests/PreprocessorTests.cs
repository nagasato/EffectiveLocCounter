using EffectiveLocCounter.Core.Analyzers.CSharp;
using EffectiveLocCounter.Core.Models;

namespace EffectiveLocCounter.Tests;

public sealed class PreprocessorTests
{
    private readonly CSharpLineAnalyzer _analyzer = new();

    private FileAnalysisResult Analyze(string code, AnalysisOptions? options = null)
    {
        var opts = options ?? new AnalysisOptions();
        var result = _analyzer.Analyze("/repo/Cond.cs", "/repo", code, "UTF-8", opts, includeLineDetails: true);
        SourceLineAndBasicTests.AssertInvariants(result, opts);
        return result;
    }

    [Fact]
    public void ThreeWayIfElifElse_AllBranchesAnalyzedWithFullAst()
    {
        var code = """
            public class PlatformHelper
            {
                public string GetTarget()
                {
            #if NET10_0
                    // net10 comment
                    return "net10";
            #elif NET8_0
                    // net8 comment
                    return "net8";
            #else
                    // fallback comment
                    return "other";
            #endif
                }
            }
            """;

        var result = Analyze(code);
        Assert.Equal(4, result.Breakdown.PreprocessorDirectiveLines);
        Assert.Equal(3, result.Breakdown.CommentLines); // 3つのブランチすべてのコメントがAST除外される
        // Logic: class, method, return "net10", return "net8", return "other" = 5
        Assert.Equal(5, result.EffectiveLines);
    }

    [Fact]
    public void NegatedCompoundCondition_AndCrossIfDiFieldOrMerge()
    {
        var code = """
            public class DiagnosticService
            {
                private readonly ILogger _logger;

                public DiagnosticService(ILogger logger)
                {
            #if DEBUG && !TRACE
                    _logger = logger;
            #else
                    Console.WriteLine("release");
            #endif
                }
            }
            """;

        var opts = new AnalysisOptions { ExcludeFieldsAndConstants = false };
        var result = Analyze(code, opts);
        // #if DEBUG && !TRACE のパスで _logger がDI代入されるため、#if外のフィールド行(index=2)もORマージでDiBoilerplateになる
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails![2].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[7].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[9].PrimaryClassification);
    }

    [Fact]
    public void UnreachableIfFalseBlock_SafelyClassifiedByFallback()
    {
        var code = """
            public class Legacy
            {
                public void Run()
                {
            #if false
                    // dead comment
                    var x = 1;
            #endif
                }
            }
            """;

        var result = Analyze(code);
        Assert.Equal(LineClassification.Comment, result.LineDetails![5].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[6].PrimaryClassification);
        Assert.Equal(3, result.EffectiveLines); // class, Run, var x = 1
    }
}
