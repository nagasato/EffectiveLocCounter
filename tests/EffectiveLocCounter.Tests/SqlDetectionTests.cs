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
}
