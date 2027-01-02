using EffectiveLocCounter.Cli;
using EffectiveLocCounter.Core.Models;
using EffectiveLocCounter.Core.Presets;

namespace EffectiveLocCounter.Tests.Cli;

public sealed class CliArgumentsTests
{
    [Theory]
    // Windows ドライブ直下（連続・混在区切り文字、引用符付き、小文字、末尾区切りなし）
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"C:\\", @"C:\")]
    [InlineData(@"C:\\\\", @"C:\")]
    [InlineData("C:/", "C:/")]
    [InlineData("C:///", "C:/")]
    [InlineData(@"C:/\", "C:/")]
    [InlineData(@"C:\/", @"C:\")]
    [InlineData(@"c:\\", @"c:\")]
    [InlineData("\"C:\\\\\"", @"C:\")]
    [InlineData(@"C:\\""", @"C:\")]
    [InlineData("C:", "C:")]
    // 区切り文字のみのルートパス
    [InlineData("/", "/")]
    [InlineData("//", "/")]
    [InlineData("///", "/")]
    [InlineData(@"\", @"\")]
    [InlineData(@"\\", @"\")]
    [InlineData(@"\\\", @"\")]
    [InlineData(@"/\", "/")]
    [InlineData(@"\/", @"\")]
    [InlineData("\"///\"", "/")]
    // 通常パス・相対パス・ドライブ相対パス
    [InlineData(@"C:\Repo\", @"C:\Repo")]
    [InlineData(@"C:\Repo\\", @"C:\Repo")]
    [InlineData(@"C:\Repo""", @"C:\Repo")]
    [InlineData(@"""C:\Repo\""", @"C:\Repo")]
    [InlineData("/home/user/repo/", "/home/user/repo")]
    [InlineData("/home/user/repo///", "/home/user/repo")]
    [InlineData(@"C:rel\", @"C:rel")]
    [InlineData(@"C:r\", @"C:r")]
    [InlineData("repo/", "repo")]
    [InlineData("repo//", "repo")]
    [InlineData(@"1:\\", "1:")]
    // UNC パス
    [InlineData(@"\\server\share\", @"\\server\share")]
    [InlineData(@"\\server\share\\", @"\\server\share")]
    [InlineData(@"\\server\share\dir\", @"\\server\share\dir")]
    [InlineData("//server/share/", "//server/share")]
    // 空文字・空白・引用符のみ
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("\"\"", "")]
    public void NormalizePathArgument_PreservesRootWithConsecutiveSeparators(string input, string expected)
    {
        Assert.Equal(expected, CliArguments.NormalizePathArgument(input));
    }

    [Theory]
    [InlineData("trace", Serilog.Events.LogEventLevel.Verbose)]
    [InlineData("Verbose", Serilog.Events.LogEventLevel.Verbose)]
    [InlineData("debug", Serilog.Events.LogEventLevel.Debug)]
    [InlineData("info", Serilog.Events.LogEventLevel.Information)]
    [InlineData("Information", Serilog.Events.LogEventLevel.Information)]
    [InlineData("warn", Serilog.Events.LogEventLevel.Warning)]
    [InlineData("WARNING", Serilog.Events.LogEventLevel.Warning)]
    [InlineData("error", Serilog.Events.LogEventLevel.Error)]
    [InlineData("critical", Serilog.Events.LogEventLevel.Fatal)]
    [InlineData("Fatal", Serilog.Events.LogEventLevel.Fatal)]
    public void CliLogLevelResolver_ParsesTraceVerboseAndCriticalFatalAliases(string input, Serilog.Events.LogEventLevel expected)
    {
        Assert.True(CliLogLevelResolver.TryParseLogLevel(input, out var parsed));
        Assert.Equal(expected, parsed);
    }

    [Fact]
    public void CliLogLevelResolver_ResolvesDefaultVerboseQuietAndExplicitLevels()
    {
        var defaultLevels = CliLogLevelResolver.ResolveLevels(new CliArguments { TargetDirectory = "." });
        Assert.Equal(Serilog.Events.LogEventLevel.Information, defaultLevels.RootLevel);
        Assert.Equal(Serilog.Events.LogEventLevel.Warning, defaultLevels.ConsoleLevel);
        Assert.False(defaultLevels.HasExplicitOverride);

        var verboseLevels = CliLogLevelResolver.ResolveLevels(new CliArguments { TargetDirectory = ".", Verbose = true });
        Assert.Equal(Serilog.Events.LogEventLevel.Debug, verboseLevels.RootLevel);
        Assert.Equal(Serilog.Events.LogEventLevel.Debug, verboseLevels.ConsoleLevel);
        Assert.True(verboseLevels.HasExplicitOverride);

        var quietLevels = CliLogLevelResolver.ResolveLevels(new CliArguments { TargetDirectory = ".", Quiet = true });
        Assert.Equal(Serilog.Events.LogEventLevel.Information, quietLevels.RootLevel);
        Assert.Equal(Serilog.Events.LogEventLevel.Error, quietLevels.ConsoleLevel);
        Assert.True(quietLevels.HasExplicitOverride);

        var explicitTrace = CliLogLevelResolver.ResolveLevels(new CliArguments { TargetDirectory = ".", LogLevel = Serilog.Events.LogEventLevel.Verbose });
        Assert.Equal(Serilog.Events.LogEventLevel.Verbose, explicitTrace.RootLevel);
        Assert.Equal(Serilog.Events.LogEventLevel.Verbose, explicitTrace.ConsoleLevel);
        Assert.True(explicitTrace.HasExplicitOverride);
    }

    [Theory]
    [InlineData("--version")]
    [InlineData("-V")]
    public void CliArguments_ParsesVersionFlagWithoutConflictingWithVerbose(string versionFlag)
    {
        Assert.True(CliArguments.TryParse([versionFlag], out var parsed, out var error));
        Assert.Null(error);
        Assert.True(parsed.ShowVersion);
        Assert.False(parsed.Verbose);

        Assert.True(CliArguments.TryParse([".", "-v"], out var verboseParsed, out var verboseError));
        Assert.Null(verboseError);
        Assert.True(verboseParsed.Verbose);
        Assert.False(verboseParsed.ShowVersion);
    }

    [Fact]
    public void CliArguments_ParsesAllSupportedOptionsAndAllowsVerboseQuietWithExplicitLogLevel()
    {
        Assert.True(CliArguments.TryParse(
            [
                "repo",
                "-f", "csv",
                "-o", "out.csv",
                "-c", "cfg.json",
                "-p", "logic",
                "--full-path",
                "--include-breakdown",
                "--include-total",
                "--include-excluded-files",
                "--bom",
                "--verbose",
                "--quiet",
                "--log-level", "Debug",
                "-h"
            ],
            out var parsed,
            out var error));
        Assert.Null(error);
        Assert.Equal("repo", parsed.TargetDirectory);
        Assert.Equal(ExportFormat.Csv, parsed.Format);
        Assert.Equal("out.csv", parsed.OutputPath);
        Assert.Equal("cfg.json", parsed.ConfigPath);
        Assert.Equal(AnalysisPresetKind.LogicFocused, parsed.Preset);
        Assert.True(parsed.FullPath);
        Assert.True(parsed.IncludeBreakdown);
        Assert.True(parsed.IncludeTotal);
        Assert.True(parsed.IncludeExcludedFiles);
        Assert.True(parsed.UseBom);
        Assert.True(parsed.Verbose);
        Assert.True(parsed.Quiet);
        Assert.Equal(Serilog.Events.LogEventLevel.Debug, parsed.LogLevel);
        Assert.True(parsed.ShowHelp);

        var levels = CliLogLevelResolver.ResolveLevels(parsed);
        Assert.Equal(Serilog.Events.LogEventLevel.Debug, levels.RootLevel);
        Assert.Equal(Serilog.Events.LogEventLevel.Debug, levels.ConsoleLevel);

        Assert.True(CliArguments.TryParse(
            ["repo", "--format", "tsv", "--output", "o.tsv", "--config", "c.json", "--preset", "basic", "--no-bom"],
            out var longParsed,
            out var longError));
        Assert.Null(longError);
        Assert.Equal(ExportFormat.Tsv, longParsed.Format);
        Assert.Equal("o.tsv", longParsed.OutputPath);
        Assert.Equal("c.json", longParsed.ConfigPath);
        Assert.Equal(AnalysisPresetKind.Basic, longParsed.Preset);
        Assert.False(longParsed.UseBom);

        Assert.True(CliArguments.TryParse(["-h", "-v", "-q"], out var helpParsed, out var helpError));
        Assert.Null(helpError);
        Assert.True(helpParsed.ShowHelp);
        Assert.Null(helpParsed.TargetDirectory);
    }

    [Theory]
    [InlineData("-f")]
    [InlineData("--format")]
    [InlineData("-o")]
    [InlineData("--output")]
    [InlineData("-c")]
    [InlineData("--config")]
    [InlineData("-p")]
    [InlineData("--preset")]
    [InlineData("--log-level")]
    [InlineData("repo", "-f", "json")]
    [InlineData("repo", "-p", "invalid")]
    [InlineData("repo", "--log-level", "invalid")]
    [InlineData("dir1", "dir2")]
    public void CliArguments_RejectsMissingOptionValuesInvalidValuesAndMultipleFolders(params string[] args)
    {
        Assert.False(CliArguments.TryParse(args, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }
}
