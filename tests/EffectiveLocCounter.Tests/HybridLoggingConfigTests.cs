using System.Text.Json;
using EffectiveLocCounter.Cli;
using EffectiveLocCounter.Tests.TestSupport;
using EffectiveLocCounter.WinForms;
using Microsoft.Extensions.Configuration;
using Serilog;
using Serilog.Events;

namespace EffectiveLocCounter.Tests;

public sealed class HybridLoggingConfigTests
{
    [Fact]
    public void CliLoggingConfigurator_UsesCodeDefaultsWhenAppSettingsIsMissing()
    {
        using var temp = new TempDirectoryScope("eloc_hybrid");
        var tempDir = temp.Path;
        var logFile = temp.Combine("logs", "cli-.log");
        var args = new CliArguments { TargetDirectory = "." };

        using (var logger = CliLoggingConfigurator
            .BuildLoggerConfiguration(tempDir, logFile, args, out var rootSwitch, out var consoleSwitch, out var usedJson)
            .CreateLogger())
        {
            Assert.False(usedJson);
            Assert.Equal(LogEventLevel.Information, rootSwitch.MinimumLevel);
            Assert.Equal(LogEventLevel.Warning, consoleSwitch.MinimumLevel);

            logger.Debug("debug-should-not-appear");
            logger.Information("info-should-appear");
        }

        var content = ReadAllLogs(temp.Combine("logs"));
        Assert.DoesNotContain("debug-should-not-appear", content);
        Assert.Contains("info-should-appear", content);
    }

    [Fact]
    public void CliLoggingConfigurator_UsesJsonConfigWhenPresent_AndRespectsCliOverrides()
    {
        using var temp = new TempDirectoryScope("eloc_hybrid");
        var tempDir = temp.Path;
        var logFileDefault = temp.Combine("default", "cli-.log");
        var jsonLogPath = temp.Combine("json", "custom.log").Replace('\\', '/');

        WriteSerilogAppSettings(tempDir, "Warning", jsonLogPath);

        // 1. JSON 優先（CLI 指定なし）: Warning 以上のみ出力
        using (var logger = CliLoggingConfigurator
            .BuildLoggerConfiguration(tempDir, logFileDefault, new CliArguments { TargetDirectory = "." }, out _, out _, out var usedJson)
            .CreateLogger())
        {
            Assert.True(usedJson);
            logger.Information("info-suppressed-by-json");
            logger.Warning("warn-allowed-by-json");
        }

        var jsonContent1 = File.ReadAllText(jsonLogPath);
        Assert.DoesNotContain("info-suppressed-by-json", jsonContent1);
        Assert.Contains("warn-allowed-by-json", jsonContent1);

        // 2. JSON (Warning) + CLI --verbose: CLI 優先で Debug まで出力
        File.WriteAllText(jsonLogPath, string.Empty);
        using (var logger = CliLoggingConfigurator
            .BuildLoggerConfiguration(tempDir, logFileDefault, new CliArguments { TargetDirectory = ".", Verbose = true }, out _, out _, out var usedJson)
            .CreateLogger())
        {
            Assert.True(usedJson);
            logger.Debug("debug-allowed-by-cli-verbose");
        }

        var jsonContent2 = File.ReadAllText(jsonLogPath);
        Assert.Contains("debug-allowed-by-cli-verbose", jsonContent2);

        // 3. JSON (Debug) + CLI --quiet: CLI 優先で Error 以上のみ出力
        WriteSerilogAppSettings(tempDir, "Debug", jsonLogPath);
        File.WriteAllText(jsonLogPath, string.Empty);
        using (var logger = CliLoggingConfigurator
            .BuildLoggerConfiguration(tempDir, logFileDefault, new CliArguments { TargetDirectory = ".", Quiet = true }, out _, out _, out var usedJson)
            .CreateLogger())
        {
            Assert.True(usedJson);
            logger.Debug("debug-suppressed-by-cli-quiet");
            logger.Warning("warn-suppressed-by-cli-quiet");
            logger.Error("error-allowed-by-cli-quiet");
        }

        var jsonContent3 = File.ReadAllText(jsonLogPath);
        Assert.DoesNotContain("debug-suppressed-by-cli-quiet", jsonContent3);
        Assert.DoesNotContain("warn-suppressed-by-cli-quiet", jsonContent3);
        Assert.Contains("error-allowed-by-cli-quiet", jsonContent3);
    }

