using System.Globalization;
using System.Text;
using EffectiveLocCounter.Core.IO;
using EffectiveLocCounter.Core.Models;

namespace EffectiveLocCounter.Tests;

public sealed class TabularExporterTests
{
    private static FileAnalysisResult SampleFile(string relFolder, string fullFolder, string name, int total, int effective) => new()
    {
        FullPath = Path.Combine(fullFolder, name),
        RelativeFolderPath = relFolder,
        FullFolderPath = fullFolder,
        FileName = name,
        DetectedEncoding = "UTF-8",
        TotalLines = total,
        EffectiveLines = effective,
        Breakdown = new LineBreakdown
        {
            LogicLines = effective,
            CommentLines = total - effective
        }
    };

    [Fact]
    public void CsvAndTsvEscaping_HandlesCommasQuotesTabsAndNewlines()
    {
        var files = new[]
        {
            SampleFile("Dir,With\"Comma", "/root/Dir,With\"Comma", "File\tName.cs", 10, 6)
        };

        var exporter = new TabularExporter();
        var csv = exporter.ExportToString(files, new ExportSettings { Format = ExportFormat.Csv });
        var csvLines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("フォルダパス,ファイル名,全体行数,実質ロジック行数", csvLines[0]);
        Assert.Equal("\"Dir,With\"\"Comma\",File\tName.cs,10,6", csvLines[1]);

        var tsv = exporter.ExportToString(files, new ExportSettings { Format = ExportFormat.Tsv });
        var tsvLines = tsv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("フォルダパス\tファイル名\t全体行数\t実質ロジック行数", tsvLines[0]);
        Assert.Equal("\"Dir,With\"\"Comma\"\t\"File\tName.cs\"\t10\t6", tsvLines[1]);
    }

    [Fact]
    public void ExportToFile_RespectsUtf8BomSetting_AndStringExportHasNoBom()
    {
        var files = new[] { SampleFile(".", "/root", "Program.cs", 10, 5) };
        var bomPath = Path.Combine(Path.GetTempPath(), $"eloc_bom_{Guid.NewGuid():N}.tsv");
        var noBomPath = Path.Combine(Path.GetTempPath(), $"eloc_nobom_{Guid.NewGuid():N}.tsv");

        try
        {
            var exporter = new TabularExporter();
            exporter.ExportToFile(files, new ExportSettings { UseUtf8BomForFile = true }, bomPath);
            var bomBytes = File.ReadAllBytes(bomPath);
            Assert.True(bomBytes.Length >= 3);
            Assert.Equal(0xEF, bomBytes[0]);
            Assert.Equal(0xBB, bomBytes[1]);
            Assert.Equal(0xBF, bomBytes[2]);

            exporter.ExportToFile(files, new ExportSettings { UseUtf8BomForFile = false }, noBomPath);
            var noBomBytes = File.ReadAllBytes(noBomPath);
            Assert.False(noBomBytes.Length >= 3 && noBomBytes[0] == 0xEF && noBomBytes[1] == 0xBB && noBomBytes[2] == 0xBF);

            var str = exporter.ExportToString(files, new ExportSettings { UseUtf8BomForFile = true });
            Assert.False(str.StartsWith('\uFEFF'));
        }
        finally
        {
            if (File.Exists(bomPath)) File.Delete(bomPath);
            if (File.Exists(noBomPath)) File.Delete(noBomPath);
        }
    }

