using EffectiveLocCounter.Core.Models;
using EffectiveLocCounter.Tests.TestSupport;

namespace EffectiveLocCounter.Tests;

public sealed class DiDetectionTests
{
    private static FileAnalysisResult Analyze(string code, AnalysisOptions? options = null)
        => CSharpAnalyzerTestHelper.Analyze(code, options, "Service.cs");

    [Fact]
    public void TraditionalConstructorInjection_ExcludesFieldsCtorThrowGuardsAndClosingParen()
    {
        var code = """
            public class OrderService
            {
                private readonly IOrderRepository _repo;
                private readonly Microsoft.Extensions.Logging.ILogger<OrderService>? _logger;
                private readonly IEnumerable<INotificationHandler> _handlers;

                public OrderService(
                    IOrderRepository repo,
                    Microsoft.Extensions.Logging.ILogger<OrderService>? logger,
                    IEnumerable<INotificationHandler> handlers
                )
                {
                    ArgumentNullException.ThrowIfNull(repo);
                    _repo = repo;
                    _logger = logger ?? throw new ArgumentNullException(nameof(logger));
                    _handlers = handlers;
                }

                public void Execute() => _repo.Save();
            }
            """;

        // excludeSymbolOnlyLines = false でもDIコンストラクタの閉じ ')' はDiBoilerplateとして除外される
        var opts = new AnalysisOptions { ExcludeSymbolOnlyLines = false };
        var result = Analyze(code, opts);

        // DIフィールドは FieldOrConstant ではなく DiBoilerplate が優先される
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails![2].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[3].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[4].PrimaryClassification);
        Assert.True(result.LineDetails[2].MatchedRules.HasFlag(LineRuleFlags.FieldOrConstant));
        Assert.True(result.LineDetails[2].MatchedRules.HasFlag(LineRuleFlags.DiBoilerplate));