    [Fact]
    public void CliLoggingConfigurator_NormalizesConsoleSinkToStderrAndOverridesThreshold()
    {
        using var temp = new TempDirectoryScope("eloc_hybrid");
        var tempDir = temp.Path;
        // 短縮表記 "Console" と、restrictedToMinimumLevel / levelSwitch 付きオブジェクト表記の双方を検証
        var json = """
            {
              "Serilog": {
                "Using": [ "Serilog.Sinks.Console" ],
                "MinimumLevel": {
                  "Default": "Warning",
                  "Override": {
                    "EffectiveLocCounter": "Debug"
                  }
                },
                "WriteTo": [
                  "Console",
                  {
                    "Name": "Console",
                    "Args": {
                      "restrictedToMinimumLevel": "Warning",
                      "levelSwitch": "$consoleSwitch"
                    }
                  }
                ]
              }
            }
            """;
        File.WriteAllText(temp.Combine("appsettings.json"), json);

        var rawConfig = new ConfigurationBuilder()
            .SetBasePath(tempDir)
            .AddJsonFile("appsettings.json", optional: false, reloadOnChange: false)
            .Build();

        // CLI 指定なしでも stderr 強制は有効
        var defaultLevels = CliLogLevelResolver.ResolveLevels(new CliArguments { TargetDirectory = "." });
        var effectiveDefault = CliLoggingConfigurator.BuildEffectiveJsonConfiguration(rawConfig, defaultLevels);
        Assert.Equal("Console", effectiveDefault["Serilog:WriteTo:0:Name"]);
        Assert.Equal("Verbose", effectiveDefault["Serilog:WriteTo:0:Args:standardErrorFromLevel"]);
        Assert.Equal("Verbose", effectiveDefault["Serilog:WriteTo:1:Args:standardErrorFromLevel"]);
        Assert.Equal("Debug", effectiveDefault["Serilog:MinimumLevel:Override:EffectiveLocCounter"]);

        // --verbose 指定時は Console の固定閾値・levelSwitch と Override も Debug へ上書き
        var verboseLevels = CliLogLevelResolver.ResolveLevels(new CliArguments { TargetDirectory = ".", Verbose = true });
        var effectiveVerbose = CliLoggingConfigurator.BuildEffectiveJsonConfiguration(rawConfig, verboseLevels);
        Assert.Equal("Verbose", effectiveVerbose["Serilog:WriteTo:0:Args:standardErrorFromLevel"]);
        Assert.Equal("Debug", effectiveVerbose["Serilog:WriteTo:0:Args:restrictedToMinimumLevel"]);
        Assert.Equal("Verbose", effectiveVerbose["Serilog:WriteTo:1:Args:standardErrorFromLevel"]);
        Assert.Equal("Debug", effectiveVerbose["Serilog:WriteTo:1:Args:restrictedToMinimumLevel"]);
        Assert.Null(effectiveVerbose["Serilog:WriteTo:1:Args:levelSwitch"]);
        Assert.Equal("Debug", effectiveVerbose["Serilog:MinimumLevel:Default"]);
        Assert.Equal("Debug", effectiveVerbose["Serilog:MinimumLevel:Override:EffectiveLocCounter"]);
    }

