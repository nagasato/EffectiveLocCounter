using EffectiveLocCounter.Core.Models;
using EffectiveLocCounter.Tests.TestSupport;

namespace EffectiveLocCounter.Tests.Core.Analyzers;

public sealed class PreprocessorDiMergeTests
{
    private static FileAnalysisResult Analyze(string code, AnalysisOptions? options = null)
        => CSharpAnalyzerTestHelper.Analyze(code, options, "Service.cs");

    [Fact]
    public void ExcludeAttributesFalse_CrossIfDiFieldOrMerge_DoesNotCollateralExcludeFieldAttributes()
    {
        var code = """
            public class DiagnosticService
            {
                [Inject]
                private readonly ILogger _logger;
                [Inject] private readonly IOrderRepository _repo;

                public DiagnosticService(ILogger logger, IOrderRepository repo)
                {
            #if DEBUG && !TRACE
                    _logger = logger;
                    _repo = repo;
            #else
                    Console.WriteLine("release");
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
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails![2].PrimaryClassification);         // [Inject]
        Assert.Equal(LineClassification.DiBoilerplate, attrOff.LineDetails[3].PrimaryClassification);  // _logger
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[4].PrimaryClassification);          // [Inject] _repo
        Assert.Equal(LineClassification.DiBoilerplate, attrOff.LineDetails[9].PrimaryClassification);  // _logger = logger;
        Assert.Equal(LineClassification.DiBoilerplate, attrOff.LineDetails[10].PrimaryClassification); // _repo = repo;
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[12].PrimaryClassification);         // Console.WriteLine

        var attrOn = Analyze(code, new AnalysisOptions
        {
            ExcludeAttributes = true,
            ExcludeFieldsAndConstants = false,
            ExcludeDiBoilerplate = true
        });
        Assert.Equal(LineClassification.Attribute, attrOn.LineDetails![2].PrimaryClassification);      // [Inject]
        Assert.Equal(LineClassification.DiBoilerplate, attrOn.LineDetails[3].PrimaryClassification);   // _logger
        Assert.Equal(LineClassification.DiBoilerplate, attrOn.LineDetails[4].PrimaryClassification);   // [Inject] _repo
    }

    [Fact]
    public void CrossIfSameLineMultipleDiFields_MergesTokenExclusionsAcrossBranches()
    {
        // 同一行の2つの readonly フィールドが別々の #if FOO / #elif BAR で配線され、#else では配線されないケース
        var code = """
            public class MultiBranchService
            {
                private readonly IFooService _foo; private readonly IBarService _bar;
                [Inject] private readonly IFooService _attrFoo; private readonly IBarService _attrBar;
                private readonly IFooService _wired; private readonly int _unwired;

                public MultiBranchService(IFooService foo, IBarService bar)
                {
            #if FOO
                    _foo = foo;
                    _attrFoo = foo;
                    _wired = foo;
            #elif BAR
                    _bar = bar;
                    _attrBar = bar;
            #else
                    Console.WriteLine("none");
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
        // _foo (FOO) + _bar (BAR) の両方がトークン単位マージされ、行全体が DiBoilerplate として除外される
        Assert.Equal(LineClassification.DiBoilerplate, attrOff.LineDetails![2].PrimaryClassification);
        // [Inject] は ExcludeAttributes = false のため未除外のまま残り、Logic として保護される
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[3].PrimaryClassification);
        Assert.True(attrOff.LineDetails[3].MatchedRules.HasFlag(LineRuleFlags.DiBoilerplate));
        // _unwired はどのブランチでもDI配線されないため Logic として保護される
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[4].PrimaryClassification);
        Assert.True(attrOff.LineDetails[4].MatchedRules.HasFlag(LineRuleFlags.DiBoilerplate));

        var attrOn = Analyze(code, new AnalysisOptions
        {
            ExcludeAttributes = true,
            ExcludeFieldsAndConstants = false,
            ExcludeDiBoilerplate = true
        });
        // ExcludeAttributes = true では [Inject] + _attrFoo (FOO) + _attrBar (BAR) の全トークンが除外され DiBoilerplate
        Assert.Equal(LineClassification.DiBoilerplate, attrOn.LineDetails![2].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, attrOn.LineDetails[3].PrimaryClassification);
        Assert.True(attrOn.LineDetails[3].MatchedRules.HasFlag(LineRuleFlags.Attribute));
        Assert.True(attrOn.LineDetails[3].MatchedRules.HasFlag(LineRuleFlags.DiBoilerplate));
        // 非DIフィールド同居行は依然 Logic 保護
        Assert.Equal(LineClassification.Logic, attrOn.LineDetails[4].PrimaryClassification);
    }

