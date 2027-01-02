using EffectiveLocCounter.Core.Models;
using EffectiveLocCounter.Tests.TestSupport;

namespace EffectiveLocCounter.Tests;

public sealed class PreprocessorTests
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
    public void PureDiConstructor_AssignmentOnlyInsideIfBlock_MergesHeaderBracesAndThrowGuard()
    {
        var code = """
            public class DiagnosticService
            {
                private readonly ILogger _logger;

                public DiagnosticService(ILogger logger)
                {
                    ArgumentNullException.ThrowIfNull(logger);
            #if DEBUG
                    _logger = logger;
            #endif
                }
            }
            """;

        var opts = new AnalysisOptions
        {
            ExcludeFieldsAndConstants = false,
            ExcludeSymbolOnlyLines = false
        };
        var result = Analyze(code, opts);

        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails![2].PrimaryClassification);  // _logger field
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[4].PrimaryClassification);   // public DiagnosticService(ILogger logger)
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[5].PrimaryClassification);   // {
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[6].PrimaryClassification);   // ArgumentNullException.ThrowIfNull(logger);
        Assert.Equal(LineClassification.PreprocessorDirective, result.LineDetails[7].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[8].PrimaryClassification);   // _logger = logger;
        Assert.Equal(LineClassification.PreprocessorDirective, result.LineDetails[9].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[10].PrimaryClassification);  // }
    }

    [Fact]
    public void PureDiConstructor_CrossIfMerge_PreservesAttributeIndependenceAndSameLineLogic()
    {
        var code = """
            public class AttributedService
            {
                private readonly IOrderRepository _repo;
                private readonly ILogger _logger;

                [ActivatorUtilitiesConstructor]
                public AttributedService(
                    [FromKeyedServices("primary")]
                    IOrderRepository repo,
                    [FromKeyedServices("log")] ILogger logger)
                {
            #if DEBUG
                    _repo = repo;
                    _logger = logger;
            #endif
                }
            }
            """;

        var attrOff = Analyze(code, new AnalysisOptions
        {
            ExcludeAttributes = false,
            ExcludeFieldsAndConstants = false,
            ExcludeDiBoilerplate = true
        });
        Assert.Equal(0, attrOff.Breakdown.AttributeLines);
        Assert.Equal(LineClassification.DiBoilerplate, attrOff.LineDetails![2].PrimaryClassification); // _repo
        Assert.Equal(LineClassification.DiBoilerplate, attrOff.LineDetails[3].PrimaryClassification);  // _logger
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[5].PrimaryClassification);          // [ActivatorUtilitiesConstructor]
        Assert.Equal(LineClassification.DiBoilerplate, attrOff.LineDetails[6].PrimaryClassification);  // public AttributedService(
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[7].PrimaryClassification);          // [FromKeyedServices("primary")]
        Assert.Equal(LineClassification.DiBoilerplate, attrOff.LineDetails[8].PrimaryClassification);  // IOrderRepository repo,
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[9].PrimaryClassification);          // [FromKeyedServices("log")] ILogger logger)
        Assert.True(attrOff.LineDetails[9].MatchedRules.HasFlag(LineRuleFlags.DiBoilerplate));
        Assert.Equal(LineClassification.DiBoilerplate, attrOff.LineDetails[12].PrimaryClassification); // _repo = repo;
        Assert.Equal(LineClassification.DiBoilerplate, attrOff.LineDetails[13].PrimaryClassification); // _logger = logger;

        var attrOn = Analyze(code, new AnalysisOptions
        {
            ExcludeAttributes = true,
            ExcludeFieldsAndConstants = false,
            ExcludeDiBoilerplate = true
        });
        Assert.Equal(LineClassification.Attribute, attrOn.LineDetails![5].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, attrOn.LineDetails[6].PrimaryClassification);
        Assert.Equal(LineClassification.Attribute, attrOn.LineDetails[7].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, attrOn.LineDetails[8].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, attrOn.LineDetails[9].PrimaryClassification);
        Assert.Equal(1, attrOn.EffectiveLines); // class AttributedService のみ
    }

    [Fact]
    public void PureDiConstructor_SameLineWithNonDiMember_DoesNotOverwriteLineClassification()
    {
        var code = """
            public class InlineHeaderService
            {
                private readonly ILogger _logger;
                private readonly int _id = Compute(); public InlineHeaderService(ILogger logger)
                {
            #if DEBUG
                    _logger = logger;
            #endif
                }
            }
            """;

        var opts = new AnalysisOptions { ExcludeFieldsAndConstants = false };
        var result = Analyze(code, opts);

        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails![2].PrimaryClassification);
        // 同一行に非DIの初期化付きフィールド _id が同居しているため、トークン単位マージでも Logic を維持
        Assert.Equal(LineClassification.Logic, result.LineDetails[3].PrimaryClassification);
        Assert.True(result.LineDetails[3].MatchedRules.HasFlag(LineRuleFlags.DiBoilerplate));
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[6].PrimaryClassification);
    }

    [Fact]
    public void ConstructorWithNonDiLogicInAnyBranch_IsNotTreatedAsPureDi_BothDirections()
    {
        // 方向1: #if 側が DI、#else（プライマリ）側が非DIロジック
        var codeElseLogic = """
            public class ServiceA
            {
                private readonly ILogger _logger;

                public ServiceA(ILogger logger)
                {
            #if DEBUG
                    _logger = logger;
            #else
                    Console.WriteLine("release");
            #endif
                }
            }
            """;

        var opts = new AnalysisOptions
        {
            ExcludeFieldsAndConstants = false,
            ExcludeSymbolOnlyLines = false
        };
        var resA = Analyze(codeElseLogic, opts);
        Assert.Equal(LineClassification.DiBoilerplate, resA.LineDetails![2].PrimaryClassification); // _logger field
        Assert.Equal(LineClassification.Logic, resA.LineDetails[4].PrimaryClassification);          // ctor header preserved
        Assert.Equal(LineClassification.Logic, resA.LineDetails[5].PrimaryClassification);          // {
        Assert.Equal(LineClassification.DiBoilerplate, resA.LineDetails[7].PrimaryClassification);  // _logger = logger;
        Assert.Equal(LineClassification.Logic, resA.LineDetails[9].PrimaryClassification);          // Console.WriteLine
        Assert.Equal(LineClassification.Logic, resA.LineDetails[11].PrimaryClassification);         // }

        // 方向2: #if 側が非DIロジック、#else（プライマリ）側が DI
        var codeIfLogic = """
            public class ServiceB
            {
                private readonly ILogger _logger;

                public ServiceB(ILogger logger)
                {
            #if DEBUG
                    Console.WriteLine("debug");
            #else
                    _logger = logger;
            #endif
                }
            }
            """;

        var resB = Analyze(codeIfLogic, opts);
        Assert.Equal(LineClassification.DiBoilerplate, resB.LineDetails![2].PrimaryClassification); // _logger field
        Assert.Equal(LineClassification.Logic, resB.LineDetails[4].PrimaryClassification);          // ctor header preserved
        Assert.Equal(LineClassification.Logic, resB.LineDetails[5].PrimaryClassification);          // {
        Assert.Equal(LineClassification.Logic, resB.LineDetails[7].PrimaryClassification);          // Console.WriteLine
        Assert.Equal(LineClassification.DiBoilerplate, resB.LineDetails[9].PrimaryClassification);  // _logger = logger;
        Assert.Equal(LineClassification.Logic, resB.LineDetails[11].PrimaryClassification);         // }
    }

    [Fact]
    public void ConstructorWithNonDiInitializerOrUnwiredParam_IsNotTreatedAsPureDi()
    {
        var codeNonDiInit = """
            public class ChildService : BaseService
            {
                private readonly ILogger _logger;

                public ChildService(ILogger logger)
            #if DEBUG
                    : base(logger)
            #else
                    : base("release")
            #endif
                {
            #if DEBUG
                    _logger = logger;
            #endif
                }
            }
            """;

        var resInit = Analyze(codeNonDiInit, new AnalysisOptions { ExcludeFieldsAndConstants = false });
        Assert.Equal(LineClassification.DiBoilerplate, resInit.LineDetails![2].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, resInit.LineDetails[4].PrimaryClassification); // 非DI : base("release") のため Logic 維持

        var codeUnwired = """
            public class UnwiredParamService
            {
                private readonly ILogger _logger;

                public UnwiredParamService(ILogger logger, IOrderRepository unused)
                {
            #if DEBUG
                    _logger = logger;
            #endif
                }
            }
            """;

        var resUnwired = Analyze(codeUnwired, new AnalysisOptions { ExcludeFieldsAndConstants = false });
        Assert.Equal(LineClassification.DiBoilerplate, resUnwired.LineDetails![2].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, resUnwired.LineDetails[4].PrimaryClassification); // unused 未配線のため Logic 維持
    }

    [Fact]
    public void PureDiConstructor_SplitAcrossIfElifAndConditionalBaseInitializer_MergesHeader()
    {
        var codeSplit = """
            public class SplitDiService
            {
                private readonly IFooService _foo;
                private readonly IBarService _bar;

                public SplitDiService(IFooService foo, IBarService bar)
                {
            #if FOO
                    _foo = foo;
            #elif BAR
                    _bar = bar;
            #endif
                }
            }
            """;

        var resSplit = Analyze(codeSplit, new AnalysisOptions { ExcludeFieldsAndConstants = false });
        Assert.Equal(LineClassification.DiBoilerplate, resSplit.LineDetails![2].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, resSplit.LineDetails[3].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, resSplit.LineDetails[5].PrimaryClassification); // ctor header
        Assert.Equal(LineClassification.DiBoilerplate, resSplit.LineDetails[8].PrimaryClassification); // _foo = foo;
        Assert.Equal(LineClassification.DiBoilerplate, resSplit.LineDetails[10].PrimaryClassification); // _bar = bar;
        Assert.Equal(1, resSplit.EffectiveLines); // class のみ

        var codeInit = """
            public class ConditionalBaseService : BaseService
            {
                private readonly IOrderRepository _repo;

                public ConditionalBaseService(ILogger logger, IOrderRepository repo)
            #if DEBUG
                    : base(logger)
            #endif
                {
                    _repo = repo;
                }
            }
            """;

        var resInit = Analyze(codeInit, new AnalysisOptions { ExcludeFieldsAndConstants = false });
        Assert.Equal(LineClassification.DiBoilerplate, resInit.LineDetails![2].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, resInit.LineDetails[4].PrimaryClassification); // ctor header
        Assert.Equal(LineClassification.DiBoilerplate, resInit.LineDetails[6].PrimaryClassification); // : base(logger)
        Assert.Equal(LineClassification.DiBoilerplate, resInit.LineDetails[9].PrimaryClassification); // _repo = repo;
        Assert.Equal(1, resInit.EffectiveLines); // class のみ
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
    public void NestedIfWithElif_CombinedWithPureDiConstructorMerge()
    {
        var code = """
            #if OUTER
            public class NestedDiService
            {
                private readonly ILogger _logger;

                public NestedDiService(ILogger logger)
                {
            #if INNER_A
                    // no-op branch
            #elif INNER_B
                    _logger = logger;
            #endif
                }
            }
            #endif
            """;

        var result = Analyze(code, new AnalysisOptions { ExcludeFieldsAndConstants = false });
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails![3].PrimaryClassification);  // _logger
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[5].PrimaryClassification);   // public NestedDiService(ILogger logger)
        Assert.Equal(LineClassification.Comment, result.LineDetails[8].PrimaryClassification);         // // no-op branch
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[10].PrimaryClassification);  // _logger = logger;
        Assert.Equal(1, result.EffectiveLines); // class NestedDiService のみ
    }

    [Fact]
    public void ExpressionBodiedConstructor_WithConditionalNonDiInitializer_KeepsArrowWiringAsDiBoilerplate()
    {
        var code = """
            public class ArrowService : BaseService
            {
                private readonly ILogger _logger;

                public ArrowService(ILogger logger)
            #if DEBUG
                    : base("debug")
            #endif
                    => _logger = logger;
            }
            """;

        var result = Analyze(code, new AnalysisOptions { ExcludeFieldsAndConstants = false });
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails![2].PrimaryClassification); // _logger
        Assert.Equal(LineClassification.Logic, result.LineDetails[4].PrimaryClassification);          // public ArrowService(ILogger logger)
        Assert.Equal(LineClassification.Logic, result.LineDetails[6].PrimaryClassification);          // : base("debug")
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[8].PrimaryClassification);  // => _logger = logger;
    }

    [Fact]
    public void ConstructorWithBranchesExceedingPassLimit_DoesNotMergeUnverifiedHeaderAsPureDi()
    {
        var code = """
            public class ManyBranchService
            {
                private readonly ILogger _logger;

                public ManyBranchService(ILogger logger)
                {
            #if B1
                    _logger = logger;
            #elif B2
                    _logger = logger;
            #elif B3
                    _logger = logger;
            #elif B4
                    _logger = logger;
            #elif B5
                    _logger = logger;
            #elif B6
                    _logger = logger;
            #elif B7
                    _logger = logger;
            #elif B8
                    _logger = logger;
            #elif B9
                    Console.WriteLine("non-di");
            #endif
                }
            }
            """;

        var opts = new AnalysisOptions
        {
            ExcludeFieldsAndConstants = false,
            ExcludeSymbolOnlyLines = false
        };
        var result = Analyze(code, opts);
        // 8パス上限で B9 が未確認のまま残るため、ヘッダ・波括弧は純粋DIとして誤除外されない
        Assert.Equal(LineClassification.Logic, result.LineDetails![4].PrimaryClassification); // public ManyBranchService(ILogger logger)
        Assert.Equal(LineClassification.Logic, result.LineDetails[5].PrimaryClassification);  // {
        Assert.Equal(LineClassification.Logic, result.LineDetails[23].PrimaryClassification); // Console.WriteLine("non-di");
        Assert.Equal(LineClassification.Logic, result.LineDetails[25].PrimaryClassification); // }
    }

    [Fact]
    public void SharedBodyBetweenConstructorAndMethod_DoesNotLeakConstructorSpansIntoMethod()
    {
        var code = """
            public class SharedBodyService
            {
                private readonly ILogger _log;
            #if X
                public SharedBodyService(ILogger log)
            #else
                public void Init(ILogger log)
            #endif
                {
                    ArgumentNullException.ThrowIfNull(log);
            #if X && W
                    _log = log;
            #endif
                }
            }
            """;

        var result = Analyze(code, new AnalysisOptions { ExcludeFieldsAndConstants = false });
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails![2].PrimaryClassification); // _log
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[4].PrimaryClassification);  // public SharedBodyService(ILogger log)
        Assert.Equal(LineClassification.Logic, result.LineDetails[6].PrimaryClassification);          // public void Init(ILogger log)
        // プライマリ射影ではメソッド本体に属するガードのため、コンストラクタ用Spanが漏れて除外されない
        Assert.Equal(LineClassification.Logic, result.LineDetails[9].PrimaryClassification);          // ArgumentNullException.ThrowIfNull(log);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[11].PrimaryClassification); // _log = log;
    }

    [Fact]
    public void ConditionalConstructorHeadersSharingBodyWithIndependentAssign_MergesBothHeaders()
    {
        var code = """
            public class SplitHeaderService
            {
                private readonly ILogger _logger;
            #if HEADER && !ASSIGN
                public SplitHeaderService(ILogger logger)
            #else
                internal SplitHeaderService(ILogger logger)
            #endif
                {
            #if ASSIGN
                    _logger = logger;
            #endif
                }
            }
            """;

        var result = Analyze(code, new AnalysisOptions { ExcludeFieldsAndConstants = false });
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails![2].PrimaryClassification);  // _logger
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[4].PrimaryClassification);   // public SplitHeaderService(ILogger logger)
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[6].PrimaryClassification);   // internal SplitHeaderService(ILogger logger)
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[10].PrimaryClassification);  // _logger = logger;
        Assert.Equal(1, result.EffectiveLines); // class のみ
    }

    [Fact]
    public void ConditionalUnusedDiParameter_ClearsPrimaryPureDiStructure()
    {
        var code = """
            public class ConditionalUnusedParamService
            {
                private readonly ILogger _logger;

                public ConditionalUnusedParamService(
                    ILogger logger
            #if DEBUG
                    , IOrderRepository unused
            #endif
                )
                {
                    _logger = logger;
                }
            }
            """;

        var opts = new AnalysisOptions
        {
            ExcludeFieldsAndConstants = false,
            ExcludeSymbolOnlyLines = false
        };
        var result = Analyze(code, opts);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails![2].PrimaryClassification); // _logger
        // DEBUG 側に未配線パラメータ unused があるため、プライマリで純粋DI扱いだったヘッダ・括弧・波括弧が解除される
        Assert.Equal(LineClassification.Logic, result.LineDetails[4].PrimaryClassification);          // public ConditionalUnusedParamService(
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[5].PrimaryClassification);  // ILogger logger
        Assert.Equal(LineClassification.Logic, result.LineDetails[7].PrimaryClassification);          // , IOrderRepository unused
        Assert.Equal(LineClassification.Logic, result.LineDetails[9].PrimaryClassification);          // )
        Assert.Equal(LineClassification.Logic, result.LineDetails[10].PrimaryClassification);         // {
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[11].PrimaryClassification); // _logger = logger;
        Assert.Equal(LineClassification.Logic, result.LineDetails[12].PrimaryClassification);         // }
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