    [Fact]
    public void CliLoggingConfigurator_OverridesCategoryLevelMapWhenQuietSpecified()
    {
        using var temp = new TempDirectoryScope("eloc_hybrid");
        var tempDir = temp.Path;
        var jsonLogPath = temp.Combine("override.log").Replace('\\', '/');
        var json = $$"""
            {
              "Serilog": {
                "Using": [ "Serilog.Sinks.File" ],
                "MinimumLevel": {
                  "Default": "Information",
                  "Override": {
                    "EffectiveLocCounter": "Debug"
                  }
                },
                "WriteTo": [
                  {
                    "Name": "File",
                    "Args": {
                      "path": "{{jsonLogPath}}",
                      "buffered": false
                    }
                  }
                ]
              }
            }
            """;
        File.WriteAllText(temp.Combine("appsettings.json"), json);

        using (var logger = CliLoggingConfigurator
            .BuildLoggerConfiguration(
                tempDir,
                temp.Combine("default.log"),
                new CliArguments { TargetDirectory = ".", Quiet = true },
                out _,
                out _,
                out var usedJson)
            .CreateLogger())
        {
            Assert.True(usedJson);
            var scoped = logger.ForContext("SourceContext", "EffectiveLocCounter.Core.IO.DirectoryScanner");
            scoped.Debug("scoped-debug-suppressed");
            scoped.Information("scoped-info-suppressed");
            scoped.Warning("scoped-warning-suppressed");
            scoped.Error("scoped-error-allowed");
        }

        var content = File.ReadAllText(jsonLogPath);
        Assert.DoesNotContain("scoped-debug-suppressed", content);
        Assert.DoesNotContain("scoped-info-suppressed", content);
        Assert.DoesNotContain("scoped-warning-suppressed", content);
        Assert.Contains("scoped-error-allowed", content);
    }

    [Fact]
    public void CliLoggingConfigurator_OverridesNonConsoleSinkThresholdAndNestedSubLogger()
    {
        using var temp = new TempDirectoryScope("eloc_hybrid");
        var tempDir = temp.Path;
        var topLogPath = temp.Combine("top.log").Replace('\\', '/');
        var nestedLogPath = temp.Combine("nested.log").Replace('\\', '/');
        var json = $$"""
            {
              "Serilog": {
                "Using": [ "Serilog.Sinks.Console", "Serilog.Sinks.File" ],
                "MinimumLevel": "Warning",
                "WriteTo": [
                  {
                    "Name": "File",
                    "Args": {
                      "path": "{{topLogPath}}",
                      "restrictedToMinimumLevel": "Warning",
                      "levelSwitch": "$fileSwitch",
                      "buffered": false
                    }
                  },
                  {
                    "Name": "Logger",
                    "Args": {
                      "configureLogger": {
                        "MinimumLevel": {
                          "Default": "Warning",
                          "Override": {
                            "EffectiveLocCounter": "Error"
                          }
                        },
                        "WriteTo": [
                          "Console",
                          {
                            "Name": "File",
                            "Args": {
                              "path": "{{nestedLogPath}}",
                              "restrictedToMinimumLevel": "Warning",
                              "buffered": false
                            }
                          }
                        ]
                      }
                    }
                  }
                ]
              }
            }
            """;
        File.WriteAllText(temp.Combine("appsettings.json"), json);

        var rawConfig = new ConfigurationBuilder()
            .SetBasePath(tempDir)
            .AddJsonFile("appsettings.json", optional: false, reloadOnChange: false)
            .Build();

        // 入れ子 Console も stderr 固定へ正規化されること
        var defaultLevels = CliLogLevelResolver.ResolveLevels(new CliArguments { TargetDirectory = "." });
        var effectiveDefault = CliLoggingConfigurator.BuildEffectiveJsonConfiguration(rawConfig, defaultLevels);
        Assert.Equal("Console", effectiveDefault["Serilog:WriteTo:1:Args:configureLogger:WriteTo:0:Name"]);
        Assert.Equal("Verbose", effectiveDefault["Serilog:WriteTo:1:Args:configureLogger:WriteTo:0:Args:standardErrorFromLevel"]);

        // --verbose 指定時はトップ・入れ子双方の File Sink 閾値と Override も Debug へ上書きされること
        using (var logger = CliLoggingConfigurator
            .BuildLoggerConfiguration(
                tempDir,
                temp.Combine("fallback.log"),
                new CliArguments { TargetDirectory = ".", Verbose = true },
                out _,
                out _,
                out var usedJson)
            .CreateLogger())
        {
            Assert.True(usedJson);
            var scoped = logger.ForContext("SourceContext", "EffectiveLocCounter.Core.IO.DirectoryScanner");
            scoped.Debug("debug-must-reach-both-files");
        }

        Assert.Contains("debug-must-reach-both-files", File.ReadAllText(topLogPath));
        Assert.Contains("debug-must-reach-both-files", File.ReadAllText(nestedLogPath));
    }