        // コンストラクタ全体（閉じ ')' の行 index=10 含む）が DiBoilerplate
        for (var i = 6; i <= 16; i++)
        {
            Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[i].PrimaryClassification);
        }

        // Execute() は Logic
        Assert.Equal(LineClassification.Logic, result.LineDetails[18].PrimaryClassification);
    }

    [Fact]
    public void BaseConstructorForwarding_ExcludedAsDiBoilerplate()
    {
        var code = """
            public class AppDbContext : DbContext
            {
                public AppDbContext(DbContextOptions<AppDbContext> options)
                    : base(options)
                {
                }
            }
            """;

        var result = Analyze(code);
        Assert.Equal(1, result.EffectiveLines); // class AppDbContext のみ
        Assert.Equal(4, result.Breakdown.DiBoilerplateLines);
    }

    [Fact]
    public void MixedConstructorWithLogic_KeepsCtorHeaderAndLogicLines()
    {
        var code = """
            public class Processor
            {
                private readonly IOrderRepository _repo;
                private readonly int _limit;

                public Processor(IOrderRepository repo, int limit)
                {
                    _repo = repo;
                    _limit = limit;
                    ValidateLimit(limit);
                }
            }
            """;

        var result = Analyze(code);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails![2].PrimaryClassification); // _repo field
        Assert.Equal(LineClassification.Logic, result.LineDetails[5].PrimaryClassification);         // ctor header preserved
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[7].PrimaryClassification); // _repo = repo
        Assert.Equal(LineClassification.Logic, result.LineDetails[8].PrimaryClassification);         // _limit = limit
        Assert.Equal(LineClassification.Logic, result.LineDetails[9].PrimaryClassification);         // ValidateLimit
    }

    [Fact]
    public void DiTypeFilterOn_ProtectsBclCollectionsAndDomainTypes()
    {
        var code = """
            public class OrderAggregate
            {
                private readonly IReadOnlyList<OrderLine> _lines;
                private readonly IDictionary<string, int> _counts;
                private readonly IPAddress _ip;

                public OrderAggregate(
                    IReadOnlyList<OrderLine> lines,
                    IDictionary<string, int> counts,
                    IPAddress ip)
                {
                    _lines = lines;
                    _counts = counts;
                    _ip = ip;
                }
            }
            """;

        var filterOn = new AnalysisOptions { DiOnlyLikelyServiceTypes = true, ExcludeFieldsAndConstants = false };
        var resOn = Analyze(code, filterOn);
        Assert.Equal(0, resOn.Breakdown.DiBoilerplateLines);

        // フィルタOFFなら一律DI/配線として除外
        var filterOff = new AnalysisOptions { DiOnlyLikelyServiceTypes = false, ExcludeFieldsAndConstants = false };
        var resOff = Analyze(code, filterOff);
        Assert.True(resOff.Breakdown.DiBoilerplateLines >= 10);
        Assert.Equal(1, resOff.EffectiveLines); // class header only
    }

    [Fact]
    public void PrimaryConstructorDi_ExcludesParamsFieldsAndBaseForwarding()
    {
        var code = """
            public class CustomerService(
                ICustomerRepository repo,
                ILogger<CustomerService> logger)
                : BaseService(logger)
            {
                private readonly ICustomerRepository _repo = repo;

                public void Run() => _repo.Load();
            }
            """;

        var result = Analyze(code);
        Assert.Equal(LineClassification.Logic, result.LineDetails![0].PrimaryClassification);        // public class CustomerService(
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[1].PrimaryClassification); // repo param
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[2].PrimaryClassification); // logger param
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[3].PrimaryClassification); // : BaseService(logger)
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[5].PrimaryClassification); // _repo field
        Assert.Equal(LineClassification.Logic, result.LineDetails[7].PrimaryClassification);         // Run()
        Assert.Equal(2, result.EffectiveLines);
    }

    [Fact]
    public void DiRegistrations_SingleExpressionRegistrationsExcluded()
    {
        var code = """
            public static class Startup
            {
                public static void Register(IServiceCollection services, string cs)
                {
                    services.AddScoped<IOrderRepository, OrderRepository>()
                            .AddTransient<OrderService>();
                    services.AddDbContext<AppDb>(opt => opt.UseSqlServer(cs));
                }
            }
            """;

        var result = Analyze(code);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails![4].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[5].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[6].PrimaryClassification);
    }

    [Fact]
    public void ExcludeAttributesFalse_DoesNotCollateralExcludeAttributesOnTraditionalDiMembers()
    {
        var code = """
            public class OrderService
            {
                [Inject]
                private readonly IOrderRepository _repo;
                [Inject] private readonly ILogger<OrderService> _logger;

                [ActivatorUtilitiesConstructor]
                public OrderService(
                    [FromKeyedServices("primary")]
                    IOrderRepository repo,
                    [FromKeyedServices("log")] ILogger<OrderService> logger)
                {
                    _repo = repo;
                    _logger = logger;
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
        Assert.Equal(LineClassification.DiBoilerplate, attrOff.LineDetails[3].PrimaryClassification);  // _repo
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[4].PrimaryClassification);          // [Inject] _logger
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[6].PrimaryClassification);          // [ActivatorUtilitiesConstructor]
        Assert.Equal(LineClassification.DiBoilerplate, attrOff.LineDetails[7].PrimaryClassification);  // public OrderService(
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[8].PrimaryClassification);          // [FromKeyedServices("primary")]
        Assert.Equal(LineClassification.DiBoilerplate, attrOff.LineDetails[9].PrimaryClassification);  // IOrderRepository repo,
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[10].PrimaryClassification);         // [FromKeyedServices("log")] ILogger...
        Assert.Equal(LineClassification.DiBoilerplate, attrOff.LineDetails[12].PrimaryClassification); // _repo = repo;
        Assert.Equal(LineClassification.DiBoilerplate, attrOff.LineDetails[13].PrimaryClassification); // _logger = logger;
        Assert.Equal(6, attrOff.EffectiveLines);

        var attrOn = Analyze(code, new AnalysisOptions
        {
            ExcludeAttributes = true,
            ExcludeFieldsAndConstants = false,
            ExcludeDiBoilerplate = true
        });
        Assert.Equal(LineClassification.Attribute, attrOn.LineDetails![2].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, attrOn.LineDetails[3].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, attrOn.LineDetails[4].PrimaryClassification);
        Assert.Equal(LineClassification.Attribute, attrOn.LineDetails[6].PrimaryClassification);
        Assert.Equal(LineClassification.Attribute, attrOn.LineDetails[8].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, attrOn.LineDetails[9].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, attrOn.LineDetails[10].PrimaryClassification);
        Assert.Equal(1, attrOn.EffectiveLines); // class OrderService のみ
    }

    [Fact]
    public void ExcludeAttributesFalse_DoesNotCollateralExcludeAttributesOnMixedConstructorDiParam()
    {
        var code = """
            public class Processor
            {
                private readonly IOrderRepository _repo;

                public Processor(
                    [FromKeyedServices("main")] IOrderRepository repo,
                    int limit)
                {
                    _repo = repo;
                    Validate(limit);
                }
            }
            """;

        var attrOff = Analyze(code, new AnalysisOptions { ExcludeAttributes = false });
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails![5].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, attrOff.LineDetails[8].PrimaryClassification);

        var attrOn = Analyze(code, new AnalysisOptions { ExcludeAttributes = true });
        Assert.Equal(LineClassification.DiBoilerplate, attrOn.LineDetails![5].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, attrOn.LineDetails[8].PrimaryClassification);
    }

    [Fact]
    public void ExcludeAttributesFalse_DoesNotCollateralExcludeAttributesOnPrimaryConstructorDi()
    {
        var code = """
            public class CustomerService(
                [FromKeyedServices("primary")]
                ICustomerRepository repo,
                [FromKeyedServices("log")] ILogger<CustomerService> logger)
                : BaseService(logger)
            {
                [Inject]
                private readonly ICustomerRepository _repo = repo;
                [Inject] private readonly ILogger<CustomerService> _logger = logger;
            }
            """;

        var attrOff = Analyze(code, new AnalysisOptions
        {
            ExcludeAttributes = false,
            ExcludeFieldsAndConstants = false,
            ExcludeDiBoilerplate = true
        });
        Assert.Equal(0, attrOff.Breakdown.AttributeLines);
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails![0].PrimaryClassification);        // class CustomerService(
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[1].PrimaryClassification);         // [FromKeyedServices("primary")]
        Assert.Equal(LineClassification.DiBoilerplate, attrOff.LineDetails[2].PrimaryClassification); // ICustomerRepository repo,
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[3].PrimaryClassification);         // [FromKeyedServices("log")] ILogger...
        Assert.Equal(LineClassification.DiBoilerplate, attrOff.LineDetails[4].PrimaryClassification); // : BaseService(logger)
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[6].PrimaryClassification);         // [Inject]
        Assert.Equal(LineClassification.DiBoilerplate, attrOff.LineDetails[7].PrimaryClassification); // _repo = repo
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[8].PrimaryClassification);         // [Inject] _logger = logger
        Assert.Equal(5, attrOff.EffectiveLines);

        var attrOn = Analyze(code, new AnalysisOptions
        {
            ExcludeAttributes = true,
            ExcludeFieldsAndConstants = false,
            ExcludeDiBoilerplate = true
        });
        Assert.Equal(LineClassification.Attribute, attrOn.LineDetails![1].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, attrOn.LineDetails[2].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, attrOn.LineDetails[3].PrimaryClassification);
        Assert.Equal(LineClassification.Attribute, attrOn.LineDetails[6].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, attrOn.LineDetails[7].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, attrOn.LineDetails[8].PrimaryClassification);
        Assert.Equal(1, attrOn.EffectiveLines); // class CustomerService( のみ
    }

    [Fact]
    public void ExcludeAttributesFalse_DoesNotCollateralExcludeAttributesInDiRegistrationLambda()
    {
        var code = """
            public static class Startup
            {
                public static void Register(IServiceCollection services, Uri uri)
                {
                    services.AddSingleton([MyAttr] (IServiceProvider sp) => sp.GetRequiredService<OrderService>());
                    services.AddHttpClient<IMyClient, MyClient>()
                        .ConfigureHttpClient([MyAttr] (HttpClient c) => c.BaseAddress = uri);
                }
            }
            """;

        var attrOff = Analyze(code, new AnalysisOptions { ExcludeAttributes = false });
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails![4].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, attrOff.LineDetails[5].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[6].PrimaryClassification);

        var attrOn = Analyze(code, new AnalysisOptions { ExcludeAttributes = true });
        Assert.Equal(LineClassification.DiBoilerplate, attrOn.LineDetails![4].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, attrOn.LineDetails[5].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, attrOn.LineDetails[6].PrimaryClassification);
    }

    [Fact]
    public void TraditionalConstructorDi_HandlesThisAssignmentThisChainingGlobalQualifierAndGenericWrappers()
    {
        var code = """
            public class WrapperService
            {
                private readonly global::MyApp.IOrderRepository _repo;
                private readonly IOptions<MyOpt> _options;
                private readonly Lazy<IOrderRepository> _lazyRepo;
                private readonly Func<IOrderRepository> _repoFactory;
                private readonly ILogger _logger;

                public WrapperService(
                    global::MyApp.IOrderRepository repo,
                    IOptions<MyOpt> options,
                    Lazy<IOrderRepository> lazyRepo,
                    Func<IOrderRepository> repoFactory)
                {
                    this._repo = repo;
                    this._options = options;
                    this._lazyRepo = lazyRepo;
                    this._repoFactory = repoFactory;
                }

                public WrapperService(
                    global::MyApp.IOrderRepository repo,
                    IOptions<MyOpt> options,
                    Lazy<IOrderRepository> lazyRepo,
                    Func<IOrderRepository> repoFactory,
                    ILogger logger)
                    : this(repo, options, lazyRepo, repoFactory)
                {
                    _logger = logger;
                }
            }

            public class NonDiWrapperService
            {
                private readonly Lazy<int> _lazyValue;
                private readonly Func<string> _factory;

                public NonDiWrapperService(Lazy<int> lazyValue, Func<string> factory)
                {
                    _lazyValue = lazyValue;
                    _factory = factory;
                }
            }
            """;

        var result = Analyze(code, new AnalysisOptions { ExcludeFieldsAndConstants = false });

        // global:: 修飾・IOptions・Lazy<I*>・Func<I*> と this._* 代入・: this(...) 転送はすべて DiBoilerplate
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails![2].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[3].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[4].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[5].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[6].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[14].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[26].PrimaryClassification);

        // 非DI型を包む Lazy<int> / Func<string> は DiOnlyLikelyServiceTypes = true で Logic 保護される
        Assert.Equal(LineClassification.Logic, result.LineDetails[34].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[35].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[37].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[39].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[40].PrimaryClassification);
    }

    [Fact]
    public void CustomDiTypeSuffixes_ControlsWhichConcreteTypesAreExcludedAsDi()
    {
        var code = """
            public class CustomSuffixConsumer
            {
                private readonly OrderGateway _gateway;
                private readonly OrderService _service;

                public CustomSuffixConsumer(OrderGateway gateway, OrderService service)
                {
                    _gateway = gateway;
                    _service = service;
                }
            }
            """;

        var result = Analyze(code, new AnalysisOptions
        {
            DiTypeSuffixes = ["Gateway"],
            ExcludeFieldsAndConstants = false
        });

        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails![2].PrimaryClassification); // _gateway
        Assert.Equal(LineClassification.Logic, result.LineDetails[3].PrimaryClassification);         // _service (リスト外)
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[7].PrimaryClassification); // _gateway = gateway;
        Assert.Equal(LineClassification.Logic, result.LineDetails[8].PrimaryClassification);         // _service = service;
    }

    [Fact]
    public void ExcludeDiBoilerplateAndExcludeDiRegistrations_OperateIndependently()
    {
        var code = """
            public class Combined
            {
                private readonly IOrderRepository _repo;

                public Combined(IOrderRepository repo)
                {
                    _repo = repo;
                }

                public static void Register(IServiceCollection services)
                {
                    services.AddScoped<IOrderRepository, OrderRepository>();
                }
            }
            """;

        var ctorOff = Analyze(code, new AnalysisOptions
        {
            ExcludeDiBoilerplate = false,
            ExcludeDiRegistrations = true,
            ExcludeFieldsAndConstants = false
        });
        Assert.Equal(LineClassification.Logic, ctorOff.LineDetails![2].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, ctorOff.LineDetails[4].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, ctorOff.LineDetails[6].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, ctorOff.LineDetails[11].PrimaryClassification);

        var regOff = Analyze(code, new AnalysisOptions
        {
            ExcludeDiBoilerplate = true,
            ExcludeDiRegistrations = false,
            ExcludeFieldsAndConstants = false
        });
        Assert.Equal(LineClassification.DiBoilerplate, regOff.LineDetails![2].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, regOff.LineDetails[4].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, regOff.LineDetails[6].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, regOff.LineDetails[11].PrimaryClassification);
    }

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
    public void DiRegistrationChains_ExcludesBuilderChainsStartingWithKnownDiMethod()
    {
        var code = """
            public static class Startup
            {
                public static void Register(IServiceCollection services, WebApplicationBuilder builder, IConfiguration config, string url)
                {
                    services.AddOptions<MyOpt>().Bind(config).ValidateDataAnnotations().ValidateOnStart();
                    services.AddAuthentication().AddJwtBearer(o => o.Authority = "https://auth.example.com");
                    services.AddHttpClient<IMyClient, MyClient>().ConfigureHttpClient(c => c.BaseAddress = new Uri(url)).AddStandardResilienceHandler();
                    builder.Services
                        .AddOptions<MyOpt>()
                        .BindConfiguration("MyOpt")
                        .ValidateDataAnnotations()
                        .ValidateOnStart();
                }
            }
            """;

        var result = Analyze(code);
        for (var i = 4; i <= 11; i++)
        {
            Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails![i].PrimaryClassification);
        }
        Assert.Equal(8, result.Breakdown.DiBoilerplateLines);
        Assert.Equal(2, result.EffectiveLines); // class + method headers

        // ExcludeDiRegistrations = false ならチェーン全体が Logic として残る
        var regOff = Analyze(code, new AnalysisOptions { ExcludeDiRegistrations = false });
        Assert.Equal(0, regOff.Breakdown.DiBoilerplateLines);
        for (var i = 4; i <= 11; i++)
        {
            Assert.Equal(LineClassification.Logic, regOff.LineDetails![i].PrimaryClassification);
        }
    }

    [Fact]
    public void DiRegistrationChains_BlockLambdaAndAnonymousMethodBodiesRemainLogic()
    {
        var code = """
            public static class Startup
            {
                public static void Register(IServiceCollection services, IConfiguration config)
                {
                    services.AddAuthentication().AddJwtBearer(o =>
                    {
                        var authority = config["Auth:Authority"];
                        o.Authority = authority;
                    });
                    services.AddHttpClient<IMyClient, MyClient>()
                        .ConfigureHttpClient(c =>
                        {
                            var timeout = TimeSpan.FromSeconds(30);
                            c.Timeout = timeout;
                        })
                        .AddStandardResilienceHandler();
                    services.AddOptions<MyOpt>()
                        .Configure(delegate (MyOpt o)
                        {
                            o.Enabled = true;
                        })
                        .ValidateOnStart();
                    services.AddHttpClient<IMyClient, MyClient>()
                        .ConfigureHttpClient(c =>
                        {
                            c.MaxResponseContentBufferSize = 1024;
                        })
                        .Services
                        .AddScoped<IOrderRepository, OrderRepository>();
                }
            }
            """;

        var result = Analyze(code);
        // AddAuthentication().AddJwtBearer(...)
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails![4].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[5].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[6].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[7].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[8].PrimaryClassification);

        // AddHttpClient().ConfigureHttpClient(...).AddStandardResilienceHandler()
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[9].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[10].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[11].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[12].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[13].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[14].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[15].PrimaryClassification);

        // AddOptions().Configure(delegate ...).ValidateOnStart()
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[16].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[17].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[18].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[19].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[20].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[21].PrimaryClassification);

        // .Services を挟んだ後続チェーンでも前段ブロックラムダ内部は Logic 保護
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[22].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[23].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[24].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[25].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[26].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[27].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[28].PrimaryClassification);
    }

    [Fact]
    public void DiRegistrationChains_NonDiRootOrNonDiReceiverRemainsLogic()
    {
        var code = """
            public static class Startup
            {
                public static void Register(IServiceCollection services, WebApplicationBuilder builder, CustomBuilder otherBuilder, IConfiguration config)
                {
                    services.BuildServiceProvider().GetRequiredService<IOrderRepository>().Save();
                    services.AddLogging().BuildServiceProvider().GetRequiredService<ILogger<object>>().LogInformation("Started");
                    services.AddScoped<IOrderRepository, OrderRepository>().BuildServiceProvider();
                    services.Where(d => d.Lifetime == ServiceLifetime.Singleton).ToList();
                    services.CustomExtension().AddScoped<IOrderRepository, OrderRepository>();
                    otherBuilder.AddOptions<MyOpt>().Bind(config).ValidateOnStart();
                    builder.Services.CustomSetup().ValidateOnStart();
                }
            }
            """;

        var result = Analyze(code);
        Assert.Equal(0, result.Breakdown.DiBoilerplateLines);
        for (var i = 4; i <= 10; i++)
        {
            Assert.Equal(LineClassification.Logic, result.LineDetails![i].PrimaryClassification);
        }
    }
}