    [Fact]
    public void BreakdownAndTotalRow_InvariantCultureUnderGermanLocale()
    {
        var files = new[]
        {
            SampleFile("A", "/root/A", "One.cs", 30, 14),
            SampleFile("B", "/root/B", "Two.cs", 70, 33)
        };

        var prevCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            var csv = new TabularExporter().ExportToString(files, new ExportSettings
            {
                Format = ExportFormat.Csv,
                UseFullPath = true,
                IncludeBreakdownColumns = true,
                IncludeTotalRow = true
            });

            var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(4, lines.Length); // header + 2 rows + TOTAL
            // 14/30 = 46.7% (ピリオド固定、カンマにならないためCSV列数が崩れない)
            Assert.Contains("/root/A,One.cs,30,14,46.7,", lines[1]);
            Assert.Contains(",TOTAL,100,47,47.0,", lines[3]);
            Assert.Equal(lines[0].Split(',').Length, lines[1].Split(',').Length);
            Assert.Equal(lines[0].Split(',').Length, lines[3].Split(',').Length);
        }
        finally
        {
            CultureInfo.CurrentCulture = prevCulture;
        }
    }

    [Fact]
    public void BreakdownColumns_OrderHeadersAndInvariantsMatchSpecification()
    {
        var files = new[]
        {
            new FileAnalysisResult
            {
                FullPath = "/root/Sql/Repo.cs",
                RelativeFolderPath = "Sql",
                FullFolderPath = "/root/Sql",
                FileName = "Repo.cs",
                DetectedEncoding = "UTF-8 (BOM)",
                TotalLines = 123,
                EffectiveLines = 15,
                Breakdown = new LineBreakdown
                {
                    LogicLines = 12,
                    SqlRepresentativeLines = 3,
                    AutoGeneratedFileLines = 1,
                    BlankLines = 2,
                    SymbolOnlyLines = 3,
                    CommentLines = 4,
                    UsingDirectiveLines = 5,
                    PreprocessorDirectiveLines = 6,
                    SqlCompressedLines = 7,
                    DiBoilerplateLines = 8,
                    NamespaceDeclarationLines = 9,
                    AttributeLines = 10,
                    InterfaceDeclarationLines = 11,
                    EnumDeclarationLines = 12,
                    RecordDeclarationLines = 13,
                    AutoPropertyLines = 14,
                    FieldOrConstantLines = 3
                }
            },
            new FileAnalysisResult
            {
                FullPath = "/root/App/Service.cs",
                RelativeFolderPath = "App",
                FullFolderPath = "/root/App",
                FileName = "Service.cs",
                DetectedEncoding = "Shift_JIS",
                TotalLines = 30,
                EffectiveLines = 10,
                Breakdown = new LineBreakdown
                {
                    LogicLines = 8,
                    SqlRepresentativeLines = 2,
                    SqlCompressedLines = 6,
                    CommentLines = 5,
                    BlankLines = 4,
                    UsingDirectiveLines = 3,
                    SymbolOnlyLines = 2
                }
            }
        };

        string[] expectedHeaders =
        [
            "フォルダパス",
            "ファイル名",
            "全体行数",
            "実質ロジック行数",
            "実質率(%)",
            "通常ロジック",
            "SQL代表(1行)",
            "自動生成",
            "空行",
            "記号のみ",
            "コメント",
            "using句",
            "プリプロセッサ",
            "SQL圧縮",
            "DIボイラープレート",
            "namespace",
            "属性",
            "interface",
            "enum",
            "record",
            "自動プロパティ",
            "定数・フィールド",
            "文字コード"
        ];

        var tsv = new TabularExporter().ExportToString(files, new ExportSettings
        {
            Format = ExportFormat.Tsv,
            IncludeBreakdownColumns = true,
            IncludeTotalRow = true
        });

        var lines = tsv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, lines.Length);

        var headerCols = lines[0].Split('\t');
        Assert.Equal(23, headerCols.Length);
        Assert.Equal(expectedHeaders, headerCols);

        var row1 = lines[1].Split('\t');
        Assert.Equal(
            [
                "Sql", "Repo.cs", "123", "15", "12.2",
                "12", "3",
                "1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "11", "12", "13", "14", "3",
                "UTF-8 (BOM)"
            ],
            row1);

        var row2 = lines[2].Split('\t');
        Assert.Equal("Shift_JIS", row2[22]);

        var totalRow = lines[3].Split('\t');
        Assert.Equal(
            [
                "", "TOTAL", "153", "25", "16.3",
                "20", "5",
                "1", "6", "5", "9", "8", "6", "13", "8", "9", "10", "11", "12", "13", "14", "3",
                ""
            ],
            totalRow);

        // 全データ行と TOTAL 行で内訳不変条件が成立すること
        foreach (var cols in new[] { row1, row2, totalRow })
        {
            Assert.Equal(23, cols.Length);
            var total = int.Parse(cols[2], CultureInfo.InvariantCulture);
            var effective = int.Parse(cols[3], CultureInfo.InvariantCulture);
            var countedSum = cols[5..7].Sum(static s => int.Parse(s, CultureInfo.InvariantCulture));
            var excludedSum = cols[7..22].Sum(static s => int.Parse(s, CultureInfo.InvariantCulture));

            Assert.Equal(effective, countedSum);
            Assert.Equal(total - effective, excludedSum);
            Assert.Equal(total, countedSum + excludedSum);
        }
    }
}
