using EffectiveLocCounter.Core.IO;
using EffectiveLocCounter.Core.Models;
using EffectiveLocCounter.Core.Presets;
using EffectiveLocCounter.Core.Services;
using EffectiveLocCounter.Tests.TestSupport;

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
        using var temp = new TempDirectoryScope("eloc_settings");
        var tempFile = temp.Combine("settings.json");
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

    [Fact]
    public void FilterPreviewLines_FiltersAllCountedOnlyAndExcludedOnly()
    {
        LineAnalysisInfo[] lines =
        [
            new(1, "public class A", LineClassification.Logic, LineRuleFlags.None),
            new(2, "// comment", LineClassification.Comment, LineRuleFlags.Comment),
            new(3, "SELECT *", LineClassification.SqlRepresentative, LineRuleFlags.SqlRepresentative),
            new(4, "", LineClassification.Blank, LineRuleFlags.Blank)
        ];

        var all = ResultQueryService.FilterPreviewLines(lines, PreviewFilterMode.All);
        Assert.Equal(4, all.Count);

        var counted = ResultQueryService.FilterPreviewLines(lines, PreviewFilterMode.CountedOnly);
        Assert.Equal([1, 3], counted.Select(l => l.LineNumber).ToArray());

        var excluded = ResultQueryService.FilterPreviewLines(lines, PreviewFilterMode.ExcludedOnly);
        Assert.Equal([2, 4], excluded.Select(l => l.LineNumber).ToArray());
    }

    [Fact]
    public void ComputeMetrics_EmptyList_ReturnsZeroMetrics()
    {
        var metrics = ResultQueryService.ComputeMetrics([]);
        Assert.Equal(0, metrics.FileCount);
        Assert.Equal(0, metrics.TotalLines);
        Assert.Equal(0, metrics.EffectiveLines);
        Assert.Equal(0, metrics.ExcludedLines);
        Assert.Equal(0.0, metrics.ReductionRatio);
    }

    [Fact]
    public void HasOptionsChanged_ReturnsFalseWhenSummaryIsNull()
    {
        Assert.False(ResultQueryService.HasOptionsChanged(null, new AnalysisOptions()));
    }

    [Fact]
    public void AnalysisOptions_ContentEquals_CoversNullSameReferenceCaseInsensitiveListsAndMaxFileSize()
    {
        var baseOpts = new AnalysisOptions();

        Assert.False(baseOpts.ContentEquals(null));
        Assert.True(baseOpts.ContentEquals(baseOpts));

        var caseDiff = baseOpts with
        {
            IgnoredDirectoryNames = ["BIN", "OBJ", ".GIT", ".VS", "NODE_MODULES"],
            IgnoredFilePatterns = ["*.designer.cs", "*.G.CS", "*.G.I.CS", "*.GENERATED.CS"],
            DiTypeSuffixes = baseOpts.DiTypeSuffixes.Select(s => s.ToUpperInvariant()).ToArray()
        };
        Assert.True(baseOpts.ContentEquals(caseDiff));

        Assert.False(baseOpts.ContentEquals(baseOpts with { IgnoredDirectoryNames = ["bin"] }));
        Assert.False(baseOpts.ContentEquals(baseOpts with { IgnoredFilePatterns = ["*.other.cs"] }));
        Assert.False(baseOpts.ContentEquals(baseOpts with { DiTypeSuffixes = ["Gateway"] }));
        Assert.False(baseOpts.ContentEquals(baseOpts with { MaxFileSizeBytes = 1024 }));
    }

    [Fact]
    public void DirectoryAnalysisSummary_AggregateBreakdownAndReductionRatio_ComputesEmptyAndCombinedTotals()
    {
        var emptySummary = new DirectoryAnalysisSummary
        {
            RootDirectory = "/root",
            OptionsSnapshot = new AnalysisOptions(),
            Files = [],
            FailedFiles = []
        };
        Assert.Equal(0.0, emptySummary.ReductionRatio);
        Assert.Equal(LineBreakdown.Empty, emptySummary.AggregateBreakdown());

        var summary = new DirectoryAnalysisSummary
        {
            RootDirectory = "/root",
            OptionsSnapshot = new AnalysisOptions(),
            Files =
            [
                MakeFile("A", "One.cs", 100, 40),
                MakeFile("B", "Two.cs", 100, 60)
            ],
            FailedFiles = []
        };

        var agg = summary.AggregateBreakdown();
        Assert.Equal(100, agg.LogicLines);
        Assert.Equal(100, agg.BlankLines);
        Assert.Equal(0.5, summary.ReductionRatio, precision: 6);
    }

    [Fact]
    public void SettingsStore_HandlesMissingFileStrictExceptionsCommentsTrailingCommasAndNullNormalization()
    {
        using var temp = new TempDirectoryScope("eloc_settings_edge");
        var store = new SettingsStore();

        // LoadOrDefault: ファイル不在 -> 既定 AppSettings
        var missingPath = temp.Combine("missing.json");
        var defaultSettings = store.LoadOrDefault(missingPath);
        Assert.Equal(1, defaultSettings.SchemaVersion);
        Assert.NotNull(defaultSettings.Rules);

        // LoadStrict: ファイル不在 -> FileNotFoundException
        Assert.Throws<FileNotFoundException>(() => store.LoadStrict(missingPath));

        // LoadStrict: "null" JSON -> InvalidDataException
        var nullJsonPath = temp.Combine("null.json");
        File.WriteAllText(nullJsonPath, "null");
        Assert.Throws<InvalidDataException>(() => store.LoadStrict(nullJsonPath));

        // LoadStrict: コメント・末尾カンマ付き JSON -> 正常読込
        var relaxedPath = temp.Combine("relaxed.json");
        File.WriteAllText(relaxedPath, """
            {
              // 行コメント
              "schemaVersion": 1,
              "lastTargetDirectory": "C:\\Repo",
              "export": {
                "format": "Csv",
              },
            }
            """);
        var relaxed = store.LoadStrict(relaxedPath);
        Assert.Equal(@"C:\Repo", relaxed.LastTargetDirectory);
        Assert.Equal(ExportFormat.Csv, relaxed.Export.Format);

        // Normalize: 各種 null セクション・配列・フォントの既定値補完
        var partialNullPath = temp.Combine("partial_null.json");
        File.WriteAllText(partialNullPath, """
            {
              "rules": null,
              "filters": {
                "ignoredDirectoryNames": null,
                "ignoredFilePatterns": null,
                "diTypeSuffixes": null
              },
              "export": null,
              "display": {
                "codePreviewFont": { "familyName": null, "size": 10 },
                "gridFont": null,
                "uiFont": null
              }
            }
            """);
        var normalized = store.LoadStrict(partialNullPath);
        Assert.NotNull(normalized.Rules);
        Assert.NotNull(normalized.Export);
        Assert.Equal(AnalysisOptions.DefaultIgnoredDirectoryNames, normalized.Filters.IgnoredDirectoryNames);
        Assert.Equal(AnalysisOptions.DefaultIgnoredFilePatterns, normalized.Filters.IgnoredFilePatterns);
        Assert.Equal(AnalysisOptions.DefaultDiTypeSuffixes, normalized.Filters.DiTypeSuffixes);
        Assert.NotNull(normalized.Display);
        Assert.Equal(string.Empty, normalized.Display.CodePreviewFont.FamilyName);
        Assert.NotNull(normalized.Display.GridFont);
        Assert.NotNull(normalized.Display.UiFont);
    }

    [Fact]
    public void AppSettings_ToAnalysisOptionsAndApplyFromAnalysisOptions_RoundTripsAllProperties()
    {
        var nonDefault = new AnalysisOptions
        {
            ExcludeAutoGeneratedFiles = false,
            IncludeExcludedFilesInResult = true,
            ExcludeBlankLines = false,
            ExcludeSymbolOnlyLines = false,
            ExcludeComments = false,
            ExcludeUsingDirectives = false,
            ExcludePreprocessorDirectives = false,
            CompressMultiLineSqlToOneLine = false,
            ExcludeDiBoilerplate = false,
            DiOnlyLikelyServiceTypes = false,
            ExcludeDiRegistrations = false,
            ExcludeNamespaceDeclarations = false,
            ExcludeAttributes = false,
            ExcludeAutoProperties = false,
            ExcludeFieldsAndConstants = false,
            ExcludeEnums = false,
            ExcludeSimpleRecords = false,
            ExcludeInterfaces = false,
            IgnoredDirectoryNames = ["dist", "temp"],
            IgnoredFilePatterns = ["*.tmp.cs"],
            DiTypeSuffixes = ["Gateway"],
            MaxFileSizeBytes = 2048
        };

        var settings = new AppSettings();
        settings.ApplyFromAnalysisOptions(nonDefault);
        var roundTripped = settings.ToAnalysisOptions();

        Assert.True(nonDefault.ContentEquals(roundTripped));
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
