using EffectiveLocCounter.Core.Analyzers.CSharp;
using EffectiveLocCounter.Core.Models;
using EffectiveLocCounter.Tests.TestSupport;

namespace EffectiveLocCounter.Tests.Core.Analyzers;

public sealed class SqlTextDetectorTests
{
    private static FileAnalysisResult Analyze(string code, AnalysisOptions? options = null)
        => CSharpAnalyzerTestHelper.Analyze(code, options, "Repo.cs");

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
    public void EnglishProseWithAtColonEmailOrUriTokens_NotFalsePositivelyDetectedInCSharpStrings()
    {
        var code = """"
            public class ContactMessages
            {
                public string NonInterpolatedWithEmailMentionAndColonTokens() => """
                    Please select an option from the list below.
                    Contact user@example.com or @admin (status:open, from:admin, 09:00).
                    """;

                public string InterpolatedWithFromColon(string user) => $"""
                    Select an option for {user}
                    from the menu (from:admin).
                    """;

                public string InterpolatedWithFromEmail(string user) => $"""
                    Select an option for {user}
                    from the menu (from@example.com).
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

    [Theory]
    [InlineData("Please select an option from the list.\nContact user@example.com for help.")]
    [InlineData("Please select a channel from the list.\nUse mailto:admin or visit https://example.com for urgent issues.")]
    [InlineData("Please select a reviewer from the list\nand ping @admin (status:open, from:admin, 09:00).")]
    [InlineData("Select an option\nfrom the list (contact: user@example.com, @support, mailto:support).")]
    [InlineData("Please select an option from {0:N0} items\nlisted below.")]
    [InlineData("Select an option\nfrom the menu (from:admin).")]
    [InlineData("Select an option\nfrom the menu (from@example.com).")]
    [InlineData("Select an option\nfrom the menu (support@menu.com).")]
    [InlineData("Please select an option\nfrom https://menu.example.com.")]
    [InlineData("Select items (from:admin)\nfor the release.")]
    [InlineData("Select items\ncontact from@example.com")]
    [InlineData("Select one.\nChoose from the list.")]
    [InlineData("select:foo\nfrom Users")]
    [InlineData("select@example.com\nfrom Users")]
    public void IsSqlText_EnglishProseWithAtColonEmailOrUriTokens_ReturnsFalse(string text)
    {
        Assert.False(SqlBlockDetector.IsSqlText(text));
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

                public string InterpolatedQualifiedColumn(string col) => $"""
                    SELECT a.{col}
                    FROM Users a
                    """;

                public string ParameterizedWithAt() => """
                    SELECT Id, Name
                    FROM Users
                    WHERE Id = @id
                    """;
            }
            """";

        var result = Analyze(code);
        Assert.Equal(6, result.Breakdown.SqlRepresentativeLines);
        Assert.True(result.Breakdown.SqlCompressedLines > 0);
    }

    [Theory]
    [InlineData("SELECT Id, Name\nFROM Users\nWHERE Id = @id")]
    [InlineData("SELECT Id, Name\nFROM Users\nWHERE Id = :id")]
    [InlineData("SELECT @a, @b\nFROM Dual")]
    [InlineData("SELECT :a, :b\nFROM Dual")]
    [InlineData("-- header comment\nSELECT Id\nFROM Users")]
    [InlineData("/* block comment */\n(SELECT Id\nFROM Users)")]
    [InlineData("SELECT a.Id, a.Name\nFROM Users a")]
    [InlineData("SELECT a.Id, a.Name\nFROM Users a\nWHERE a.Active = 1")]
    [InlineData("SELECT 'Value from the cache', Id\nFROM Users")]
    [InlineData("DECLARE @name NVARCHAR(100);\nSELECT @name = Name\nFROM Users")]
    [InlineData("SET @count = (SELECT COUNT(Id)\nFROM Users)")]
    [InlineData("SELECT a, @b\nFROM Users")]
    [InlineData("SELECT a , @b\nFROM Users")]
    [InlineData("SELECT a, b\nFROM Users")]
    [InlineData("SELECT a AS Value, @b\nFROM Users")]
    [InlineData("SELECT a. __expr__ \nFROM Users a")]
    [InlineData("IF @enabled = 1\nSELECT Id\nFROM Users")]
    [InlineData("SELECT t.Id\nFROM a t")]
    [InlineData("SELECT Id\nFROM a t")]
    [InlineData("SELECT tbl.Id\nFROM a tbl")]
    [InlineData("SELECT Id\nFROM a tbl")]
    [InlineData("SELECT Id\nFROM a WITH (NOLOCK)")]
    [InlineData("SELECT @id\nFROM a results")]
    [InlineData("SELECT Id\nFROM(SELECT 1) s")]
    [InlineData("SELECT Id\nFROM[Users]")]
    [InlineData("SELECT Id\nFROM @tableVar")]
    public void IsSqlText_GenuineParameterizedAndEdgeCaseSql_ReturnsTrue(string sql)
    {
        Assert.True(SqlBlockDetector.IsSqlText(sql));
    }
}
