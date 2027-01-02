using System.Text.Json;
using EffectiveLocCounter.Tests.TestSupport;
using EffectiveLocCounter.WinForms;

namespace EffectiveLocCounter.Tests.WinForms;

[Trait("Category", "Integration")]
public sealed class WinFormsLoggingConfiguratorTests
{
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
    public void WinFormsExampleAppSettingsFile_IsValidAndDoesNotReferenceConsoleSink()
    {
        var repoRoot = FindRepoRoot();
        var wfExample = Path.Combine(repoRoot, "docs", "appsettings.winforms.example.json");
        Assert.True(File.Exists(wfExample));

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