    [Fact]
    public void NestedIfBranchDiFields_MergesTokenExclusionsIntoSecondaryResolvingProjection()
    {
        // #if A 内で宣言された readonly フィールドが {A} パスで先に Logic 解決され、
        // 後続の {A, B} パス（ネストした #if B）で DI 配線が検出されるケース
        var code = """
            public class NestedBranchService
            {
            #if A
                private readonly IFooService _foo;
                [Inject] private readonly IBarService _bar;
                private readonly IBazService _baz; private readonly int _unwired;
            #endif

                public NestedBranchService(IFooService foo, IBarService bar, IBazService baz)
                {
            #if A
            #if B
                    _foo = foo;
                    _bar = bar;
                    _baz = baz;
            #endif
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
        // {A} で解決された #if A 内フィールドが {A, B} の DI 判定をマージして DiBoilerplate に再分類される
        Assert.Equal(LineClassification.DiBoilerplate, attrOff.LineDetails![3].PrimaryClassification);
        // inline [Inject] は ExcludeAttributes = false のため Logic のまま保護される
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[4].PrimaryClassification);
        Assert.True(attrOff.LineDetails[4].MatchedRules.HasFlag(LineRuleFlags.DiBoilerplate));
        // 同一行に非DIフィールド _unwired が同居するため Logic 保護される
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[5].PrimaryClassification);
        Assert.True(attrOff.LineDetails[5].MatchedRules.HasFlag(LineRuleFlags.DiBoilerplate));

        var attrOn = Analyze(code, new AnalysisOptions
        {
            ExcludeAttributes = true,
            ExcludeFieldsAndConstants = false,
            ExcludeDiBoilerplate = true
        });
        Assert.Equal(LineClassification.DiBoilerplate, attrOn.LineDetails![3].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, attrOn.LineDetails[4].PrimaryClassification);
        Assert.True(attrOn.LineDetails[4].MatchedRules.HasFlag(LineRuleFlags.Attribute));
        Assert.True(attrOn.LineDetails[4].MatchedRules.HasFlag(LineRuleFlags.DiBoilerplate));
        Assert.Equal(LineClassification.Logic, attrOn.LineDetails[5].PrimaryClassification);
    }

    [Fact]
    public void CrossIfSharedSpanBetweenFieldAndAttribute_DoesNotExcludeDestinationAttribute()
    {
        // #if/#else により同一位置のトークン "Inject" が一方のパスではDI配線された readonly フィールド名、
        // もう一方のパスでは属性名 [Inject] として解釈されるケース
        var code = """
            public class SharedTokenService
            {
            #if AS_FIELD
                private readonly IOrderRepository
            #else
                [
            #endif
                Inject
            #if AS_FIELD
                ;
            #else
                ]
                public void Run() { }
            #endif

                public SharedTokenService(IOrderRepository repo)
                {
            #if AS_FIELD
                    Inject = repo;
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
        // プライマリ射影では AttributeListSyntax 配下のため、DIマージで道連れ除外されず Logic を維持
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails![7].PrimaryClassification);
        Assert.False(attrOff.LineDetails[7].MatchedRules.HasFlag(LineRuleFlags.DiBoilerplate));
        Assert.Equal(LineClassification.DiBoilerplate, attrOff.LineDetails[3].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, attrOff.LineDetails[18].PrimaryClassification);

        var attrOn = Analyze(code, new AnalysisOptions
        {
            ExcludeAttributes = true,
            ExcludeFieldsAndConstants = false,
            ExcludeDiBoilerplate = true
        });
        // ExcludeAttributes = true では属性として除外され、DiBoilerplate には誤分類されない
        Assert.Equal(LineClassification.Attribute, attrOn.LineDetails![7].PrimaryClassification);
        Assert.False(attrOn.LineDetails[7].MatchedRules.HasFlag(LineRuleFlags.DiBoilerplate));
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
}
