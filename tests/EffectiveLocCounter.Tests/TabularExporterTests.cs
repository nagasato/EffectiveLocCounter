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

        var csv = TabularExporter.ExportToString(files, new ExportSettings { Format = ExportFormat.Csv });
        var csvLines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("フォルダパス,ファイル名,全体行数,実質ロジック行数", csvLines[0]);
        Assert.Equal("\"Dir,With\"\"Comma\",File\tName.cs,10,6", csvLines[1]);

        var tsv = TabularExporter.ExportToString(files, new ExportSettings { Format = ExportFormat.Tsv });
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
            TabularExporter.ExportToFile(files, new ExportSettings { UseUtf8BomForFile = true }, bomPath);
            var bomBytes = File.ReadAllBytes(bomPath);
            Assert.True(bomBytes.Length >= 3);
            Assert.Equal(0xEF, bomBytes[0]);
            Assert.Equal(0xBB, bomBytes[1]);
            Assert.Equal(0xBF, bomBytes[2]);

            TabularExporter.ExportToFile(files, new ExportSettings { UseUtf8BomForFile = false }, noBomPath);
            var noBomBytes = File.ReadAllBytes(noBomPath);
            Assert.False(noBomBytes.Length >= 3 && noBomBytes[0] == 0xEF && noBomBytes[1] == 0xBB && noBomBytes[2] == 0xBF);

            var str = TabularExporter.ExportToString(files, new ExportSettings { UseUtf8BomForFile = true });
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

            var csv = TabularExporter.ExportToString(files, new ExportSettings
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
}
