using EffectiveLocCounter.Cli;
using EffectiveLocCounter.Core.IO;
using EffectiveLocCounter.Core.Models;
using EffectiveLocCounter.WinForms;

namespace EffectiveLocCounter.Tests;

public sealed class FontSettingsTests
{
    [Theory]
    [InlineData("CodePreview", float.NaN, 9.5f)]
    [InlineData("CodePreview", float.PositiveInfinity, 9.5f)]
    [InlineData("CodePreview", float.NegativeInfinity, 9.5f)]
    [InlineData("CodePreview", 0f, 9.5f)]
    [InlineData("CodePreview", -3f, 9.5f)]
    [InlineData("CodePreview", 2f, 6.0f)]
    [InlineData("CodePreview", 99f, 36.0f)]
    [InlineData("CodePreview", 9.25f, 9.5f)]
    [InlineData("CodePreview", 9.24f, 9.0f)]
    [InlineData("Grid", 0f, 9.0f)]
    [InlineData("Grid", 3f, 6.0f)]
    [InlineData("Grid", 30f, 24.0f)]
    [InlineData("Grid", 10.75f, 11.0f)]
    [InlineData("Ui", float.NaN, 9.0f)]
    [InlineData("Ui", 5f, 7.0f)]
    [InlineData("Ui", 25f, 18.0f)]
    [InlineData("Ui", 11.3f, 11.5f)]
    public void NormalizeSize_ClampsRoundsAndHandlesInvalidValues(string kindName, float input, float expected)
    {
        var kind = Enum.Parse<FontTargetKind>(kindName);
        Assert.Equal(expected, FontSettingsHelper.NormalizeSize(input, kind));
    }

    [Theory]
    [InlineData(9.5f, 1, 10.0f)]
    [InlineData(9.5f, -1, 9.0f)]
    [InlineData(9.5f, 3, 11.0f)]
    [InlineData(35.5f, 5, 36.0f)]
    [InlineData(6.5f, -5, 6.0f)]
    [InlineData(0f, 1, 10.0f)]
    public void ComputeZoomedCodePreviewSize_AdjustsAndClamps(float current, int deltaSteps, float expected)
    {
        Assert.Equal(expected, FontSettingsHelper.ComputeZoomedCodePreviewSize(current, deltaSteps));
    }

    [Fact]
    public void ResetCodePreviewSize_ResetsOnlySizeAndPreservesFamilyAndStyle()
    {
        var current = new FontSetting
        {
            FamilyName = "  UDEV Gothic  ",
            Size = 16.0f,
            Bold = true,
            Italic = true
        };

        var reset = FontSettingsHelper.ResetCodePreviewSize(current);

        Assert.NotSame(current, reset);
        Assert.Equal("UDEV Gothic", reset.FamilyName);
        Assert.Equal(FontSettingsHelper.CodePreviewDefaultSize, reset.Size);
        Assert.True(reset.Bold);
        Assert.True(reset.Italic);
    }

    [Fact]
    public void ResolveInstalledFamily_MatchesRequestedFallbackAndFinalFallback()
    {
        string[] installed = ["Arial", "Consolas", "Meiryo UI"];
        string[] chain = ["Cascadia Mono", "Consolas", "MS Gothic"];

        Assert.Equal("Arial", FontSettingsHelper.ResolveInstalledFamily("Arial", installed, chain, "Monospace"));
        Assert.Equal("Consolas", FontSettingsHelper.ResolveInstalledFamily("consolas", installed, chain, "Monospace"));
        Assert.Equal("Consolas", FontSettingsHelper.ResolveInstalledFamily("MissingFont", installed, chain, "Monospace"));
        Assert.Equal("Consolas", FontSettingsHelper.ResolveInstalledFamily("   ", installed, chain, "Monospace"));
        Assert.Equal("Monospace", FontSettingsHelper.ResolveInstalledFamily("MissingFont", ["Arial"], chain, "Monospace"));
    }

    [Theory]
    [InlineData(6.0f, 6.0f)]
    [InlineData(6.5f, 6.5f)]
    [InlineData(7.0f, 6.5f)]
    [InlineData(9.5f, 8.0f)]
    [InlineData(16.0f, 14.0f)]
    [InlineData(36.0f, 31.0f)]
    public void ComputeBadgeFontSize_TracksCodeSizeWithoutExceedingLineHeight(float codeSize, float expected)
    {
        var badgeSize = FontSettingsHelper.ComputeBadgeFontSize(codeSize);
        Assert.Equal(expected, badgeSize);
        Assert.True(badgeSize <= codeSize);
    }

