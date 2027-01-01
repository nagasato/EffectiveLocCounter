using System.Diagnostics;
using System.Text;
using EffectiveLocCounter.Cli;
using EffectiveLocCounter.Core.IO;
using EffectiveLocCounter.Core.Models;

namespace EffectiveLocCounter.Tests;

public sealed class CliIntegrationTests
{
    [Fact]
    public void NormalizePathArgument_HandlesWindowsTrailingBackslashQuote()
    {
        Assert.Equal(@"C:\Repo", CliArguments.NormalizePathArgument(@"C:\Repo"""));
        Assert.Equal(@"C:\Repo", CliArguments.NormalizePathArgument(@"""C:\Repo\"""));
        Assert.Equal("/home/user/repo", CliArguments.NormalizePathArgument("/home/user/repo/"));
    }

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
        var tempRoot = Path.Combine(Path.GetTempPath(), $"eloc_cli_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        var configPath = Path.Combine(tempRoot, "settings.json");
        var outCsvPath = Path.Combine(tempRoot, "out.csv");

        try
        {
            await File.WriteAllTextAsync(Path.Combine(tempRoot, "Sample.cs"), """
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
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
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

        // 存在しないフォルダ -> 1 (GeneralError)
        Assert.Equal(CliExitCodes.GeneralError, await CliRunner.RunAsync([Path.Combine(Path.GetTempPath(), $"missing_{Guid.NewGuid():N}")], stdout, stderr));

        // 存在しない設定ファイル -> 1
        var tempRoot = Path.Combine(Path.GetTempPath(), $"eloc_cli_err_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            Assert.Equal(CliExitCodes.GeneralError, await CliRunner.RunAsync(
                [tempRoot, "--config", Path.Combine(tempRoot, "missing.json")], stdout, stderr));

            // 事前キャンセル済み -> 130 (Canceled)
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.Equal(CliExitCodes.Canceled, await CliRunner.RunAsync([tempRoot], stdout, stderr, cts.Token));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }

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
    public async Task CliRunner_QuietSuppressesNonErrorSummaryOnStderr_AndVerboseStdoutStaysClean()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"eloc_cli_log_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        var outPath = Path.Combine(tempRoot, "result.tsv");

        try
        {
            await File.WriteAllTextAsync(Path.Combine(tempRoot, "A.cs"), "public class A { public int Run() => 1; }");

            using var stdoutQuiet = new StringWriter();
            using var stderrQuiet = new StringWriter();
            var exitQuiet = await CliRunner.RunAsync([tempRoot, "-o", outPath, "-q"], stdoutQuiet, stderrQuiet);
            Assert.Equal(CliExitCodes.Success, exitQuiet);
            Assert.Equal(string.Empty, stderrQuiet.ToString());

            using var stdoutNormal = new StringWriter();
            using var stderrNormal = new StringWriter();
            var exitNormal = await CliRunner.RunAsync([tempRoot, "-v"], stdoutNormal, stderrNormal);
            Assert.Equal(CliExitCodes.Success, exitNormal);
            var lines = stdoutNormal.ToString().Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(2, lines.Length); // header + A.cs のみ（ログ混入なし）
            Assert.StartsWith("フォルダパス\t", lines[0]);
            Assert.StartsWith(".\tA.cs\t", lines[1]);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task CliProcess_VerboseWritesDebugLogsOnlyToStderr_AndTsvOnlyToStdout()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"eloc_cli_proc_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(tempRoot, "A.cs"), "public class A { public int Run() => 1; }");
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
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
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
}
