using EffectiveLocCounter.Core.Analyzers.CSharp;
using EffectiveLocCounter.Core.Models;

namespace EffectiveLocCounter.Tests;

public sealed class SourceLineAndBasicTests
{
    private readonly CSharpLineAnalyzer _analyzer = new();

    private FileAnalysisResult Analyze(string code, AnalysisOptions? options = null, string fileName = "Sample.cs")
    {
        var opts = options ?? new AnalysisOptions();
        var result = _analyzer.Analyze($"/repo/{fileName}", "/repo", code, "UTF-8", opts, includeLineDetails: true);
        AssertInvariants(result, opts);
        return result;
    }

    internal static void AssertInvariants(FileAnalysisResult result, AnalysisOptions options)
    {
        Assert.Equal(result.TotalLines, result.EffectiveLines + result.Breakdown.TotalExcluded);
        Assert.Equal(result.EffectiveLines, result.Breakdown.LogicLines + result.Breakdown.SqlRepresentativeLines);

        if (result.LineDetails is not null)
        {
            Assert.Equal(result.TotalLines, result.LineDetails.Count);
            Assert.Equal(result.EffectiveLines, result.LineDetails.Count(l => l.IsCounted));
        }

        if (!options.ExcludeBlankLines) Assert.Equal(0, result.Breakdown.BlankLines);
        if (!options.ExcludeComments) Assert.Equal(0, result.Breakdown.CommentLines);
        if (!options.ExcludeSymbolOnlyLines) Assert.Equal(0, result.Breakdown.SymbolOnlyLines);
        if (!options.ExcludeUsingDirectives) Assert.Equal(0, result.Breakdown.UsingDirectiveLines);
        if (!options.ExcludePreprocessorDirectives) Assert.Equal(0, result.Breakdown.PreprocessorDirectiveLines);
        if (!options.CompressMultiLineSqlToOneLine)
        {
            Assert.Equal(0, result.Breakdown.SqlRepresentativeLines);
            Assert.Equal(0, result.Breakdown.SqlCompressedLines);
        }
    }

    [Fact]
    public void EmptyFile_HasZeroTotalAndEffectiveLines()
    {
        var result = Analyze("");
        Assert.Equal(0, result.TotalLines);
        Assert.Equal(0, result.EffectiveLines);
        Assert.Equal(0, result.Breakdown.BlankLines);
    }

    [Fact]
    public void TrailingNewLine_DoesNotCreatePhantomExtraLine()
    {
        var withCrlf = Analyze("int x = 1;\r\n");
        var withLf = Analyze("int x = 1;\n");
        var withoutNewLine = Analyze("int x = 1;");

        foreach (var r in new[] { withCrlf, withLf, withoutNewLine })
        {
            Assert.Equal(1, r.TotalLines);
            Assert.Equal(1, r.EffectiveLines);
            Assert.Equal(0, r.Breakdown.BlankLines);
        }

        // 末尾改行が2つある場合は2行目（実際の空行）のみ1行として計上
        var twoNewLines = Analyze("int x = 1;\r\n\r\n");
        Assert.Equal(2, twoNewLines.TotalLines);
        Assert.Equal(1, twoNewLines.EffectiveLines);
        Assert.Equal(1, twoNewLines.Breakdown.BlankLines);
    }

    [Fact]
    public void MixedLineEndings_CountedAccurately()
    {
        var code = "var a = 1;\r\nvar b = 2;\nvar c = 3;\rvar d = 4;";
        var result = Analyze(code);
        Assert.Equal(4, result.TotalLines);
        Assert.Equal(4, result.EffectiveLines);
    }

    [Fact]
    public void CommentsAndInlineComments_HandledCorrectly()
    {
        var code = """
            // single line comment
            /* multi line
               comment */
            /// <summary>xml doc</summary>
            var total = price * qty; // inline comment must stay counted
            /* comment line 1
               comment line 2 */ var x = 1;
            """;

        var result = Analyze(code);
        Assert.Equal(7, result.TotalLines);
        Assert.Equal(2, result.EffectiveLines);
        Assert.Equal(5, result.Breakdown.CommentLines);
        Assert.Equal(LineClassification.Logic, result.LineDetails![4].PrimaryClassification);
        Assert.Equal(LineClassification.Comment, result.LineDetails[5].PrimaryClassification);
        Assert.Equal(LineClassification.Logic, result.LineDetails[6].PrimaryClassification);
    }

    [Fact]
    public void UsingDirectivesExcluded_UsingStatementsAndUsingVarPreserved()
    {
        var code = """
            global using System;
            using static System.Math;
            using MyList = System.Collections.Generic.List<int>;
            using System.IO;

            public class Runner
            {
                public void Run(string path)
                {
                    using var stream = File.OpenRead(path);
                    using (var reader = new StreamReader(stream))
                    {
                        Console.WriteLine(reader.ReadToEnd());
                    }
                }
            }
            """;

        var result = Analyze(code);
        Assert.Equal(4, result.Breakdown.UsingDirectiveLines);
        Assert.Equal(LineClassification.Logic, result.LineDetails![9].PrimaryClassification);  // using var stream
        Assert.Equal(LineClassification.Logic, result.LineDetails[10].PrimaryClassification); // using (var reader
        Assert.Equal(5, result.EffectiveLines); // class, method, using var, using (...), Console.WriteLine
    }

    [Fact]
    public void DisabledExclusionRules_CountLinesAsEffectiveLogic()
    {
        var code = """
            using System;

            // comment line
            public class C
            {
                public void M()
                {
                    var x = 1;
                }
            }
            """;

        var allOff = new AnalysisOptions
        {
            ExcludeBlankLines = false,
            ExcludeComments = false,
            ExcludeSymbolOnlyLines = false,
            ExcludeUsingDirectives = false,
            ExcludePreprocessorDirectives = false
        };

        var result = Analyze(code, allOff);
        Assert.Equal(10, result.TotalLines);
        Assert.Equal(10, result.EffectiveLines);
        Assert.Equal(0, result.Breakdown.TotalExcluded);
    }

    [Fact]
    public void NonSqlMultiLineRawString_SubsequentLinesCountedAsLogic()
    {
        var code = """"
            public class Template
            {
                public string Json() => """
                    {
                        "name": "sample",
                        "active": true
                    }
                    """;
            }
            """";

        var result = Analyze(code);
        // class (1) + method + 5 lines of non-SQL JSON raw string = 7 logic lines
        Assert.Equal(7, result.EffectiveLines);
        Assert.Equal(0, result.Breakdown.BlankLines);
        Assert.Equal(0, result.Breakdown.CommentLines);
    }

    [Fact]
    public void SyntaxErrors_DoNotCrashAndReportWarning()
    {
        var broken = """
            public class Broken
            {
                public void M(
                {
                    var x = ;
                }
            """;

        var result = Analyze(broken);
        Assert.NotNull(result.ParseWarning);
        Assert.Equal(6, result.TotalLines);
    }
}
