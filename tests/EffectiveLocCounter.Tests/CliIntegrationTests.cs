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

        // 引数不足 -> 1
        Assert.Equal(1, await CliRunner.RunAsync([], stdout, stderr));

        // 存在しないフォルダ -> 2
        Assert.Equal(2, await CliRunner.RunAsync([Path.Combine(Path.GetTempPath(), $"missing_{Guid.NewGuid():N}")], stdout, stderr));

        // --help -> 0
        Assert.Equal(0, await CliRunner.RunAsync(["--help"], stdout, stderr));
        Assert.Contains("Usage:", stdout.ToString());
    }
}