    [Fact]
    public void ComputeSummaryAndGridMetrics_ReturnExpectedValues()
    {
        Assert.Equal(9.5f, FontSettingsHelper.ComputeSummaryEffectiveFontSize(9.0f));
        Assert.Equal(18.5f, FontSettingsHelper.ComputeSummaryEffectiveFontSize(18.0f));
        Assert.Equal(22, FontSettingsHelper.ComputeGridRowHeight(10));
        Assert.Equal(22, FontSettingsHelper.ComputeGridRowHeight(14));
        Assert.Equal(32, FontSettingsHelper.ComputeGridRowHeight(24));
    }

    [Fact]
    public void MergeImportedDisplaySettings_KeepsCurrentWhenNullAndNormalizesWhenPresent()
    {
        var current = new DisplaySettings
        {
            CodePreviewFont = new FontSetting { FamilyName = "Consolas", Size = 12.0f, Bold = true },
            GridFont = new FontSetting { FamilyName = "Meiryo UI", Size = 10.0f },
            UiFont = new FontSetting { FamilyName = "Yu Gothic UI", Size = 11.0f, Italic = true }
        };

        var kept = FontSettingsHelper.MergeImportedDisplaySettings(current, null);
        Assert.NotSame(current, kept);
        Assert.NotSame(current.CodePreviewFont, kept.CodePreviewFont);
        Assert.Equal("Consolas", kept.CodePreviewFont.FamilyName);
        Assert.Equal(12.0f, kept.CodePreviewFont.Size);
        Assert.True(kept.CodePreviewFont.Bold);
        Assert.Equal("Meiryo UI", kept.GridFont.FamilyName);
        Assert.True(kept.UiFont.Italic);

        var imported = new DisplaySettings
        {
            CodePreviewFont = new FontSetting { FamilyName = " HackGen ", Size = 100f },
            GridFont = new FontSetting { FamilyName = "", Size = 0f },
            UiFont = new FontSetting { FamilyName = "BIZ UDPGothic", Size = 13.25f, Bold = true, Italic = true }
        };

        var replaced = FontSettingsHelper.MergeImportedDisplaySettings(current, imported);
        Assert.Equal("HackGen", replaced.CodePreviewFont.FamilyName);
        Assert.Equal(36.0f, replaced.CodePreviewFont.Size);
        Assert.Equal(string.Empty, replaced.GridFont.FamilyName);
        Assert.Equal(9.0f, replaced.GridFont.Size);
        Assert.Equal("BIZ UDPGothic", replaced.UiFont.FamilyName);
        Assert.Equal(13.5f, replaced.UiFont.Size);
        Assert.True(replaced.UiFont.Bold);
        Assert.True(replaced.UiFont.Italic);
    }

    [Fact]
    public void SettingsStore_RoundTripsDisplaySettings_AndPreservesNullForLegacyJson()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"eloc_font_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var settingsPath = Path.Combine(tempDir, "settings.json");
        var legacyPath = Path.Combine(tempDir, "legacy.json");

        try
        {
            var settings = new AppSettings
            {
                Display = new DisplaySettings
                {
                    CodePreviewFont = new FontSetting { FamilyName = "UDEV Gothic", Size = 11.5f, Bold = true, Italic = false },
                    GridFont = new FontSetting { FamilyName = "Meiryo UI", Size = 10.0f, Bold = false, Italic = true },
                    UiFont = new FontSetting { FamilyName = "Yu Gothic UI", Size = 12.0f, Bold = true, Italic = true }
                }
            };

            SettingsStore.Save(settings, settingsPath);

            var loadedStrict = SettingsStore.LoadStrict(settingsPath);
            var loadedDefault = SettingsStore.LoadOrDefault(settingsPath);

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

            Assert.Null(SettingsStore.LoadStrict(legacyPath).Display);
            Assert.Null(SettingsStore.LoadOrDefault(legacyPath).Display);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task CliRunner_AcceptsConfigJsonContainingDisplaySection()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"eloc_cli_font_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        var configPath = Path.Combine(tempRoot, "settings.json");

        try
        {
            await File.WriteAllTextAsync(Path.Combine(tempRoot, "Sample.cs"), "public class Sample { public int Run() => 1; }");
            var cfg = new AppSettings
            {
                Display = new DisplaySettings
                {
                    CodePreviewFont = new FontSetting { FamilyName = "Consolas", Size = 11.0f, Bold = true }
                }
            };
            SettingsStore.Save(cfg, configPath);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exitCode = await CliRunner.RunAsync([tempRoot, "--config", configPath], stdout, stderr);

            Assert.Equal(0, exitCode);
            Assert.Contains("Sample.cs", stdout.ToString());
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
