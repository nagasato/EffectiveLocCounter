using System.Diagnostics;
using System.Text;
using EffectiveLocCounter.Cli;
using EffectiveLocCounter.Core.IO;
using EffectiveLocCounter.Core.Models;
using EffectiveLocCounter.Core.Presets;
using EffectiveLocCounter.Tests.TestSupport;

namespace EffectiveLocCounter.Tests;

public sealed class CliIntegrationTests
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

    [Fact]
    public async Task CliRunner_StdoutHasNoBom_AndConfigAndPresetWork()
    {
        using var temp = new TempDirectoryScope("eloc_cli");
        var tempRoot = temp.Path;
        var configPath = temp.Combine("settings.json");
        var outCsvPath = temp.Combine("out.csv");

        await File.WriteAllTextAsync(temp.Combine("Sample.cs"), """
            using System;

            namespace Demo;

            [Serializable]
            public class Demo
            {
                public int Id { get; set; }
                public int Add(int a, int b) => a + b;
            }
            """);

        // 1. stdout 出力：BOMなし・TSV・ルート直下 "."
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exitCode = await CliRunner.RunAsync([tempRoot, "--include-total"], stdout, stderr);

        Assert.Equal(0, exitCode);
        var text = stdout.ToString();
        Assert.False(text.StartsWith('\uFEFF'));
        var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length); // header + Sample.cs + TOTAL
        Assert.StartsWith(".\tSample.cs\t10\t2", lines[1]); // class + Add

        // 2. --config + --preset basic + -f csv + -o file (BOMあり)
        var cfg = new AppSettings();
        cfg.Rules.ExcludeAttributes = true;
        new SettingsStore().Save(cfg, configPath);

        using var stdout2 = new StringWriter();
        using var stderr2 = new StringWriter();
        var exitCode2 = await CliRunner.RunAsync(
            [tempRoot, "--config", configPath, "--preset", "basic", "-f", "csv", "-o", outCsvPath],
            stdout2, stderr2);

        Assert.Equal(0, exitCode2);
        Assert.True(File.Exists(outCsvPath));
        var bytes = await File.ReadAllBytesAsync(outCsvPath);
        Assert.Equal(0xEF, bytes[0]);
        Assert.Equal(0xBB, bytes[1]);
        Assert.Equal(0xBF, bytes[2]);
        var csvContent = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        // basic プリセットでは namespace・属性・自動プロパティがOFFなので EffectiveLines = 5 (namespace + [Serializable] + class + Id + Add)
        Assert.Contains(".,Sample.cs,10,5", csvContent);
        Assert.Contains("完了:", stderr2.ToString());
    }

    [Fact]
    public async Task CliRunner_ReturnsExpectedErrorExitCodes()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        // 引数不足 -> 2 (InvalidArguments)
        Assert.Equal(CliExitCodes.InvalidArguments, await CliRunner.RunAsync([], stdout, stderr));

        // 未知オプション -> 2
        Assert.Equal(CliExitCodes.InvalidArguments, await CliRunner.RunAsync([".", "--unknown-option"], stdout, stderr));

        // 不正ログレベル -> 2
        Assert.Equal(CliExitCodes.InvalidArguments, await CliRunner.RunAsync([".", "--log-level", "invalid"], stdout, stderr));

        // -v と -q の同時指定 -> 2
        Assert.Equal(CliExitCodes.InvalidArguments, await CliRunner.RunAsync([".", "-v", "-q"], stdout, stderr));

        using var temp = new TempDirectoryScope("eloc_cli_err");
        var tempRoot = temp.Path;

        // 存在しないフォルダ -> 1 (GeneralError)
        Assert.Equal(CliExitCodes.GeneralError, await CliRunner.RunAsync([temp.Combine("missing_dir")], stdout, stderr));

        // 存在しない設定ファイル -> 1
        Assert.Equal(CliExitCodes.GeneralError, await CliRunner.RunAsync(
            [tempRoot, "--config", temp.Combine("missing.json")], stdout, stderr));

        // 事前キャンセル済み -> 130 (Canceled)
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Equal(CliExitCodes.Canceled, await CliRunner.RunAsync([tempRoot], stdout, stderr, cts.Token));

        // --help -> 0
        Assert.Equal(CliExitCodes.Success, await CliRunner.RunAsync(["--help"], stdout, stderr));
        Assert.Contains("Usage:", stdout.ToString());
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

    [Fact]
    public async Task CliRunner_QuietSuppressesNonErrorSummaryOnStderr()
    {
        using var temp = new TempDirectoryScope("eloc_cli_log");
        var tempRoot = temp.Path;
        var outPath = temp.Combine("result.tsv");

        await File.WriteAllTextAsync(temp.Combine("A.cs"), "public class A { public int Run() => 1; }");

        using var stdoutQuiet = new StringWriter();
        using var stderrQuiet = new StringWriter();
        var exitQuiet = await CliRunner.RunAsync([tempRoot, "-o", outPath, "-q"], stdoutQuiet, stderrQuiet);
        Assert.Equal(CliExitCodes.Success, exitQuiet);
        Assert.Equal(string.Empty, stdoutQuiet.ToString());
        Assert.Equal(string.Empty, stderrQuiet.ToString());
        Assert.True(File.Exists(outPath));
    }

    [Fact]
    public async Task CliProcess_VerboseWritesDebugLogsOnlyToStderr_AndTsvOnlyToStdout()
    {
        using var temp = new TempDirectoryScope("eloc_cli_proc");
        var tempRoot = temp.Path;

        await File.WriteAllTextAsync(temp.Combine("A.cs"), "public class A { public int Run() => 1; }");
        var cliDll = Path.Combine(AppContext.BaseDirectory, "EffectiveLocCounter.Cli.dll");
        Assert.True(File.Exists(cliDll), $"CLI アセンブリが見つかりません: {cliDll}");

        var psi = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            UseShellExecute = false
        };
        psi.ArgumentList.Add(cliDll);
        psi.ArgumentList.Add(tempRoot);
        psi.ArgumentList.Add("--verbose");

        using var process = Process.Start(psi);
        Assert.NotNull(process);

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();

        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        Assert.Equal(CliExitCodes.Success, process.ExitCode);
        var lines = stdout.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("フォルダパス\t", lines[0]);
        Assert.StartsWith(".\tA.cs\t", lines[1]);
        Assert.DoesNotContain(" DBG] ", stdout);
        Assert.DoesNotContain(" INF] ", stdout);

        Assert.Contains(" INF] ", stderr);
        Assert.Contains(" DBG] ", stderr);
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
    public async Task CliRunner_And_RunMainCoreAsync_OutputVersionAndExitZero()
    {
        Assert.Contains("-V, --version", CliArguments.HelpText);

        foreach (var flag in new[] { "--version", "-V" })
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exitCode = await CliRunner.RunAsync([flag], stdout, stderr);

            Assert.Equal(CliExitCodes.Success, exitCode);
            Assert.Contains("EffectiveLocCounter.Cli 1.0.0-rc.1", stdout.ToString());
            Assert.Equal(string.Empty, stderr.ToString());
        }

        using var mainStdout = new StringWriter();
        using var mainStderr = new StringWriter();
        var mainExitCode = await Program.RunMainCoreAsync(
            ["--version"],
            AppContext.BaseDirectory,
            mainStdout,
            mainStderr,
            wireCancelKeyPress: false);

        Assert.Equal(CliExitCodes.Success, mainExitCode);
        Assert.Contains("EffectiveLocCounter.Cli 1.0.0-rc.1", mainStdout.ToString());
        Assert.Equal(string.Empty, mainStderr.ToString());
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

    [Fact]
    public async Task CliRunner_AppliesFullPathBreakdownIncludedExcludedFilesBomAndConfigPrecedence()
    {
        using var temp = new TempDirectoryScope("eloc_cli_opts");
        var tempRoot = temp.Path;
        var subDir = temp.CreateSubDirectory("Sub");
        var configPath = temp.Combine("settings.json");
        var noBomPath = temp.Combine("nobom.tsv");
        var cfgOutPath = temp.Combine("cfg_out.tsv");

        await File.WriteAllTextAsync(
            temp.Combine("Sub", "Sample.cs"),
            "// comment\npublic class Sample { public int Run() => 1; }\n");
        await File.WriteAllTextAsync(
            temp.Combine("Gen.Designer.cs"),
            "public class Gen { public int X() => 1; }\n");

        // 1. stdout: --full-path --include-breakdown --include-excluded-files --bom
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exitCode = await CliRunner.RunAsync(
            [tempRoot, "--full-path", "--include-breakdown", "--include-excluded-files", "--bom"],
            stdout, stderr);

        Assert.Equal(CliExitCodes.Success, exitCode);
        var text = stdout.ToString();
        Assert.StartsWith("\uFEFF", text);
        var lines = text.TrimStart('\uFEFF').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(23, lines[0].Split('\t').Length);
        Assert.Contains(subDir, text);
        Assert.Contains("Gen.Designer.cs\t1\t0", text);

        // 2. -o + --no-bom: ファイル保存で BOM なし
        using var stdoutNoBom = new StringWriter();
        using var stderrNoBom = new StringWriter();
        var exitNoBom = await CliRunner.RunAsync([tempRoot, "-o", noBomPath, "--no-bom"], stdoutNoBom, stderrNoBom);
        Assert.Equal(CliExitCodes.Success, exitNoBom);
        var noBomBytes = await File.ReadAllBytesAsync(noBomPath);
        Assert.False(noBomBytes.Length >= 3 && noBomBytes[0] == 0xEF && noBomBytes[1] == 0xBB && noBomBytes[2] == 0xBF);

        // 3. --config と CLI 引数の優先順位（CLI 指定項目のみ後勝ち、未指定の UseFullPath は config 値維持）
        var cfg = new AppSettings();
        cfg.Rules.ExcludeComments = false;
        cfg.Export.Format = ExportFormat.Csv;
        cfg.Export.UseFullPath = true;
        cfg.Export.UseUtf8BomForFile = false;
        new SettingsStore().Save(cfg, configPath);

        using var stdoutCfg = new StringWriter();
        using var stderrCfg = new StringWriter();
        var exitCfg = await CliRunner.RunAsync(
            [tempRoot, "--config", configPath, "-f", "tsv", "--bom", "--preset", "all", "-o", cfgOutPath],
            stdoutCfg, stderrCfg);
        Assert.Equal(CliExitCodes.Success, exitCfg);
        var cfgBytes = await File.ReadAllBytesAsync(cfgOutPath);
        Assert.True(cfgBytes.Length >= 3);
        Assert.Equal(0xEF, cfgBytes[0]);
        Assert.Equal(0xBB, cfgBytes[1]);
        Assert.Equal(0xBF, cfgBytes[2]);
        var cfgText = Encoding.UTF8.GetString(cfgBytes, 3, cfgBytes.Length - 3);
        Assert.Contains("フォルダパス\tファイル名\t全体行数\t実質ロジック行数", cfgText);
        Assert.Contains($"{subDir}\tSample.cs\t2\t1", cfgText);
    }

    [Fact]
    public async Task CliRunner_WritesFailedFileWarningToStderr_AndSuppressesWithQuiet()
    {
        using var temp = new TempDirectoryScope("eloc_cli_warn");
        var tempRoot = temp.Path;

        await File.WriteAllTextAsync(temp.Combine("Ok.cs"), "public class Ok { public int Run() => 1; }\n");
        await File.WriteAllBytesAsync(temp.Combine("Bad.cs"), [0x41, 0x00, 0x42]);

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exitCode = await CliRunner.RunAsync([tempRoot], stdout, stderr);
        Assert.Equal(CliExitCodes.Success, exitCode);
        Assert.Contains("警告: 1 件のファイルをスキップしました。", stderr.ToString());
        Assert.Contains("[BinaryFile]", stderr.ToString());

        using var stdoutQuiet = new StringWriter();
        using var stderrQuiet = new StringWriter();
        var exitQuiet = await CliRunner.RunAsync([tempRoot, "-q"], stdoutQuiet, stderrQuiet);
        Assert.Equal(CliExitCodes.Success, exitQuiet);
        Assert.Equal(string.Empty, stderrQuiet.ToString());
    }
}
