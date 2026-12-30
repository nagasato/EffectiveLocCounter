using EffectiveLocCounter.Cli;
using EffectiveLocCounter.WinForms;
using Serilog;
using Serilog.Events;

namespace EffectiveLocCounter.Tests;

public sealed class HybridLoggingConfigTests
{
    [Fact]
    public void CliLoggingConfigurator_UsesCodeDefaultsWhenAppSettingsIsMissing()
    {
        var tempDir = CreateTempDir();
        try
        {
            var logFile = Path.Combine(tempDir, "logs", "cli-.log");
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

            var content = ReadAllLogs(Path.Combine(tempDir, "logs"));
            Assert.DoesNotContain("debug-should-not-appear", content);
            Assert.Contains("info-should-appear", content);
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void CliLoggingConfigurator_UsesJsonConfigWhenPresent_AndRespectsCliOverrides()
    {
        var tempDir = CreateTempDir();
        try
        {
            var logFileDefault = Path.Combine(tempDir, "default", "cli-.log");
            var jsonLogPath = Path.Combine(tempDir, "json", "custom.log").Replace('\\', '/');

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
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void WinFormsLoggingConfigurator_SwitchesBetweenDefaultsAndJsonConfig()
    {
        var tempDir = CreateTempDir();
        try
        {
            var defaultLogDir = Path.Combine(tempDir, "default-logs");
            var defaultLogPath = Path.Combine(defaultLogDir, "app-.log");
            var additionalSinkCalled = false;

            using (var logger = WinFormsLoggingConfigurator
                .BuildLoggerConfiguration(tempDir, defaultLogPath, out var usedJson, _ => additionalSinkCalled = true)
                .CreateLogger())
            {
                Assert.False(usedJson);
                Assert.True(additionalSinkCalled);
                logger.Debug("wf-debug-suppressed");
                logger.Information("wf-info-default");
            }

            var defaultContent = ReadAllLogs(defaultLogDir);
            Assert.DoesNotContain("wf-debug-suppressed", defaultContent);
            Assert.Contains("wf-info-default", defaultContent);

            // JSON 配置時
            var jsonLogPath = Path.Combine(tempDir, "json-wf", "wf.log").Replace('\\', '/');
            WriteSerilogAppSettings(tempDir, "Debug", jsonLogPath);
            var additionalSinkCalledWithJson = false;

            using (var logger = WinFormsLoggingConfigurator
                .BuildLoggerConfiguration(tempDir, defaultLogPath, out var usedJson, _ => additionalSinkCalledWithJson = true)
                .CreateLogger())
            {
                Assert.True(usedJson);
                Assert.False(additionalSinkCalledWithJson);
                logger.Debug("wf-debug-from-json");
            }

            var jsonContent = File.ReadAllText(jsonLogPath);
            Assert.Contains("wf-debug-from-json", jsonContent);
        }
        finally
        {
            CleanupDir(tempDir);
        }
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

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"eloc_hybrid_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void CleanupDir(string dir)
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
