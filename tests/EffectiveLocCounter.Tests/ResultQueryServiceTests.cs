using EffectiveLocCounter.Core.IO;
using EffectiveLocCounter.Core.Models;
using EffectiveLocCounter.Core.Presets;
using EffectiveLocCounter.Core.Services;

namespace EffectiveLocCounter.Tests;

public sealed class ResultQueryServiceTests
{
    [Fact]
    public void FilterByKeyword_MatchesFileNameAndFolderCaseInsensitive()
    {
        var files = new[]
        {
            MakeFile("Services/Order", "OrderService.cs", 100, 40),
            MakeFile("Repositories", "CustomerRepo.cs", 80, 30),
            MakeFile(".", "Program.cs", 20, 10)
        };

        Assert.Single(ResultQueryService.FilterByKeyword(files, "order"));
        Assert.Single(ResultQueryService.FilterByKeyword(files, "REPO"));
        Assert.Equal(3, ResultQueryService.FilterByKeyword(files, "   ").Count);
    }

    [Fact]
    public void ComputeMetrics_CalculatesTotalsAndReductionRatio()
    {
        var files = new[]
        {
            MakeFile("A", "One.cs", 100, 40),
            MakeFile("B", "Two.cs", 100, 60)
        };

        var metrics = ResultQueryService.ComputeMetrics(files);
        Assert.Equal(2, metrics.FileCount);
        Assert.Equal(200, metrics.TotalLines);
        Assert.Equal(100, metrics.EffectiveLines);
        Assert.Equal(100, metrics.ExcludedLines);
        Assert.Equal(0.5, metrics.ReductionRatio, precision: 6);
    }

    [Fact]
    public void HasOptionsChanged_DetectsToggleAndFilterChanges()
    {
        var snapshot = new AnalysisOptions();
        var summary = new DirectoryAnalysisSummary
        {
            RootDirectory = "/tmp",
            OptionsSnapshot = snapshot,
            Files = [],
            FailedFiles = []
        };

        Assert.False(ResultQueryService.HasOptionsChanged(summary, new AnalysisOptions()));
        Assert.True(ResultQueryService.HasOptionsChanged(summary, snapshot with { ExcludeComments = false }));
        Assert.True(ResultQueryService.HasOptionsChanged(summary, snapshot with { IgnoredDirectoryNames = ["bin"] }));
    }

    [Fact]
    public void SettingsStore_RoundTripsAppSettings()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"eloc_settings_{Guid.NewGuid():N}.json");
        try
        {
            var settings = new AppSettings
            {
                LastTargetDirectory = "/sample/repo"
            };
            settings.ApplyFromAnalysisOptions(AnalysisPresets.ApplyPreset(settings.ToAnalysisOptions(), AnalysisPresetKind.Basic));
            settings.Export.Format = ExportFormat.Csv;
            settings.Export.IncludeBreakdownColumns = true;

            var store = new SettingsStore();
            store.Save(settings, tempFile);
            var loaded = store.LoadStrict(tempFile);

            Assert.Equal("/sample/repo", loaded.LastTargetDirectory);
            Assert.False(loaded.Rules.ExcludeAttributes);
            Assert.True(loaded.Rules.ExcludeComments);
            Assert.Equal(ExportFormat.Csv, loaded.Export.Format);
            Assert.True(loaded.Export.IncludeBreakdownColumns);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    private static FileAnalysisResult MakeFile(string relFolder, string fileName, int total, int effective) => new()
    {
        FullPath = Path.Combine("/root", relFolder, fileName),
        RelativeFolderPath = relFolder,
        FullFolderPath = Path.Combine("/root", relFolder),
        FileName = fileName,
        DetectedEncoding = "UTF-8",
        TotalLines = total,
        EffectiveLines = effective,
        Breakdown = new LineBreakdown
        {
            LogicLines = effective,
            BlankLines = total - effective
        }
    };
}
