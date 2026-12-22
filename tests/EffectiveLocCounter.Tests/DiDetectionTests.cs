using EffectiveLocCounter.Core.Analyzers.CSharp;
using EffectiveLocCounter.Core.Models;

namespace EffectiveLocCounter.Tests;

public sealed class DiDetectionTests
{
    private readonly CSharpLineAnalyzer _analyzer = new();

    private FileAnalysisResult Analyze(string code, AnalysisOptions? options = null)
    {
        var opts = options ?? new AnalysisOptions();
        var result = _analyzer.Analyze("/repo/Service.cs", "/repo", code, "UTF-8", opts, includeLineDetails: true);
        SourceLineAndBasicTests.AssertInvariants(result, opts);
        return result;
    }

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
    public void DiRegistrations_SingleExpressionExcludedBlockLambdaBodyEvaluatedNormally()
    {
        var code = """
            public static class Startup
            {
                public static void Register(IServiceCollection services, string cs)
                {
                    services.AddScoped<IOrderRepository, OrderRepository>()
                            .AddTransient<OrderService>();
                    services.AddDbContext<AppDb>(opt => opt.UseSqlServer(cs));
                    services.AddOptions<MyOpt>().Configure(opt =>
                    {
                        var computed = cs.Trim();
                        opt.Connection = computed;
                    });
                }
            }
            """;

        var result = Analyze(code);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails![4].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[5].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[6].PrimaryClassification);
        Assert.Equal(LineClassification.DiBoilerplate, result.LineDetails[7].PrimaryClassification);
        // ブロックラムダ内の実処理は Logic として保護される
        Assert.Equal(LineClassification.Logic, result.LineDetails[9].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[10].PrimaryClassification);
    }
}