    [Fact]
    public async Task CliProgram_ReturnsGeneralErrorWhenAppSettingsIsInvalid()
    {
        using var temp = new TempDirectoryScope("eloc_hybrid");
        var tempDir = temp.Path;
        File.WriteAllText(temp.Combine("appsettings.json"), "{ invalid json");

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exitCode = await EffectiveLocCounter.Cli.Program.RunMainCoreAsync(
            [tempDir],
            tempDir,
            stdout,
            stderr,
            wireCancelKeyPress: false);

        Assert.Equal(CliExitCodes.GeneralError, exitCode);
        Assert.Contains("ログ設定の初期化に失敗しました", stderr.ToString());
    }

    [Fact]
    public void WinFormsLoggingConfigurator_SwitchesBetweenDefaultsAndJsonConfig_AndResolvesLogGuide()
    {
        using var temp = new TempDirectoryScope("eloc_hybrid");
        var tempDir = temp.Path;
        var defaultLogDir = temp.Combine("default-logs");
        var defaultLogPath = Path.Combine(defaultLogDir, "app-.log");
        var additionalSinkCalled = false;

        using (var logger = WinFormsLoggingConfigurator
            .BuildLoggerConfiguration(tempDir, defaultLogPath, out var usedJson, out var defaultGuide, _ => additionalSinkCalled = true)
            .CreateLogger())
        {
            Assert.False(usedJson);
            Assert.True(additionalSinkCalled);
            Assert.Equal(defaultLogDir, defaultGuide);
            logger.Debug("wf-debug-suppressed");
            logger.Information("wf-info-default");
        }

        var defaultContent = ReadAllLogs(defaultLogDir);
        Assert.DoesNotContain("wf-debug-suppressed", defaultContent);
        Assert.Contains("wf-info-default", defaultContent);

        // JSON 配置時（File Sink あり）: カスタム出力先ディレクトリを案内
        var jsonLogDir = temp.Combine("json-wf");
        var jsonLogPath = Path.Combine(jsonLogDir, "wf.log").Replace('\\', '/');
        WriteSerilogAppSettings(tempDir, "Debug", jsonLogPath);
        var additionalSinkCalledWithJson = false;

        using (var logger = WinFormsLoggingConfigurator
            .BuildLoggerConfiguration(tempDir, defaultLogPath, out var usedJson, out var jsonGuide, _ => additionalSinkCalledWithJson = true)
            .CreateLogger())
        {
            Assert.True(usedJson);
            Assert.False(additionalSinkCalledWithJson);
            Assert.Equal(Path.GetFullPath(jsonLogDir), Path.GetFullPath(jsonGuide));
            logger.Debug("wf-debug-from-json");
        }

        var jsonContent = File.ReadAllText(Path.Combine(jsonLogDir, "wf.log"));
        Assert.Contains("wf-debug-from-json", jsonContent);

        // JSON 配置時（相対パス指定）: Serilog File Sink と同じ作業ディレクトリ基準で解決
        var relDirName = $"eloc_rel_logs_{Guid.NewGuid():N}";
        var relativeJson = $$"""
            {
              "Serilog": {
                "MinimumLevel": "Information",
                "WriteTo": [
                  {
                    "Name": "File",
                    "Args": {
                      "path": "{{relDirName}}/app-.log",
                      "buffered": false
                    }
                  }
                ]
              }
            }
            """;
        File.WriteAllText(temp.Combine("appsettings.json"), relativeJson);
        var expectedRelDir = Path.GetFullPath(relDirName);
        try
        {
            using var logger = WinFormsLoggingConfigurator
                .BuildLoggerConfiguration(tempDir, defaultLogPath, out var usedJson, out var relativeGuide)
                .CreateLogger();
            Assert.True(usedJson);
            Assert.Equal(expectedRelDir, Path.GetFullPath(relativeGuide));
        }
        finally
        {
            if (Directory.Exists(expectedRelDir))
            {
                Directory.Delete(expectedRelDir, recursive: true);
            }
        }

        // JSON 配置時（File Sink なし）: appsettings.json 確認案内を返す
        var noFileJson = """
            {
              "Serilog": {
                "MinimumLevel": "Information",
                "WriteTo": []
              }
            }
            """;
        File.WriteAllText(temp.Combine("appsettings.json"), noFileJson);

        using (var logger = WinFormsLoggingConfigurator
            .BuildLoggerConfiguration(tempDir, defaultLogPath, out var usedJson, out var fallbackGuide)
            .CreateLogger())
        {
            Assert.True(usedJson);
            Assert.Contains("appsettings.json", fallbackGuide);
        }
    }

