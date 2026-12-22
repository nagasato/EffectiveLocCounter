using EffectiveLocCounter.Core.Analyzers.CSharp;
using EffectiveLocCounter.Core.Models;

namespace EffectiveLocCounter.Tests;

public sealed class DeclarationExclusionTests
{
    private readonly CSharpLineAnalyzer _analyzer = new();

    private FileAnalysisResult Analyze(string code, AnalysisOptions? options = null)
    {
        var opts = options ?? new AnalysisOptions();
        var result = _analyzer.Analyze("/repo/Sample.cs", "/repo", code, "UTF-8", opts, includeLineDetails: true);
        SourceLineAndBasicTests.AssertInvariants(result, opts);
        return result;
    }

    [Fact]
    public void NamespaceAndAttributes_ExcludedOnlyWhenOnDedicatedLines()
    {
        var code = """
            namespace MyApp.Controllers;

            [ApiController]
            [Route("api/[controller]")]
            public class OrdersController
            {
                [HttpGet] public string Ping() => "ok";
            }
            """;

        var result = Analyze(code);
        Assert.Equal(1, result.Breakdown.NamespaceDeclarationLines);
        Assert.Equal(2, result.Breakdown.AttributeLines);
        // class header + inline [HttpGet] method = 2
        Assert.Equal(2, result.EffectiveLines);
        Assert.Equal(LineClassification.Logic, result.LineDetails![6].PrimaryClassification);
    }

    [Fact]
    public void AutoPropertiesVsLogicPropertiesAndCSharp14FieldKeyword()
    {
        var code = """
            public class User
            {
                public int Id { get; set; }
                public string Name { get; init; } = "";
                public string DisplayName => $"{Id}:{Name}";
                public string Trimmed
                {
                    get => field;
                    set => field = value.Trim();
                }
                public Func<int, int> Compute { get; } = x =>
                {
                    return x * 2;
                };
            }
            """;

        var result = Analyze(code);
        Assert.Equal(2, result.Breakdown.AutoPropertyLines); // Id, Name
        // Logic: class User, DisplayName, Trimmed header, get=>field, set=>field=..., Compute=x=>, return x*2
        Assert.Equal(LineClassification.AutoProperty, result.LineDetails![2].PrimaryClassification);
        Assert.Equal(LineClassification.AutoProperty, result.LineDetails[3].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[4].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[7].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[8].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[10].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[12].PrimaryClassification);
    }

    [Fact]
    public void SimpleFieldsAndConstantsExcluded_LambdaFieldsPreserved()
    {
        var code = """
            public class Config
            {
                public const int MaxRetry = 3;
                private static readonly string Prefix = "ORD";
                private readonly List<string> _items = [];
                private readonly Func<int, bool> _validator = x => x > 0;
            }
            """;

        var result = Analyze(code);
        Assert.Equal(3, result.Breakdown.FieldOrConstantLines);
        Assert.Equal(LineClassification.Logic, result.LineDetails![5].PrimaryClassification);
        Assert.Equal(2, result.EffectiveLines); // class + _validator
    }

    [Fact]
    public void EnumAndSimpleRecordExcluded_RecordWithLogicMethodPreserved()
    {
        var code = """
            public enum OrderStatus
            {
                Pending,
                Completed
            }

            public record OrderDto(int Id, string Name);

            public record OrderDomain(int Id, decimal Amount)
            {
                public decimal WithTax(decimal rate)
                {
                    return Amount * (1 + rate);
                }
            }
            """;

        var result = Analyze(code);
        Assert.Equal(5, result.Breakdown.EnumDeclarationLines);
        Assert.Equal(1, result.Breakdown.RecordDeclarationLines);
        // OrderDomain header + WithTax header + return = 3
        Assert.Equal(3, result.EffectiveLines);
    }

    [Fact]
    public void InterfaceSignaturesExcluded_DefaultInterfaceImplementationPreserved()
    {
        var code = """
            public interface IOrderService
            {
                int Count { get; }
                Task ProcessAsync(int id);
                string Format(int id)
                {
                    return $"ORD-{id}";
                }
            }
            """;

        var result = Analyze(code);
        // interface header + Count (InterfaceDeclaration wins over AutoProperty by priority!) + ProcessAsync + outer braces
        Assert.Equal(LineClassification.InterfaceDeclaration, result.LineDetails![0].PrimaryClassification);
        Assert.Equal(LineClassification.InterfaceDeclaration, result.LineDetails[2].PrimaryClassification);
        Assert.Equal(LineClassification.InterfaceDeclaration, result.LineDetails[3].PrimaryClassification);
        // Default implementation Format header + return = 2 logic lines
        Assert.Equal(LineClassification.Logic, result.LineDetails[4].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[6].PrimaryClassification);
        Assert.Equal(2, result.EffectiveLines);
    }
}
