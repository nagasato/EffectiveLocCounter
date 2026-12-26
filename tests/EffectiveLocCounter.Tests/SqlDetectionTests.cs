using EffectiveLocCounter.Core.Analyzers.CSharp;
using EffectiveLocCounter.Core.Models;

namespace EffectiveLocCounter.Tests;

public sealed class SqlDetectionTests
{
    private readonly CSharpLineAnalyzer _analyzer = new();

    private FileAnalysisResult Analyze(string code, AnalysisOptions? options = null)
    {
        var opts = options ?? new AnalysisOptions();
        var result = _analyzer.Analyze("/repo/Repo.cs", "/repo", code, "UTF-8", opts, includeLineDetails: true);
        SourceLineAndBasicTests.AssertInvariants(result, opts);
        return result;
    }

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
    public void AdvancedSqlDialectsAndInlineBlockComment_DetectedAccurately()
    {
        Assert.True(SqlBlockDetector.IsSqlText("SELECT/*x*/Id FROM/*y*/Users"));
        Assert.True(SqlBlockDetector.IsSqlText("UPDATE TOP (100) Orders SET Status = 1 WHERE Id = @id"));
        Assert.True(SqlBlockDetector.IsSqlText("DELETE o FROM Orders o WHERE o.Expired = 1"));
        Assert.True(SqlBlockDetector.IsSqlText("WITH RECURSIVE cte (Id, ParentId) AS (SELECT Id, ParentId FROM Nodes) SELECT * FROM cte"));
        Assert.True(SqlBlockDetector.IsSqlText("MERGE INTO Target t USING Source s ON t.Id = s.Id WHEN MATCHED THEN UPDATE SET t.Name = s.Name"));
        Assert.True(SqlBlockDetector.IsSqlText("CREATE OR REPLACE VIEW ActiveUsers AS SELECT Id FROM Users"));
    }

