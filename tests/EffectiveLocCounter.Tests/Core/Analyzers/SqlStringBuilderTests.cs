using EffectiveLocCounter.Core.Models;
using EffectiveLocCounter.Tests.TestSupport;

namespace EffectiveLocCounter.Tests.Core.Analyzers;

public sealed class SqlStringBuilderTests
{
    private static FileAnalysisResult Analyze(string code, AnalysisOptions? options = null)
        => CSharpAnalyzerTestHelper.Analyze(code, options, "Repo.cs");

    [Fact]
    public void StringBuilderTwoStage_PreservesIfBranchAndCompressesContiguousAppends()
    {
        var code = """
            public class Repo
            {
                public string Build(bool filter)
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("SELECT Id, Name");
                    sb.AppendLine("FROM Orders");
                    sb.AppendLine("WHERE 1 = 1");
                    if (filter)
                    {
                        sb.AppendLine("AND Status = 1");
                        sb.AppendLine("AND DeletedAt IS NULL");
                    }
                    return sb.ToString();
                }
            }
            """;

        var result = Analyze(code);
        // Block 1: var sb.. + 3 AppendLine -> 1 SqlRepresentative + 3 SqlCompressed
        // if (filter) -> Logic (protected!)
        // Block 2 inside if: 2 AppendLine -> 1 SqlRepresentative + 1 SqlCompressed
        Assert.Equal(2, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(4, result.Breakdown.SqlCompressedLines);
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails![4].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[8].PrimaryClassification); // if (filter)
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails[10].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[11].PrimaryClassification);
    }

    [Fact]
    public void StringBuilder_SameNameInSeparateBlockScopes_DoesNotCompressNonSqlBlock()
    {
        var code = """
            public class Repo
            {
                public string Run(bool queryMode)
                {
                    if (queryMode)
                    {
                        var sb = new StringBuilder();
                        sb.AppendLine("SELECT Id, Name");
                        sb.AppendLine("FROM Users");
                        sb.AppendLine("WHERE Active = 1");
                        return sb.ToString();
                    }
                    else
                    {
                        var sb = new StringBuilder();
                        sb.AppendLine("Id,Name");
                        sb.AppendLine("1,Alice");
                        sb.AppendLine("2,Bob");
                        return sb.ToString();
                    }
                }
            }
            """;

        var result = Analyze(code);
        // if ブロックの SQL StringBuilder のみ圧縮されること（1代表 + 3圧縮）
        Assert.Equal(1, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(3, result.Breakdown.SqlCompressedLines);
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails![6].PrimaryClassification);  // var sb = new StringBuilder();
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[7].PrimaryClassification);       // SELECT
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[8].PrimaryClassification);       // FROM
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[9].PrimaryClassification);       // WHERE

        // else ブロックの同名 CSV StringBuilder はすべて Logic のまま保護されること
        Assert.Equal(LineClassification.Logic, result.LineDetails[14].PrimaryClassification); // var sb = new StringBuilder();
        Assert.Equal(LineClassification.Logic, result.LineDetails[15].PrimaryClassification); // "Id,Name"
        Assert.Equal(LineClassification.Logic, result.LineDetails[16].PrimaryClassification); // "1,Alice"
        Assert.Equal(LineClassification.Logic, result.LineDetails[17].PrimaryClassification); // "2,Bob"
    }

    [Fact]
    public void StringBuilder_ClearSeparatesLifetimes_ProtectsNonSqlAndCompressesSqlOnly()
    {
        var code = """
            public class Repo
            {
                public void SqlThenLog()
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("SELECT Id, Name");
                    sb.AppendLine("FROM Users");
                    sb.AppendLine("WHERE Active = 1");
                    Execute(sb.ToString());

                    sb.Clear();
                    sb.AppendLine("Log header");
                    sb.AppendLine("Log detail");
                    Log(sb.ToString());
                }

                public void LogThenSql()
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("Start log");
                    sb.AppendLine("Step 1");
                    Log(sb.ToString());

                    sb.Clear();
                    sb.AppendLine("SELECT Id, Name");
                    sb.AppendLine("FROM Orders");
                    sb.AppendLine("WHERE Status = 1");
                    Execute(sb.ToString());
                }
            }
            """;

        var result = Analyze(code);

        // SqlThenLog: Clear 前のみ SQL 圧縮、Clear 後は Logic
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails![4].PrimaryClassification); // var sb
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[5].PrimaryClassification);      // SELECT
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[6].PrimaryClassification);      // FROM
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[7].PrimaryClassification);      // WHERE
        Assert.Equal(LineClassification.Logic, result.LineDetails[10].PrimaryClassification);             // sb.Clear();
        Assert.Equal(LineClassification.Logic, result.LineDetails[11].PrimaryClassification);             // Log header
        Assert.Equal(LineClassification.Logic, result.LineDetails[12].PrimaryClassification);             // Log detail

        // LogThenSql: Clear 前は Logic、Clear 後のみ SQL 圧縮
        Assert.Equal(LineClassification.Logic, result.LineDetails[18].PrimaryClassification);             // var sb
        Assert.Equal(LineClassification.Logic, result.LineDetails[19].PrimaryClassification);             // Start log
        Assert.Equal(LineClassification.Logic, result.LineDetails[20].PrimaryClassification);             // Step 1
        Assert.Equal(LineClassification.Logic, result.LineDetails[23].PrimaryClassification);             // sb.Clear();
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails[24].PrimaryClassification); // SELECT
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[25].PrimaryClassification);     // FROM
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[26].PrimaryClassification);     // WHERE

        Assert.Equal(2, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(5, result.Breakdown.SqlCompressedLines);
    }

    [Fact]
    public void StringBuilder_FluentClearAndSequentialSqlQueries_TrackedAsDistinctLifetimes()
    {
        var code = """
            public class Repo
            {
                public void Run()
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("SELECT Id");
                    sb.AppendLine("FROM Users");
                    Execute(sb.ToString());

                    sb.Clear().AppendLine("Audit line 1");
                    sb.AppendLine("Audit line 2");
                    Log(sb.ToString());

                    sb.Clear().AppendLine("SELECT Name");
                    sb.AppendLine("FROM Orders");
                    Execute(sb.ToString());
                }
            }
            """;

        var result = Analyze(code);
        // 1つ目のSQL: var sb (Rep) + 2 AppendLine (Comp)
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails![4].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[5].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[6].PrimaryClassification);

        // Fluent Clear 後の非SQLログ: すべて Logic
        Assert.Equal(LineClassification.Logic, result.LineDetails[9].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[10].PrimaryClassification);

        // Fluent Clear 後の2つ目のSQL: Clear().AppendLine (Rep) + AppendLine (Comp)
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails[13].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[14].PrimaryClassification);

        Assert.Equal(2, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(3, result.Breakdown.SqlCompressedLines);
    }

    [Fact]
    public void StringBuilder_ReassignmentSeparatesLifetimes_IncludingTargetTypedNew()
    {
        var code = """
            public class Repo
            {
                public void Run()
                {
                    StringBuilder sb = new();
                    sb.AppendLine("SELECT Id");
                    sb.AppendLine("FROM Users");
                    Execute(sb.ToString());

                    sb = new StringBuilder();
                    sb.AppendLine("CSV header");
                    sb.AppendLine("CSV row 1");
                    Log(sb.ToString());

                    sb = new("SELECT Name");
                    sb.AppendLine("FROM Orders");
                    Execute(sb.ToString());
                }
            }
            """;

        var result = Analyze(code);
        // 1つ目のSQL: StringBuilder sb = new() (Rep) + 2 AppendLine (Comp)
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails![4].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[5].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[6].PrimaryClassification);

        // 再代入後の非SQL CSV: すべて Logic
        Assert.Equal(LineClassification.Logic, result.LineDetails[9].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[10].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[11].PrimaryClassification);

        // target-typed new による再代入SQL: sb = new("SELECT Name") (Rep) + AppendLine (Comp)
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails[14].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[15].PrimaryClassification);

        Assert.Equal(2, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(3, result.Breakdown.SqlCompressedLines);
    }

    [Fact]
    public void StringBuilder_BranchClearAndNestedLocalFunctionOrLambda_ScopedCorrectly()
    {
        var code = """
            public class Repo
            {
                public string EarlyReturnBranchClear(bool error)
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("SELECT Id, Name");
                    sb.AppendLine("FROM Users");
                    if (error)
                    {
                        sb.Clear();
                        sb.AppendLine("Error header");
                        sb.AppendLine("Error detail");
                        return sb.ToString();
                    }
                    sb.AppendLine("WHERE Active = 1");
                    sb.AppendLine("ORDER BY Id");
                    return sb.ToString();
                }

                public void LocalFunctionAndLambdaIsolation()
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("Outer log 1");
                    sb.AppendLine("Outer log 2");
                    Log(sb.ToString());

                    string BuildSql()
                    {
                        var sb = new StringBuilder();
                        sb.AppendLine("SELECT Id");
                        sb.AppendLine("FROM Users");
                        return sb.ToString();
                    }

                    Action run = () =>
                    {
                        var sb = new StringBuilder();
                        sb.AppendLine("SELECT Name");
                        sb.AppendLine("FROM Orders");
                        Execute(sb.ToString());
                    };
                }
            }
            """;

        var result = Analyze(code);

        // EarlyReturnBranchClear:
        // 外側前半 SQL (Rep + 2 Comp)
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails![4].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[5].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[6].PrimaryClassification);
        // if (error) 内の Clear 後のエラーログは Logic のまま
        Assert.Equal(LineClassification.Logic, result.LineDetails[9].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[10].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[11].PrimaryClassification);
        // if 後の外側 SQL 継続行は引き続き SQL 圧縮されること
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails[14].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[15].PrimaryClassification);

        // LocalFunctionAndLambdaIsolation:
        // 外側の非SQLログがローカル関数・ラムダ内の同名 SQL StringBuilder に汚染されないこと
        Assert.Equal(LineClassification.Logic, result.LineDetails[21].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[22].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[23].PrimaryClassification);

        // ローカル関数内の SQL は圧縮されること
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails[28].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[29].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[30].PrimaryClassification);

        // ラムダ内の SQL も圧縮されること
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails[36].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[37].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[38].PrimaryClassification);
    }

    [Fact]
    public void StringBuilder_TopLevelStatements_ClearSeparatesSqlAndLog()
    {
        var code = """
            var sb = new StringBuilder();
            sb.AppendLine("SELECT Id");
            sb.AppendLine("FROM Users");
            Console.WriteLine(sb.ToString());

            sb.Clear();
            sb.AppendLine("Done 1");
            sb.AppendLine("Done 2");
            Console.WriteLine(sb.ToString());
            """;

        var result = Analyze(code);
        Assert.Equal(1, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(2, result.Breakdown.SqlCompressedLines);
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails![0].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[1].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[2].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[5].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[6].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[7].PrimaryClassification);
    }

    [Fact]
    public void StringBuilder_MixedAppendBeforeClearChain_ProtectsPreClearLogAndTracksPostClearSql()
    {
        var code = """
            public class Repo
            {
                public void Run()
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("log1")
                      .AppendLine("log2")
                      .Clear()
                      .AppendLine("SELECT Id")
                      .AppendLine("FROM Users");
                    sb.AppendLine("WHERE Active = 1");
                    sb.AppendLine("ORDER BY Id");
                    Execute(sb.ToString());
                }
            }
            """;

        var result = Analyze(code);
        // Append 後に Clear を含む混合チェーン自体は圧縮せず、Clear 前ログ行 (log1, log2) を Logic として保護する
        Assert.Equal(LineClassification.Logic, result.LineDetails![4].PrimaryClassification);  // var sb
        Assert.Equal(LineClassification.Logic, result.LineDetails[5].PrimaryClassification);   // sb.AppendLine("log1")
        Assert.Equal(LineClassification.Logic, result.LineDetails[6].PrimaryClassification);   // .AppendLine("log2")
        Assert.Equal(LineClassification.Logic, result.LineDetails[7].PrimaryClassification);   // .Clear()
        Assert.Equal(LineClassification.Logic, result.LineDetails[8].PrimaryClassification);   // .AppendLine("SELECT Id")
        Assert.Equal(LineClassification.Logic, result.LineDetails[9].PrimaryClassification);   // .AppendLine("FROM Users");

        // 混合チェーンの Clear 後に確立された SQL ライフタイムに続く後続ステートメントは正しく SQL 圧縮されること
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails[10].PrimaryClassification); // WHERE Active = 1
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[11].PrimaryClassification);     // ORDER BY Id
        Assert.Equal(1, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(1, result.Breakdown.SqlCompressedLines);
    }

    [Fact]
    public void StringBuilder_ThisFieldVsShadowingLocal_ResolvedSeparatelyWhileUnshadowedFieldShared()
    {
        var code = """
            public class Repo
            {
                private StringBuilder sb = new();
                private StringBuilder _shared = new();

                public void ShadowedByLocal()
                {
                    var sb = new StringBuilder();
                    this.sb = new StringBuilder("SELECT Id FROM Users");
                    sb.AppendLine("a,b");
                    sb.AppendLine("1,2");
                    Log(sb.ToString());
                }

                public void UnshadowedFieldShared()
                {
                    this._shared.AppendLine("SELECT Id");
                    _shared.AppendLine("FROM Users");
                    Execute(_shared.ToString());

                    this._shared.Clear();
                    _shared.AppendLine("Log 1");
                    _shared.AppendLine("Log 2");
                    Log(_shared.ToString());
                }
            }
            """;

        var result = Analyze(code);

        // ShadowedByLocal: this.sb への SQL 再代入が同名ローカル sb の CSV Append を汚染しないこと
        Assert.Equal(LineClassification.Logic, result.LineDetails![7].PrimaryClassification);  // var sb = new StringBuilder();
        Assert.Equal(LineClassification.Logic, result.LineDetails[8].PrimaryClassification);   // this.sb = new StringBuilder(...);
        Assert.Equal(LineClassification.Logic, result.LineDetails[9].PrimaryClassification);   // sb.AppendLine("a,b");
        Assert.Equal(LineClassification.Logic, result.LineDetails[10].PrimaryClassification);  // sb.AppendLine("1,2");

        // UnshadowedFieldShared: シャドーイングなしなら this._shared と _shared は同一フィールドライフタイムを共有
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails[16].PrimaryClassification); // this._shared.AppendLine("SELECT Id");
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[17].PrimaryClassification);     // _shared.AppendLine("FROM Users");
        Assert.Equal(LineClassification.Logic, result.LineDetails[20].PrimaryClassification);             // this._shared.Clear();
        Assert.Equal(LineClassification.Logic, result.LineDetails[21].PrimaryClassification);             // _shared.AppendLine("Log 1");
        Assert.Equal(LineClassification.Logic, result.LineDetails[22].PrimaryClassification);             // _shared.AppendLine("Log 2");

        Assert.Equal(1, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(1, result.Breakdown.SqlCompressedLines);
    }

    [Fact]
    public void StringBuilder_UnconditionalBlockClearAndReassignment_PropagatesWhileConditionalIsolated()
    {
        var code = """
            public class Repo
            {
                public void ResetInBareAndUsingBlocks()
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("SELECT Id");
                    sb.AppendLine("FROM Users");
                    {
                        Execute(sb.ToString());
                        sb.Clear();
                    }
                    sb.AppendLine("Log 1");
                    sb.AppendLine("Log 2");
                    Log(sb.ToString());

                    var sb2 = new StringBuilder();
                    sb2.AppendLine("SELECT Name");
                    sb2.AppendLine("FROM Orders");
                    using (var conn = Open())
                    {
                        Execute(conn, sb2.ToString());
                        sb2 = new StringBuilder();
                    }
                    sb2.AppendLine("Summary 1");
                    sb2.AppendLine("Summary 2");
                    Log(sb2.ToString());
                }
            }
            """;

        var result = Analyze(code);

        // sb: 無条件ブロック { sb.Clear(); } のリセットがブロック外へ引き継がれ、後続ログは Logic のまま
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails![4].PrimaryClassification); // var sb
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[5].PrimaryClassification);      // SELECT Id
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[6].PrimaryClassification);      // FROM Users
        Assert.Equal(LineClassification.Logic, result.LineDetails[11].PrimaryClassification);             // Log 1
        Assert.Equal(LineClassification.Logic, result.LineDetails[12].PrimaryClassification);             // Log 2

        // sb2: 無条件 using ブロック内の再代入がブロック外へ引き継がれ、後続サマリは Logic のまま
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails[15].PrimaryClassification); // var sb2
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[16].PrimaryClassification);     // SELECT Name
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[17].PrimaryClassification);     // FROM Orders
        Assert.Equal(LineClassification.Logic, result.LineDetails[23].PrimaryClassification);             // Summary 1
        Assert.Equal(LineClassification.Logic, result.LineDetails[24].PrimaryClassification);             // Summary 2

        Assert.Equal(2, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(4, result.Breakdown.SqlCompressedLines);
    }

    [Fact]
    public void StringBuilder_SameReceiverAppendReassignment_PreservesLifetimeAndClearStillResets()
    {
        var code = """
            public class Repo
            {
                public void Run()
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("SELECT Id");
                    sb.AppendLine("FROM Users");
                    sb = sb.AppendLine("WHERE Active = 1");
                    sb.AppendLine("ORDER BY Id");
                    sb.AppendLine("OFFSET 0 ROWS");
                    Execute(sb.ToString());

                    sb = sb.Clear().AppendLine("Log 1");
                    sb.AppendLine("Log 2");
                    Log(sb.ToString());
                }
            }
            """;

        var result = Analyze(code);
        // 同一レシーバへの AppendLine 再代入は既存 SQL ライフタイムを継続し、後続の ORDER BY / OFFSET も圧縮されること
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails![4].PrimaryClassification); // var sb
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[5].PrimaryClassification);      // SELECT Id
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[6].PrimaryClassification);      // FROM Users
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[7].PrimaryClassification);      // sb = sb.AppendLine("WHERE Active = 1");
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[8].PrimaryClassification);      // ORDER BY Id
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[9].PrimaryClassification);      // OFFSET 0 ROWS

        // Clear を含む同一レシーバ再代入は新ライフタイムへリセットされ、後続ログは Logic のまま保護されること
        Assert.Equal(LineClassification.Logic, result.LineDetails[12].PrimaryClassification); // sb = sb.Clear().AppendLine("Log 1");
        Assert.Equal(LineClassification.Logic, result.LineDetails[13].PrimaryClassification); // sb.AppendLine("Log 2");

        Assert.Equal(1, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(5, result.Breakdown.SqlCompressedLines);
    }

    [Fact]
    public void StringBuilder_MultiLineComplexConstructorArg_ProtectedAsLogic()
    {
        var code = """
            public class Repo
            {
                public void Run()
                {
                    StringBuilder sb = new();
                    sb = new StringBuilder(
                        GetHeader());
                    sb.AppendLine("SELECT Id");
                    sb.AppendLine("FROM Users");
                    Execute(sb.ToString());
                }
            }
            """;

        var result = Analyze(code);
        Assert.Equal(LineClassification.Logic, result.LineDetails![4].PrimaryClassification);             // StringBuilder sb = new();
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails[5].PrimaryClassification);  // sb = new StringBuilder(
        Assert.Equal(LineClassification.Logic, result.LineDetails[6].PrimaryClassification);              // GetHeader()); -> protected as Logic!
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[7].PrimaryClassification);      // SELECT Id
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[8].PrimaryClassification);      // FROM Users
        Assert.Equal(1, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(2, result.Breakdown.SqlCompressedLines);
    }

    [Fact]
    public void StringBuilder_MultiLineConcatConstructorArg_CompressesSimplePartsAndProtectsComplex()
    {
        var code = """
            public class Repo
            {
                public void Run(string col)
                {
                    var sb = new StringBuilder(
                        "SELECT " +
                        "Id, " +
                        col);
                    sb.AppendLine("FROM Users");
                    Execute(sb.ToString());

                    var sb2 = new StringBuilder(
                        "SELECT " +
                        GetHeader());
                    sb2.AppendLine("FROM Orders");
                    Execute(sb2.ToString());
                }
            }
            """;

        var result = Analyze(code);
        // 単純な複数行文字列 '+' 連結コンストラクタ引数は従来どおり圧縮されること
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails![4].PrimaryClassification); // var sb = new StringBuilder(
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[5].PrimaryClassification);      // "SELECT " +
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[6].PrimaryClassification);      // "Id, " +
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[7].PrimaryClassification);      // col);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[8].PrimaryClassification);      // FROM Users

        // '+' 連結内にメソッド呼び出しを含む場合、リテラル行は圧縮されメソッド呼び出し行のみ Logic として保護されること
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails[11].PrimaryClassification); // var sb2 = new StringBuilder(
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[12].PrimaryClassification);     // "SELECT " +
        Assert.Equal(LineClassification.Logic, result.LineDetails[13].PrimaryClassification);             // GetHeader());
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[14].PrimaryClassification);     // FROM Orders

        Assert.Equal(2, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(6, result.Breakdown.SqlCompressedLines);
    }
}
