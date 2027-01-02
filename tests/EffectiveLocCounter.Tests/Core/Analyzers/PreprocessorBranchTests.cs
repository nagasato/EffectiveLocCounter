using EffectiveLocCounter.Core.Models;
using EffectiveLocCounter.Tests.TestSupport;

namespace EffectiveLocCounter.Tests.Core.Analyzers;

public sealed class PreprocessorBranchTests
{
    private static FileAnalysisResult Analyze(string code, AnalysisOptions? options = null)
        => CSharpAnalyzerTestHelper.Analyze(code, options, "Cond.cs");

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
    public void NegatedCompoundCondition_BothBranchesAnalyzedWithFullAst()
    {
        var code = """
            public class ConditionalService
            {
            #if DEBUG && !TRACE
                // debug comment
                public string DebugName { get; set; }
                public int GetDebug() => 1;
            #else
                // release comment
                public string ReleaseName { get; set; }
                public int GetRelease() => 2;
            #endif
            }
            """;

        var result = Analyze(code);
        Assert.Equal(3, result.Breakdown.PreprocessorDirectiveLines);
        Assert.Equal(2, result.Breakdown.CommentLines);
        Assert.Equal(2, result.Breakdown.AutoPropertyLines);
        Assert.Equal(LineClassification.Comment, result.LineDetails![3].PrimaryClassification);
        Assert.Equal(LineClassification.AutoProperty, result.LineDetails[4].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[5].PrimaryClassification);
        Assert.Equal(LineClassification.Comment, result.LineDetails[7].PrimaryClassification);
        Assert.Equal(LineClassification.AutoProperty, result.LineDetails[8].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[9].PrimaryClassification);
        Assert.Equal(3, result.EffectiveLines); // class + GetDebug + GetRelease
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

    [Fact]
    public void NestedIfWithElifAndElse_AllBranchesAnalyzedWithFullAst()
    {
        var code = """
            public class PlatformConfig
            {
            #if OUTER
                #if INNER_A
                    public string Name { get; set; }
                    public int GetA() => 1;
                #elif INNER_B
                    public string Value { get; init; }
                    public int GetB() => 2;
                #else
                    public string Fallback { get; set; }
                    public int GetFallback() => 3;
                #endif
            #endif
            }
            """;

        var result = Analyze(code);
        // いずれのネスト分岐も ParseTokens フォールバックではなく完全ASTを通るため AutoProperty として除外される
        Assert.Equal(LineClassification.AutoProperty, result.LineDetails![4].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[5].PrimaryClassification);
        Assert.Equal(LineClassification.AutoProperty, result.LineDetails[7].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[8].PrimaryClassification);
        Assert.Equal(LineClassification.AutoProperty, result.LineDetails[10].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[11].PrimaryClassification);
        Assert.Equal(4, result.EffectiveLines); // class + GetA + GetB + GetFallback
    }

    [Fact]
    public void NestedElifInsideNegatedParentAndCompoundConditions_AnalyzedWithFullAst()
    {
        // 親が #if !DEBUG の #else 内（DEBUG が必須）にあるネスト #if / #elif
        var codeNegatedParent = """
            public class NegatedParentSample
            {
            #if !DEBUG
                public string ReleaseProp { get; set; }
            #else
                #if INNER_A
                    public string DebugA { get; set; }
                #elif INNER_B
                    public string DebugB { get; init; }
                #endif
            #endif
            }
            """;

        var resNeg = Analyze(codeNegatedParent);
        Assert.Equal(LineClassification.AutoProperty, resNeg.LineDetails![3].PrimaryClassification);
        Assert.Equal(LineClassification.AutoProperty, resNeg.LineDetails[6].PrimaryClassification);
        Assert.Equal(LineClassification.AutoProperty, resNeg.LineDetails[8].PrimaryClassification);
        Assert.Equal(1, resNeg.EffectiveLines); // class のみ

        // 複合親条件 (OUTER_A && !OUTER_B) かつ #elif に論理和 (INNER_A || INNER_B) を含むネスト分岐
        var codeCompound = """
            public class CompoundConditionSample
            {
            #if OUTER_A && !OUTER_B
                #if INNER_A
                    public string PropA { get; set; }
                #elif INNER_A || INNER_B
                    public string PropB { get; init; }
                #endif
            #endif
            }
            """;

        var resCompound = Analyze(codeCompound);
        Assert.Equal(LineClassification.AutoProperty, resCompound.LineDetails![4].PrimaryClassification);
        Assert.Equal(LineClassification.AutoProperty, resCompound.LineDetails[6].PrimaryClassification);
        Assert.Equal(1, resCompound.EffectiveLines); // class のみ
    }

    [Fact]
    public void SourceUndefAndDefine_ReflectedInConditionSolver()
    {
        var code = """
            #undef B
            public class UndefSample
            {
            #if (A || B) && !C
                public string Value { get; set; }
            #endif
            }
            """;

        var result = Analyze(code);
        Assert.Equal(LineClassification.AutoProperty, result.LineDetails![4].PrimaryClassification);
        Assert.Equal(1, result.EffectiveLines); // class のみ
    }

    [Fact]
    public void SharedSymbolAcrossMoreThanEightBlocks_PrioritizedWithinPassBudget()
    {
        var code = """
            public class SharedSymbolSample
            {
            #if COMMON || S1
                public string P1 { get; set; }
            #endif
            #if COMMON || S2
                public string P2 { get; set; }
            #endif
            #if COMMON || S3
                public string P3 { get; set; }
            #endif
            #if COMMON || S4
                public string P4 { get; set; }
            #endif
            #if COMMON || S5
                public string P5 { get; set; }
            #endif
            #if COMMON || S6
                public string P6 { get; set; }
            #endif
            #if COMMON || S7
                public string P7 { get; set; }
            #endif
            #if COMMON || S8
                public string P8 { get; set; }
            #endif
            #if S9 || COMMON
                public string P9 { get; set; }
            #endif
            }
            """;

        var result = Analyze(code);
        Assert.Equal(9, result.Breakdown.AutoPropertyLines);
        Assert.Equal(1, result.EffectiveLines); // class のみ
    }

    [Fact]
    public void ManyVariableConditionSatisfiedBySingleSymbol_NotTruncatedBySearchBudget()
    {
        var code = """
            public class WideConditionSample
            {
            #if (A != B) && (!C || D) && (!E || F) && (!G || H) && (!I || J) && (!K || L)
                public string Prop { get; set; }
            #endif
            }
            """;

        var result = Analyze(code);
        Assert.Equal(LineClassification.AutoProperty, result.LineDetails![3].PrimaryClassification);
        Assert.Equal(1, result.EffectiveLines); // class のみ
    }

    [Fact]
    public void ConditionalDefineInsideIfBlock_StillCollectsFollowingUnresolvedSection()
    {
        var code = """
            #if DEBUG
            #define LOCAL
            public class ConditionalDefineSample
            {
                public string Name { get; set; }
            }
            #endif
            """;

        var result = Analyze(code);
        Assert.Equal(LineClassification.AutoProperty, result.LineDetails![4].PrimaryClassification);
        Assert.Equal(1, result.EffectiveLines); // class のみ
    }

    [Fact]
    public void LargeElifChain_SkipsExpensiveRankingAndResolvesFirstEightBranchesWithAst()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("public class LargeChain");
        sb.AppendLine("{");
        for (var i = 1; i <= 120; i++)
        {
            sb.AppendLine(i == 1 ? $"#if SYM_{i}" : $"#elif SYM_{i}");
            sb.AppendLine($"    public string P{i} {{ get; set; }}");
        }
        sb.AppendLine("#else");
        sb.AppendLine("    public string Fallback { get; set; }");
        sb.AppendLine("#endif");
        sb.AppendLine("}");

        var result = Analyze(sb.ToString());
        // プライマリ（#else）＋先頭8ブランチの自動プロパティが完全ASTで除外される
        Assert.Equal(9, result.Breakdown.AutoPropertyLines);
    }
}