    [Fact]
    public void EnglishProseMessages_NotFalsePositivelyDetectedAsSql()
    {
        var code = """
            public class Messages
            {
                public string Help() => @"Please select a certificate from the store
            as your default signing key before continuing.";

                public string Prompt() => @"Select an option
            from the list below.";
            }
            """;

        var result = Analyze(code);
        Assert.Equal(0, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(0, result.Breakdown.SqlCompressedLines);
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
    public void InterpolatedEnglishProseMessages_NotFalsePositivelyDetectedAsSql()
    {
        var code = """"
            public class Messages
            {
                public string RawPleaseSelect(string userName) => $"""
                    Please select an option for {userName}
                    from the list below.
                    """;

                public string RawLeadingSelectProse(string userName) => $"""
                    Select an option for {userName}
                    from the list below.
                    """;

                public string VerbatimInterpolated(string userName) => $@"Please select an item for {userName}
            from your saved list.";

                public string ConcatInterpolated(string userName) =>
                    $"Please select an option for {userName} " +
                    "from the list below.";

                public string BuilderInterpolated(string userName)
                {
                    var sb = new StringBuilder();
                    sb.AppendLine($"Please select an option for {userName}");
                    sb.AppendLine("from the list below.");
                    return sb.ToString();
                }
            }
            """";

        var result = Analyze(code);
        Assert.Equal(0, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(0, result.Breakdown.SqlCompressedLines);
    }

    [Fact]
    public void NonInterpolatedEnglishProseWithEmailUriMentionOrColonTokens_NotFalsePositivelyDetectedAsSql()
    {
        var code = """"
            public class ContactMessages
            {
                public string WithEmail() => """
                    Please select an option from the list below.
                    Contact user@example.com for support.
                    """;

                public string WithUriScheme() => """
                    Please select a contact method from the list below.
                    Email mailto:admin or visit https://example.com for help.
                    """;

                public string WithMentionAndColonTokens() => """
                    Please select a reviewer from the list below
                    and ping @admin (status:open, from:admin, 09:00).
                    """;

                public string LeadingSelectWithEmailAndMention() => """
                    Select an option from the list below.
                    Contact user@example.com or @admin (mailto:support).
                    """;

                public string FormatWithColonSpecifier(int count)
                {
                    var sb = new StringBuilder();
                    sb.AppendFormat("Please select an option from {0:N0} items", count);
                    sb.AppendLine(" listed below.");
                    return sb.ToString();
                }
            }
            """";

        var result = Analyze(code);
        Assert.Equal(0, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(0, result.Breakdown.SqlCompressedLines);
    }

    [Fact]
    public void IsSqlText_EnglishProseWithAtOrColonTokens_ReturnsFalse()
    {
        Assert.False(SqlBlockDetector.IsSqlText("Please select an option from the list.\nContact user@example.com for help."));
        Assert.False(SqlBlockDetector.IsSqlText("Please select a channel from the list.\nUse mailto:admin for urgent issues."));
        Assert.False(SqlBlockDetector.IsSqlText("Please select a reviewer from the list\nand ping @admin (status:open, 09:00)."));
        Assert.False(SqlBlockDetector.IsSqlText("Select an option\nfrom the list (contact: user@example.com, @support)."));
        Assert.False(SqlBlockDetector.IsSqlText("Please select an option from {0:N0} items\nlisted below."));
    }

    [Fact]
    public void InterpolatedAndParameterizedSql_StillDetectedAndCompressedAccurately()
    {
        var code = """"
            public class Queries
            {
                public string InterpolatedWithWhere(string tableName) => $"""
                    SELECT Id, Name
                    FROM {tableName}
                    WHERE Active = 1
                    """;

                public string InterpolatedWithoutWhere(string col) => $"""
                    SELECT {col}
                    FROM Users
                    """;

                public string VerbatimInterpolatedSelectStar(int id) => $@"SELECT *
                    FROM Users
                    WHERE Id = {id}";

                public string InterpolatedUpdate(string tableName, int id) => $"""
                    UPDATE {tableName}
                    SET Active = 0
                    WHERE Id = {id}
                    """;

                public string ParameterizedWithAt() => """
                    SELECT Id, Name
                    FROM Users
                    WHERE Id = @id
                    """;

                public string ParameterizedWithColon() => """
                    SELECT Id, Name
                    FROM Users
                    WHERE Id = :id
                    """;

                public string StandaloneSelectParams() => """
                    SELECT @a, @b
                    FROM Dual
                    """;
            }
            """";

        var result = Analyze(code);
        Assert.Equal(7, result.Breakdown.SqlRepresentativeLines);
        Assert.True(result.Breakdown.SqlCompressedLines > 0);
    }

    [Fact]
    public void IsSqlText_GenuineParameterizedAndEdgeCaseSql_ReturnsTrue()
    {
        Assert.True(SqlBlockDetector.IsSqlText("SELECT Id, Name\nFROM Users\nWHERE Id = @id"));
        Assert.True(SqlBlockDetector.IsSqlText("SELECT Id, Name\nFROM Users\nWHERE Id = :id"));
        Assert.True(SqlBlockDetector.IsSqlText("SELECT @a, @b\nFROM Dual"));
        Assert.True(SqlBlockDetector.IsSqlText("SELECT :a, :b\nFROM Dual"));
        Assert.True(SqlBlockDetector.IsSqlText("-- header comment\nSELECT Id\nFROM Users"));
        Assert.True(SqlBlockDetector.IsSqlText("/* block comment */\n(SELECT Id\nFROM Users)"));
        Assert.True(SqlBlockDetector.IsSqlText("SELECT a.Id, a.Name\nFROM Users a"));
        Assert.True(SqlBlockDetector.IsSqlText("SELECT a.Id, a.Name\nFROM Users a\nWHERE a.Active = 1"));
        Assert.True(SqlBlockDetector.IsSqlText("SELECT 'Value from the cache', Id\nFROM Users"));
        Assert.True(SqlBlockDetector.IsSqlText("DECLARE @name NVARCHAR(100);\nSELECT @name = Name\nFROM Users"));
        Assert.True(SqlBlockDetector.IsSqlText("SET @count = (SELECT COUNT(Id)\nFROM Users)"));
    }

    [Fact]
    public void ReviewRegressions_ProjectionCommasAndImplicitAliases_DetectedAsSql()
    {
        // Projection-list commas, AS aliases, and interpolated qualifier dots after determiner-homograph column names
        Assert.True(SqlBlockDetector.IsSqlText("SELECT a, @b\nFROM Users"));
        Assert.True(SqlBlockDetector.IsSqlText("SELECT a , @b\nFROM Users"));
        Assert.True(SqlBlockDetector.IsSqlText("SELECT a, b\nFROM Users"));
        Assert.True(SqlBlockDetector.IsSqlText("SELECT a AS Value, @b\nFROM Users"));
        Assert.True(SqlBlockDetector.IsSqlText("SELECT a. __expr__ \nFROM Users a"));

        // Contextual IF @var batch signal
        Assert.True(SqlBlockDetector.IsSqlText("IF @enabled = 1\nSELECT Id\nFROM Users"));

        // FROM clauses with implicit aliases and table hints
        Assert.True(SqlBlockDetector.IsSqlText("SELECT t.Id\nFROM a t"));
        Assert.True(SqlBlockDetector.IsSqlText("SELECT Id\nFROM a t"));
        Assert.True(SqlBlockDetector.IsSqlText("SELECT tbl.Id\nFROM a tbl"));
        Assert.True(SqlBlockDetector.IsSqlText("SELECT Id\nFROM a tbl"));
        Assert.True(SqlBlockDetector.IsSqlText("SELECT Id\nFROM a WITH (NOLOCK)"));
        Assert.True(SqlBlockDetector.IsSqlText("SELECT @id\nFROM a results"));

        // Valid SQL FROM syntax variants remain detected
        Assert.True(SqlBlockDetector.IsSqlText("SELECT Id\nFROM(SELECT 1) s"));
        Assert.True(SqlBlockDetector.IsSqlText("SELECT Id\nFROM[Users]"));
        Assert.True(SqlBlockDetector.IsSqlText("SELECT Id\nFROM @tableVar"));

        var code = """"
            public class EdgeQueries
            {
                public string ProjectionComma() => """
                    SELECT a, @b
                    FROM Users
                    """;

                public string InterpolatedQualifiedColumn(string col) => $"""
                    SELECT a.{col}
                    FROM Users a
                    """;

                public string ProjectionAsAlias() => """
                    SELECT a AS Value, @b
                    FROM Users
                    """;

                public string IfParameterBatch() => """
                    IF @enabled = 1
                    SELECT Id
                    FROM Users
                    """;

                public string ImplicitSingleLetterAlias() => """
                    SELECT t.Id
                    FROM a t
                    """;

                public string ImplicitMultiLetterAlias() => """
                    SELECT Id
                    FROM a tbl
                    """;

                public string TableHintNoLock() => """
                    SELECT Id
                    FROM a WITH (NOLOCK)
                    """;
            }
            """";

        var result = Analyze(code);
        Assert.Equal(7, result.Breakdown.SqlRepresentativeLines);
        Assert.True(result.Breakdown.SqlCompressedLines > 0);
    }

    [Fact]
    public void ReviewRegressions_FromColonEmailTokensAndProse_NotDetectedAsSql()
    {
        Assert.False(SqlBlockDetector.IsSqlText("Select an option\nfrom the menu (from:admin)."));
        Assert.False(SqlBlockDetector.IsSqlText("Select an option\nfrom the menu (from@example.com)."));
        Assert.False(SqlBlockDetector.IsSqlText("Select an option\nfrom the menu (support@menu.com)."));
        Assert.False(SqlBlockDetector.IsSqlText("Please select an option\nfrom https://menu.example.com."));
        Assert.False(SqlBlockDetector.IsSqlText("Select items (from:admin)\nfor the release."));
        Assert.False(SqlBlockDetector.IsSqlText("Select items\ncontact from@example.com"));
        Assert.False(SqlBlockDetector.IsSqlText("Select one.\nChoose from the list."));
        Assert.False(SqlBlockDetector.IsSqlText("select:foo\nfrom Users"));
        Assert.False(SqlBlockDetector.IsSqlText("select@example.com\nfrom Users"));

        var code = """"
            public class ProseWithFromTokens
            {
                public string WithFromColon(string user) => $"""
                    Select an option for {user}
                    from the menu (from:admin).
                    """;

                public string WithFromEmail(string user) => $"""
                    Select an option for {user}
                    from the menu (from@example.com).
                    """;

                public string WithSupportEmail() => """
                    Select an option
                    from the menu (support@menu.com).
                    """;

                public string WithUrlHostname() => """
                    Please select an option
                    from https://menu.example.com.
                    """;

                public string OnlyFromColon() => """
                    Select items (from:admin)
                    for the release.
                    """;

                public string OnlyFromEmail() => """
                    Select items
                    contact from@example.com
                    """;

                public string SentencePeriodProse() => """
                    Select one.
                    Choose from the list.
                    """;
            }
            """";

        var result = Analyze(code);
        Assert.Equal(0, result.Breakdown.SqlRepresentativeLines);
        Assert.Equal(0, result.Breakdown.SqlCompressedLines);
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