    [Fact]
    public void ExampleAppSettingsFiles_AreValidAndWinFormsDoesNotReferenceConsoleSink()
    {
        var repoRoot = FindRepoRoot();
        var cliExample = Path.Combine(repoRoot, "docs", "appsettings.cli.example.json");
        var wfExample = Path.Combine(repoRoot, "docs", "appsettings.winforms.example.json");

        Assert.True(File.Exists(cliExample));
        Assert.True(File.Exists(wfExample));

        // CLI 用サンプルが CliLoggingConfigurator で例外なく読み込めること
        using var temp = new TempDirectoryScope("eloc_hybrid");
        File.Copy(cliExample, temp.Combine("appsettings.json"));
        using (var logger = CliLoggingConfigurator
            .BuildLoggerConfiguration(
                temp.Path,
                temp.Combine("fallback.log"),
                new CliArguments { TargetDirectory = "." },
                out _,
                out _,
                out var usedJson)
            .CreateLogger())
        {
            Assert.True(usedJson);
        }

        // WinForms 用サンプルが Serilog.Sinks.Console を参照しないこと
        using var wfDoc = JsonDocument.Parse(File.ReadAllText(wfExample));
        var usingNodes = wfDoc.RootElement.GetProperty("Serilog").GetProperty("Using").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.DoesNotContain("Serilog.Sinks.Console", usingNodes);
        Assert.Contains("Serilog.Sinks.File", usingNodes);
        Assert.Contains("Serilog.Sinks.Debug", usingNodes);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "EffectiveLocCounter.slnx")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? throw new DirectoryNotFoundException("EffectiveLocCounter.slnx が見つかりません。");
    }

    private static void WriteSerilogAppSettings(string dir, string minLevel, string filePath)
    {
        var json = $$"""
            {
              "Serilog": {
                "Using": [ "Serilog.Sinks.File" ],
                "MinimumLevel": "{{minLevel}}",
                "WriteTo": [
                  {
                    "Name": "File",
                    "Args": {
                      "path": "{{filePath}}",
                      "buffered": false
                    }
                  }
                ]
              }
            }
            """;
        File.WriteAllText(Path.Combine(dir, "appsettings.json"), json);
    }

    private static string ReadAllLogs(string logDir)
    {
        var files = Directory.GetFiles(logDir, "*.log");
        return string.Join("\n", files.Select(File.ReadAllText));
    }
}
