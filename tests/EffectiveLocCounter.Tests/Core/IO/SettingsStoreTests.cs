using System.Text.Json;
using EffectiveLocCounter.Core.IO;
using EffectiveLocCounter.Core.Models;
using EffectiveLocCounter.Core.Presets;
using EffectiveLocCounter.Tests.TestSupport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace EffectiveLocCounter.Tests.Core.IO;

[Trait("Category", "Integration")]
public sealed class SettingsStoreTests
{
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
    public void SettingsStore_RoundTripsDisplaySettings_AndPreservesNullForLegacyJson()
    {
        using var temp = new TempDirectoryScope("eloc_font");
        var settingsPath = temp.Combine("settings.json");
        var legacyPath = temp.Combine("legacy.json");

        var settings = new AppSettings
        {
            Display = new DisplaySettings
            {
                CodePreviewFont = new FontSetting { FamilyName = "UDEV Gothic", Size = 11.5f, Bold = true, Italic = false },
                GridFont = new FontSetting { FamilyName = "Meiryo UI", Size = 10.0f, Bold = false, Italic = true },
                UiFont = new FontSetting { FamilyName = "Yu Gothic UI", Size = 12.0f, Bold = true, Italic = true }
            }
        };

        var store = new SettingsStore();
        store.Save(settings, settingsPath);

        var loadedStrict = store.LoadStrict(settingsPath);
        var loadedDefault = store.LoadOrDefault(settingsPath);

        foreach (var loaded in new[] { loadedStrict, loadedDefault })
        {
            Assert.NotNull(loaded.Display);
            Assert.Equal("UDEV Gothic", loaded.Display.CodePreviewFont.FamilyName);
            Assert.Equal(11.5f, loaded.Display.CodePreviewFont.Size);
            Assert.True(loaded.Display.CodePreviewFont.Bold);
            Assert.False(loaded.Display.CodePreviewFont.Italic);

            Assert.Equal("Meiryo UI", loaded.Display.GridFont.FamilyName);
            Assert.Equal(10.0f, loaded.Display.GridFont.Size);
            Assert.False(loaded.Display.GridFont.Bold);
            Assert.True(loaded.Display.GridFont.Italic);

            Assert.Equal("Yu Gothic UI", loaded.Display.UiFont.FamilyName);
            Assert.Equal(12.0f, loaded.Display.UiFont.Size);
            Assert.True(loaded.Display.UiFont.Bold);
            Assert.True(loaded.Display.UiFont.Italic);
        }

        File.WriteAllText(legacyPath, """
            {
              "schemaVersion": 1,
              "lastTargetDirectory": "C:\\Repo",
              "rules": {},
              "filters": {},
              "export": {}
            }
            """);

        Assert.Null(store.LoadStrict(legacyPath).Display);
        Assert.Null(store.LoadOrDefault(legacyPath).Display);
    }

    [Fact]
    public void SettingsStore_LogsWarningWithExceptionWhenLoadOrDefaultFallsBack()
    {
        using var temp = new TempDirectoryScope("eloc_bad_cfg");
        var tempFile = temp.Combine("settings.json");
        File.WriteAllText(tempFile, "{ invalid json");
        var logger = new FakeLogger<SettingsStore>();
        var store = new SettingsStore(logger);

        var settings = store.LoadOrDefault(tempFile);
        Assert.NotNull(settings);

        var record = Assert.Single(logger.Collector.GetSnapshot(), r => r.Id.Id == 2010);
        Assert.Equal(LogLevel.Warning, record.Level);
        Assert.IsType<JsonException>(record.Exception);
        Assert.Equal(tempFile, GetStateValue(record, "SettingsPath"));
    }

    private static string? GetStateValue(FakeLogRecord record, string key)
        => record.StructuredState?.FirstOrDefault(kv => kv.Key == key).Value;
}
