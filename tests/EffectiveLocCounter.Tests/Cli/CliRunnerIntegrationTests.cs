using System.Diagnostics;
using System.Text;
using EffectiveLocCounter.Cli;
using EffectiveLocCounter.Core.IO;
using EffectiveLocCounter.Core.Models;
using EffectiveLocCounter.Tests.TestSupport;

namespace EffectiveLocCounter.Tests.Cli;

[Trait("Category", "Integration")]
public sealed class CliRunnerIntegrationTests
{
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

    [Fact]
    public async Task CliRunner_AcceptsConfigJsonContainingDisplaySection()
    {
        using var temp = new TempDirectoryScope("eloc_cli_font");
        var tempRoot = temp.Path;
        var configPath = temp.Combine("settings.json");

        await File.WriteAllTextAsync(temp.Combine("Sample.cs"), "public class Sample { public int Run() => 1; }");
        var cfg = new AppSettings
        {
            Display = new DisplaySettings
            {
                CodePreviewFont = new FontSetting { FamilyName = "Consolas", Size = 11.0f, Bold = true }
            }
        };
        new SettingsStore().Save(cfg, configPath);

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exitCode = await CliRunner.RunAsync([tempRoot, "--config", configPath], stdout, stderr);

        Assert.Equal(0, exitCode);
        Assert.Contains("Sample.cs", stdout.ToString());
    }
}
