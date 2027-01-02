using EffectiveLocCounter.Core.Models;
using EffectiveLocCounter.Tests.TestSupport;

namespace EffectiveLocCounter.Tests.Core.Analyzers;

public sealed class DeclarationExclusionTests
{
    private static FileAnalysisResult Analyze(string code, AnalysisOptions? options = null)
        => CSharpAnalyzerTestHelper.Analyze(code, options);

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

    [Fact]
    public void ExcludeAttributesFalse_DoesNotCollateralExcludeAttributesOnPropertiesAndFields()
    {
        var code = """
            public class User
            {
                [Required]
                public int Id { get; set; }
                [Required] public string Name { get; init; } = "";
                public int Count { [Obsolete] get; set; }
                [SerializeField]
                private int _count = 0;
                [NonSerialized] private readonly string _tag = "a";
            }
            """;

        var attrOff = Analyze(code, new AnalysisOptions { ExcludeAttributes = false });
        Assert.Equal(0, attrOff.Breakdown.AttributeLines);
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails![2].PrimaryClassification);           // [Required]
        Assert.Equal(LineClassification.AutoProperty, attrOff.LineDetails[3].PrimaryClassification);     // Id
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[4].PrimaryClassification);            // [Required] Name
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[5].PrimaryClassification);            // Count { [Obsolete] get; set; }
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[6].PrimaryClassification);            // [SerializeField]
        Assert.Equal(LineClassification.FieldOrConstant, attrOff.LineDetails[7].PrimaryClassification);  // _count
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[8].PrimaryClassification);            // [NonSerialized] _tag
        Assert.Equal(6, attrOff.EffectiveLines);

        var attrOn = Analyze(code, new AnalysisOptions { ExcludeAttributes = true });
        Assert.Equal(LineClassification.Attribute, attrOn.LineDetails![2].PrimaryClassification);
        Assert.Equal(LineClassification.AutoProperty, attrOn.LineDetails[3].PrimaryClassification);
        Assert.Equal(LineClassification.Attribute, attrOn.LineDetails[4].PrimaryClassification);
        Assert.Equal(LineClassification.Attribute, attrOn.LineDetails[5].PrimaryClassification);
        Assert.Equal(LineClassification.Attribute, attrOn.LineDetails[6].PrimaryClassification);
        Assert.Equal(LineClassification.FieldOrConstant, attrOn.LineDetails[7].PrimaryClassification);
        Assert.Equal(LineClassification.Attribute, attrOn.LineDetails[8].PrimaryClassification);
        Assert.Equal(1, attrOn.EffectiveLines); // class User のみ
    }

    [Fact]
    public void ExcludeAttributesFalse_DoesNotCollateralExcludeAttributesOnEnumAndEnumMembers()
    {
        var code = """
            [Flags]
            public enum OrderStatus
            {
                [Description("Pending")]
                Pending = 0,
                [Description("Completed")] Completed = 1
            }
            """;

        var attrOff = Analyze(code, new AnalysisOptions { ExcludeAttributes = false });
        Assert.Equal(0, attrOff.Breakdown.AttributeLines);
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails![0].PrimaryClassification);           // [Flags]
        Assert.Equal(LineClassification.EnumDeclaration, attrOff.LineDetails[1].PrimaryClassification);  // public enum OrderStatus
        Assert.Equal(LineClassification.EnumDeclaration, attrOff.LineDetails[2].PrimaryClassification);  // {
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[3].PrimaryClassification);            // [Description("Pending")]
        Assert.Equal(LineClassification.EnumDeclaration, attrOff.LineDetails[4].PrimaryClassification);  // Pending = 0,
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[5].PrimaryClassification);            // [Description("Completed")] Completed = 1
        Assert.Equal(LineClassification.EnumDeclaration, attrOff.LineDetails[6].PrimaryClassification);  // }
        Assert.Equal(3, attrOff.EffectiveLines);
        Assert.Equal(4, attrOff.Breakdown.EnumDeclarationLines);

        var attrOn = Analyze(code, new AnalysisOptions { ExcludeAttributes = true });
        Assert.Equal(0, attrOn.EffectiveLines);
        Assert.Equal(3, attrOn.Breakdown.AttributeLines);
        Assert.Equal(4, attrOn.Breakdown.EnumDeclarationLines);
    }

    [Fact]
    public void ExcludeAttributesFalse_DoesNotCollateralExcludeAttributesOnInterfaceAndMembers()
    {
        var code = """
            [ServiceContract]
            public interface IOrderService<[NotNull] T>
            {
                [OperationContract]
                Task ProcessAsync(int id);
                [Obsolete] int Count { get; }
                void Save([NotNull] T item);
                [Obsolete]
                string Format(int id)
                {
                    return $"ORD-{id}";
                }
            }
            """;

        var attrOff = Analyze(code, new AnalysisOptions { ExcludeAttributes = false });
        Assert.Equal(0, attrOff.Breakdown.AttributeLines);
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails![0].PrimaryClassification);                // [ServiceContract]
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[1].PrimaryClassification);                 // interface header with [NotNull] T
        Assert.Equal(LineClassification.InterfaceDeclaration, attrOff.LineDetails[2].PrimaryClassification);  // {
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[3].PrimaryClassification);                 // [OperationContract]
        Assert.Equal(LineClassification.InterfaceDeclaration, attrOff.LineDetails[4].PrimaryClassification);  // Task ProcessAsync(int id);
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[5].PrimaryClassification);                 // [Obsolete] int Count { get; }
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[6].PrimaryClassification);                 // void Save([NotNull] T item);
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[7].PrimaryClassification);                 // [Obsolete]
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[8].PrimaryClassification);                 // string Format(int id)
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[10].PrimaryClassification);                // return ...
        Assert.Equal(LineClassification.InterfaceDeclaration, attrOff.LineDetails[12].PrimaryClassification); // }
        Assert.Equal(8, attrOff.EffectiveLines);

        var attrOn = Analyze(code, new AnalysisOptions { ExcludeAttributes = true });
        Assert.Equal(LineClassification.Attribute, attrOn.LineDetails![0].PrimaryClassification);
        Assert.Equal(LineClassification.Attribute, attrOn.LineDetails[1].PrimaryClassification);
        Assert.Equal(LineClassification.InterfaceDeclaration, attrOn.LineDetails[4].PrimaryClassification);
        Assert.Equal(LineClassification.Attribute, attrOn.LineDetails[5].PrimaryClassification);
        Assert.Equal(LineClassification.Attribute, attrOn.LineDetails[6].PrimaryClassification);
        Assert.Equal(LineClassification.Attribute, attrOn.LineDetails[7].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, attrOn.LineDetails[8].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, attrOn.LineDetails[10].PrimaryClassification);
        Assert.Equal(2, attrOn.EffectiveLines); // デフォルト実装 Format + return のみ
    }

    [Fact]
    public void ExcludeAttributesFalse_DoesNotCollateralExcludeAttributesOnSimpleRecordAndParameters()
    {
        var code = """
            [Serializable]
            public record OrderDto(
                [property: JsonPropertyName("id")]
                int Id,
                [property: JsonPropertyName("name")] string Name);

            public readonly record struct Point(int X, int Y);
            """;

        var attrOff = Analyze(code, new AnalysisOptions { ExcludeAttributes = false });
        Assert.Equal(0, attrOff.Breakdown.AttributeLines);
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails![0].PrimaryClassification);             // [Serializable]
        Assert.Equal(LineClassification.RecordDeclaration, attrOff.LineDetails[1].PrimaryClassification);  // public record OrderDto(
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[2].PrimaryClassification);              // [property: JsonPropertyName("id")]
        Assert.Equal(LineClassification.RecordDeclaration, attrOff.LineDetails[3].PrimaryClassification);  // int Id,
        Assert.Equal(LineClassification.Logic, attrOff.LineDetails[4].PrimaryClassification);              // [property: ...] string Name);
        Assert.Equal(LineClassification.RecordDeclaration, attrOff.LineDetails[6].PrimaryClassification);  // readonly record struct Point
        Assert.Equal(3, attrOff.EffectiveLines);
        Assert.Equal(3, attrOff.Breakdown.RecordDeclarationLines);

        var attrOn = Analyze(code, new AnalysisOptions { ExcludeAttributes = true });
        Assert.Equal(0, attrOn.EffectiveLines);
        Assert.Equal(3, attrOn.Breakdown.AttributeLines);
        Assert.Equal(3, attrOn.Breakdown.RecordDeclarationLines);
    }

    [Fact]
    public void SimpleRecordBodyMembers_RespectAutoPropertyAndFieldExclusionOptions()
    {
        var code = """
            public record OrderDto(int Id, string Name)
            {
                public string? Memo { get; init; }
                public const int Version = 1;
            }

            public record SingleLineDto(int Id) { public string? Memo { get; init; } }
            """;

        // すべてON: 従来どおり単純record全体が除外される
        var allOn = Analyze(code, new AnalysisOptions
        {
            ExcludeSimpleRecords = true,
            ExcludeAutoProperties = true,
            ExcludeFieldsAndConstants = true
        });
        Assert.Equal(0, allOn.EffectiveLines);
        Assert.Equal(LineClassification.RecordDeclaration, allOn.LineDetails![0].PrimaryClassification);
        Assert.Equal(LineClassification.RecordDeclaration, allOn.LineDetails[1].PrimaryClassification);
        Assert.Equal(LineClassification.AutoProperty, allOn.LineDetails[2].PrimaryClassification);
        Assert.Equal(LineClassification.FieldOrConstant, allOn.LineDetails[3].PrimaryClassification);
        Assert.Equal(LineClassification.RecordDeclaration, allOn.LineDetails[4].PrimaryClassification);
        Assert.Equal(LineClassification.RecordDeclaration, allOn.LineDetails[6].PrimaryClassification);

        // ExcludeAutoProperties = false: record本体内の自動プロパティは道連れ除外されず Logic となる
        var autoPropOff = Analyze(code, new AnalysisOptions
        {
            ExcludeSimpleRecords = true,
            ExcludeAutoProperties = false,
            ExcludeFieldsAndConstants = true
        });
        Assert.Equal(LineClassification.RecordDeclaration, autoPropOff.LineDetails![0].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, autoPropOff.LineDetails[2].PrimaryClassification);
        Assert.Equal(LineClassification.FieldOrConstant, autoPropOff.LineDetails[3].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, autoPropOff.LineDetails[6].PrimaryClassification);
        Assert.Equal(2, autoPropOff.EffectiveLines);

        // ExcludeFieldsAndConstants = false: record本体内の定数・単純フィールドは道連れ除外されず Logic となる
        var fieldOff = Analyze(code, new AnalysisOptions
        {
            ExcludeSimpleRecords = true,
            ExcludeAutoProperties = true,
            ExcludeFieldsAndConstants = false
        });
        Assert.Equal(LineClassification.RecordDeclaration, fieldOff.LineDetails![0].PrimaryClassification);
        Assert.Equal(LineClassification.AutoProperty, fieldOff.LineDetails[2].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, fieldOff.LineDetails[3].PrimaryClassification);
        Assert.Equal(LineClassification.RecordDeclaration, fieldOff.LineDetails[6].PrimaryClassification);
        Assert.Equal(1, fieldOff.EffectiveLines);

        // 両方OFF: 本体の自動プロパティ・定数と1行recordが Logic となる
        var bothOff = Analyze(code, new AnalysisOptions
        {
            ExcludeSimpleRecords = true,
            ExcludeAutoProperties = false,
            ExcludeFieldsAndConstants = false
        });
        Assert.Equal(LineClassification.Logic, bothOff.LineDetails![2].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, bothOff.LineDetails[3].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, bothOff.LineDetails[6].PrimaryClassification);
        Assert.Equal(3, bothOff.EffectiveLines);
    }

    [Fact]
    public void BlockScopedNamespace_ExcludesHeaderOnlyAndKeepsBodyLogic()
    {
        var code = """
            namespace MyApp.Services
            {
                public class Service
                {
                    public int Run() => 1;
                }
            }
            """;

        var result = Analyze(code);
        Assert.Equal(LineClassification.NamespaceDeclaration, result.LineDetails![0].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[2].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[4].PrimaryClassification);
        Assert.Equal(1, result.Breakdown.NamespaceDeclarationLines);
        Assert.Equal(2, result.EffectiveLines);
    }

    [Fact]
    public void InterfaceMembers_ExcludesIndexersEventsAndConstraints_PreservesDefaultBodies()
    {
        var code = """
            public interface IRepository<T>
                where T : class
            {
                T this[int index] { get; }
                event EventHandler? Changed;
                event EventHandler CustomEvent { add; remove; }
                void Save(T item);
                string Tag(T item) => item.ToString()!;
            }
            """;

        var result = Analyze(code);
        for (var i = 0; i <= 6; i++)
        {
            Assert.Equal(LineClassification.InterfaceDeclaration, result.LineDetails![i].PrimaryClassification);
        }
        Assert.Equal(LineClassification.Logic, result.LineDetails![7].PrimaryClassification);
        Assert.Equal(LineClassification.InterfaceDeclaration, result.LineDetails[8].PrimaryClassification);
        Assert.Equal(1, result.EffectiveLines);
    }

    [Fact]
    public void IsSimpleInitializer_ExcludesSimpleExpressionsAndProtectsComplexInitializers()
    {
        var code = """
            public class Initializers
            {
                private int _def = default(int);
                private Type _type = typeof(string);
                private int _size = sizeof(int);
                private string _name = nameof(Initializers);
                private int[] _empty = Array.Empty<int>();
                private int _neg = -1;
                private int _paren = (1);
                private long _cast = (long)1;
                private int _member = int.MaxValue;
                private object _new = new object();
                private List<int> _targetNew = new();
                private int[] _arr = new int[] { 1, 2 };
                private int[] _impArr = new[] { 1, 2 };
                private List<int> _col = [1, 2];
                private string _multiLine = @"line1
            line2";
                private List<int> _newWithInit = new List<int> { 1 };
                private string _interp = $"{nameof(Initializers)}";
                private int _sum = 1 + 2;
                private int _call = Compute();
            }
            """;

        var result = Analyze(code);
        for (var i = 2; i <= 15; i++)
        {
            Assert.Equal(LineClassification.FieldOrConstant, result.LineDetails![i].PrimaryClassification);
        }
        for (var i = 16; i <= 21; i++)
        {
            Assert.Equal(LineClassification.Logic, result.LineDetails![i].PrimaryClassification);
        }
        Assert.Equal(14, result.Breakdown.FieldOrConstantLines);
        Assert.Equal(7, result.EffectiveLines); // class + 6 protected logic lines
    }

    [Fact]
    public void IndividualDeclarationTogglesOff_PreserveEachDeclarationKindAsLogic()
    {
        var nsCode = "namespace Demo;\nclass C {}";
        var nsOff = Analyze(nsCode, new AnalysisOptions { ExcludeNamespaceDeclarations = false });
        Assert.Equal(LineClassification.Logic, nsOff.LineDetails![0].PrimaryClassification);

        var ifaceCode = "public interface IFoo { void Run(); }";
        var ifaceOff = Analyze(ifaceCode, new AnalysisOptions { ExcludeInterfaces = false });
        Assert.Equal(LineClassification.Logic, ifaceOff.LineDetails![0].PrimaryClassification);

        var enumCode = "public enum Mode { A, B }";
        var enumOff = Analyze(enumCode, new AnalysisOptions { ExcludeEnums = false });
        Assert.Equal(LineClassification.Logic, enumOff.LineDetails![0].PrimaryClassification);

        var recordCode = "public record Dto(int Id);";
        var recordOff = Analyze(recordCode, new AnalysisOptions { ExcludeSimpleRecords = false });
        Assert.Equal(LineClassification.Logic, recordOff.LineDetails![0].PrimaryClassification);

        var propCode = "public class C { public int Id { get; set; } }";
        var propOff = Analyze(propCode, new AnalysisOptions { ExcludeAutoProperties = false });
        Assert.Equal(0, propOff.Breakdown.AutoPropertyLines);
        Assert.Equal(LineClassification.Logic, propOff.LineDetails![0].PrimaryClassification);

        var fieldCode = "public class C { public const int Max = 1; }";
        var fieldOff = Analyze(fieldCode, new AnalysisOptions { ExcludeFieldsAndConstants = false });
        Assert.Equal(0, fieldOff.Breakdown.FieldOrConstantLines);
        Assert.Equal(LineClassification.Logic, fieldOff.LineDetails![0].PrimaryClassification);
    }
}
