using EffectiveLocCounter.Core.Models;
using EffectiveLocCounter.Tests.TestSupport;

namespace EffectiveLocCounter.Tests.Core.Analyzers;

public sealed class SqlLiteralAndConcatTests
{
    private static FileAnalysisResult Analyze(string code, AnalysisOptions? options = null)
        => CSharpAnalyzerTestHelper.Analyze(code, options, "Repo.cs");

    [Fact]
    public void VerbatimSqlString_CompressedToOneRepresentativeLine()
    {
        var code = """
            public class Repo
            {
                public string GetSql()
                {
                    var sql = @"
                        SELECT Id, Name
                        -- 顧客マスタ取得
                        FROM 顧客マスタ
                        WHERE 削除フラグ = 0
                        ORDER BY Id";
                    return sql;
                }
            }
            """;

        var result = Analyze(code);
        Assert.Equal(1, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(5, result.Breakdown.SqlCompressedLines);
        // Logic: class, method, return sql = 3 + SqlRepresentative 1 = 4
        Assert.Equal(4, result.EffectiveLines);
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails![4].PrimaryClassification);
        for (var i = 5; i <= 9; i++)
        {
            Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[i].PrimaryClassification);
        }
    }

    [Fact]
    public void RawStringSqlAndInterpolatedSql_SimpleInterpolationCompressedComplexInterpolationProtected()
    {
        var code = """"
            public class Repo
            {
                public string Query(int id, string tenant)
                {
                    var sql = $"""
                        SELECT Id, Name
                        FROM {ResolveTable(tenant)}
                        WHERE Id = {id}
                        """;
                    return sql;
                }
            }
            """";

        var result = Analyze(code);
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails![4].PrimaryClassification); // var sql = $"""
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[5].PrimaryClassification);     // SELECT Id, Name
        Assert.Equal(LineClassification.Logic, result.LineDetails[6].PrimaryClassification);             // FROM {ResolveTable(tenant)} -> protected!
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[7].PrimaryClassification);     // WHERE Id = {id} -> simple var compressed!
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[8].PrimaryClassification);     // """;
    }

    [Fact]
    public void SqlClosingLineWithTrailingLogicArgument_ProtectedAsLogic()
    {
        var code = """
            public class Repo
            {
                public Task RunAsync(int id)
                {
                    return _db.QueryAsync(@"SELECT Id, Name
                        FROM Users
                        WHERE Id = @id", new { id = GetId(id) });
                }
            }
            """;

        var result = Analyze(code);
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails![4].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[5].PrimaryClassification);
        // Line 6 has trailing logic `new { id = GetId(id) }` -> MUST stay Logic!
        Assert.Equal(LineClassification.Logic, result.LineDetails[6].PrimaryClassification);
    }

    [Fact]
    public void PlusConcatenationSql_CompressedToOneLine()
    {
        var code = """
            public class Repo
            {
                public string Build()
                {
                    var sql = "SELECT Id, Name " +
                              "FROM Orders " +
                              "WHERE Status = @status";
                    return sql;
                }
            }
            """;

        var result = Analyze(code);
        Assert.Equal(1, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(2, result.Breakdown.SqlCompressedLines);
    }

    [Fact]
    public void WhenSqlCompressionDisabled_AllSqlLinesCountedAsLogic()
    {
        var code = """
            public class Repo
            {
                public string Q() => @"SELECT Id
                    FROM Users
                    WHERE Active = 1";
            }
            """;

        var opts = new AnalysisOptions { CompressMultiLineSqlToOneLine = false };
        var result = Analyze(code, opts);
        Assert.Equal(0, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(0, result.Breakdown.SqlCompressedLines);
        Assert.Equal(4, result.EffectiveLines); // class + 3 lines of Q()
    }

    [Fact]
    public void PlusConcatenationSql_MethodCallWithSimpleArg_ProtectedAsLogic()
    {
        var code = """
            public class Repo
            {
                public string Query(string tenant)
                {
                    var sql = "SELECT Id, Name " +
                              "FROM " + ResolveTable(tenant) + " " +
                              "WHERE Active = 1";
                    return sql;
                }
            }
            """;

        var result = Analyze(code);
        Assert.Equal(1, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(1, result.Breakdown.SqlCompressedLines);
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails![4].PrimaryClassification); // var sql = "SELECT Id, Name " +
        Assert.Equal(LineClassification.Logic, result.LineDetails[5].PrimaryClassification);             // "FROM " + ResolveTable(tenant) + " " +
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[6].PrimaryClassification);     // "WHERE Active = 1";
    }

    [Fact]
    public void PlusConcatenationSql_ZeroArgChainedTernaryArithmeticAndIndexer_ProtectedAsLogic()
    {
        var code = """
            public class Repo
            {
                public string Query(bool isAdmin, int a, int b, string[] tables)
                {
                    var sql = "SELECT Id, Name " +
                              "FROM " + GetTable() + " " +
                              "JOIN " + _repo.GetJoinTable() + " " +
                              "JOIN " + (isAdmin ? "AdminRoles" : "UserRoles") + " " +
                              "WHERE Count = " + (a + b) + " " +
                              "AND Alias = " + tables[0] + " " +
                              "AND Schema = " + GetConfig().SchemaName + " " +
                              "ORDER BY Id";
                    return sql;
                }
            }
            """;

        var result = Analyze(code);
        Assert.Equal(1, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(1, result.Breakdown.SqlCompressedLines);
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails![4].PrimaryClassification); // SELECT
        Assert.Equal(LineClassification.Logic, result.LineDetails[5].PrimaryClassification);             // GetTable()
        Assert.Equal(LineClassification.Logic, result.LineDetails[6].PrimaryClassification);             // _repo.GetJoinTable()
        Assert.Equal(LineClassification.Logic, result.LineDetails[7].PrimaryClassification);             // ternary
        Assert.Equal(LineClassification.Logic, result.LineDetails[8].PrimaryClassification);             // (a + b)
        Assert.Equal(LineClassification.Logic, result.LineDetails[9].PrimaryClassification);             // tables[0]
        Assert.Equal(LineClassification.Logic, result.LineDetails[10].PrimaryClassification);            // GetConfig().SchemaName
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[11].PrimaryClassification);    // ORDER BY Id
    }

    [Fact]
    public void PlusConcatenationSql_MultiLineComplexExpressions_AllLogicLinesProtected()
    {
        var code = """
            public class Repo
            {
                public string Query(string tenant, bool isAdmin)
                {
                    var sql = "SELECT Id, Name " +
                              "FROM " + ResolveTable(
                                  tenant,
                                  "default") + " " +
                              "WHERE Role = " + (isAdmin
                                  ? "Admin"
                                  : "User") + " " +
                              "ORDER BY Id";
                    return sql;
                }
            }
            """;

        var result = Analyze(code);
        Assert.Equal(1, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(1, result.Breakdown.SqlCompressedLines);
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails![4].PrimaryClassification); // SELECT
        Assert.Equal(LineClassification.Logic, result.LineDetails[5].PrimaryClassification);             // ResolveTable(
        Assert.Equal(LineClassification.Logic, result.LineDetails[6].PrimaryClassification);             // tenant,
        Assert.Equal(LineClassification.Logic, result.LineDetails[7].PrimaryClassification);             // "default")
        Assert.Equal(LineClassification.Logic, result.LineDetails[8].PrimaryClassification);             // (isAdmin
        Assert.Equal(LineClassification.Logic, result.LineDetails[9].PrimaryClassification);             // ? "Admin"
        Assert.Equal(LineClassification.Logic, result.LineDetails[10].PrimaryClassification);            // : "User")
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[11].PrimaryClassification);    // ORDER BY Id
    }

    [Fact]
    public void PlusConcatenationSql_ComplexExpressionOnFirstAndLastLine_ClassifiedProperly()
    {
        var code = """
            public class Repo
            {
                public string FirstLineComplex(string tenant)
                {
                    var sql = "SELECT " + ResolveColumns(tenant) + " " +
                              "FROM Users " +
                              "WHERE Active = 1";
                    return sql;
                }

                public string LastLineComplex(string tenant)
                {
                    var sql = "SELECT Id, Name " +
                              "FROM Users " +
                              "WHERE Tenant = " + ResolveTenant(tenant);
                    return sql;
                }
            }
            """;

        var result = Analyze(code);
        // FirstLineComplex: 1行目は SqlRepresentative（実効行1としてカウント）、2・3行目は SqlCompressed
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails![4].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[5].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[6].PrimaryClassification);

        // LastLineComplex: 1行目は SqlRepresentative、2行目は SqlCompressed、最終行は Logic として保護
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails[12].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[13].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[14].PrimaryClassification);
    }

    [Fact]
    public void PlusConcatenationSql_WithInterpolatedStringOperands_ProtectsComplexAndCompressesSimple()
    {
        var code = """
            public class Repo
            {
                public string Query(int id, string tenant)
                {
                    var sql = "SELECT Id, Name " +
                              $"FROM {ResolveTable(tenant)} " +
                              $"WHERE Id = {id}";
                    return sql;
                }
            }
            """;

        var result = Analyze(code);
        Assert.Equal(1, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(1, result.Breakdown.SqlCompressedLines);
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails![4].PrimaryClassification); // SELECT
        Assert.Equal(LineClassification.Logic, result.LineDetails[5].PrimaryClassification);             // $"FROM {ResolveTable(tenant)} "
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[6].PrimaryClassification);     // $"WHERE Id = {id}";
    }

    [Fact]
    public void PlusConcatenationSql_ParenthesizedAddExpressions_HandledWithoutDuplicateRepresentative()
    {
        var code = """
            public class Repo
            {
                public string OuterParen(string tenant)
                {
                    var sql = ("SELECT Id, Name " +
                               "FROM " + ResolveTable(tenant) + " " +
                               "WHERE Active = 1");
                    return sql;
                }

                public string NestedParenUnion()
                {
                    var sql = "SELECT Id, Name " +
                              ("FROM Users " +
                               "UNION ALL " +
                               "SELECT Id, Name " +
                               "FROM ArchivedUsers");
                    return sql;
                }
            }
            """;

        var result = Analyze(code);
        // OuterParen
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails![4].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[5].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[6].PrimaryClassification);

        // NestedParenUnion: 内側の括弧付き AddExpression が重複して SqlRepresentative にならないこと
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails[12].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[13].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[14].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[15].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[16].PrimaryClassification);
    }

    [Fact]
    public void PlusConcatenationSql_SimpleVariablesMembersAndLiterals_StillCompressed()
    {
        var code = """
            public class Repo
            {
                public string Query(string tableName, dynamic config)
                {
                    var sql = "SELECT Id, Name " +
                              "FROM " + tableName + " " +
                              "WHERE Schema = " + this.Schema + " " +
                              "AND Tenant = " + config.Tenant.Name + " " +
                              "AND Active = " + 1 + " " +
                              "AND Flag = " + true;
                    return sql;
                }
            }
            """;

        var result = Analyze(code);
        Assert.Equal(1, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(5, result.Breakdown.SqlCompressedLines);
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails![4].PrimaryClassification);
        for (var i = 5; i <= 9; i++)
        {
            Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[i].PrimaryClassification);
        }
    }

    [Fact]
    public void PlusConcatenationSql_QualifiedDynamicUpdate_DetectedAndProtectsMethodCall()
    {
        var code = """
            public class Repo
            {
                public string UpdateWithDboPrefix(string tableName)
                {
                    var sql = "UPDATE dbo." + tableName + " " +
                              "SET Active = 0 " +
                              "WHERE Id = @id";
                    return sql;
                }

                public string UpdateWithSchemaAndTable(string schema, string tableName)
                {
                    var sql = "UPDATE " + schema + "." + tableName + " " +
                              "SET Active = 0 " +
                              "WHERE Id = @id";
                    return sql;
                }

                public string UpdateWithMethodCall(string tenant)
                {
                    var sql = "UPDATE dbo." +
                              ResolveTable(tenant) + " " +
                              "SET Active = 0 " +
                              "WHERE Id = @id";
                    return sql;
                }

                public string UpdateWithStringBuilderCtor(string tableName)
                {
                    var sb = new StringBuilder("UPDATE dbo." + tableName + " SET Active = 0");
                    sb.AppendLine("WHERE Id = @id");
                    return sb.ToString();
                }
            }
            """;

        var result = Analyze(code);

        // UpdateWithDboPrefix
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails![4].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[5].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[6].PrimaryClassification);

        // UpdateWithSchemaAndTable
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails[12].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[13].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[14].PrimaryClassification);

        // UpdateWithMethodCall: ResolveTable(tenant) 行は Logic として保護
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails[20].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[21].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[22].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[23].PrimaryClassification);

        // UpdateWithStringBuilderCtor: コンストラクタの修飾付き UPDATE 連結が SQL 検出・圧縮されること
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails[29].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[30].PrimaryClassification);
    }

    [Fact]
    public void PlusConcatenationSql_NestedNonStringAdditionSubtree_ProtectedAsLogic()
    {
        var code = """
            public class Repo
            {
                public string Query(int a, int b, int c)
                {
                    var sql = "SELECT " +
                              (a + b + " FROM Users ") +
                              "WHERE Active = 1";
                    var sql2 = "SELECT " +
                               (a + b + c + " FROM Users ") +
                               "WHERE Active = 1";
                    var sb = new StringBuilder(a + b);
                    sb.AppendLine("SELECT Id");
                    sb.AppendLine("FROM Users");
                    return sql + sql2 + sb.ToString();
                }
            }
            """;

        var result = Analyze(code);

        // (a + b + " FROM Users ") 内の非文字列加算部分木 a + b が Logic として保護されること
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails![4].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[5].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[6].PrimaryClassification);

        // (a + b + c + " FROM Users ") 内の非文字列加算部分木 a + b + c も Logic として保護されること
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails[7].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[8].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[9].PrimaryClassification);

        // StringBuilder(a + b) の非文字列 AddExpression が無限再帰せず SQL 圧縮も正常動作すること
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails[10].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[11].PrimaryClassification);
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[12].PrimaryClassification);
    }

    [Fact]
    public void PlusConcatenationSql_ParenthesizedSimpleOperands_RemainCompressedWhileComplexProtected()
    {
        var code = """
            public class Repo
            {
                public string Query(int id, int a, int b, string tenant, dynamic config)
                {
                    var sql = "SELECT Id, Name " +
                              "FROM " + (config.Schema) + " " +
                              "WHERE Id = " + (id) + " " +
                              "AND ParentId = " + ((id)) + " " +
                              "AND Active = " + (1) + " " +
                              "AND Total = " + (a + b) + " " +
                              "AND Table = " + (ResolveTable(tenant)) + " " +
                              "ORDER BY Id";
                    return sql;
                }
            }
            """;

        var result = Analyze(code);
        Assert.Equal(1, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(5, result.Breakdown.SqlCompressedLines);
        Assert.Equal(LineClassification.SqlRepresentative, result.LineDetails![4].PrimaryClassification); // SELECT
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[5].PrimaryClassification);     // (config.Schema)
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[6].PrimaryClassification);     // (id)
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[7].PrimaryClassification);     // ((id))
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[8].PrimaryClassification);     // (1)
        Assert.Equal(LineClassification.Logic, result.LineDetails[9].PrimaryClassification);             // (a + b)
        Assert.Equal(LineClassification.Logic, result.LineDetails[10].PrimaryClassification);            // (ResolveTable(tenant))
        Assert.Equal(LineClassification.SqlCompressed, result.LineDetails[11].PrimaryClassification);    // ORDER BY Id
    }
}
