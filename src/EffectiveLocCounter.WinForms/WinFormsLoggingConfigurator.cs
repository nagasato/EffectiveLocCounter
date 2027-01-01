using Microsoft.Extensions.Configuration;
using Serilog;

namespace EffectiveLocCounter.WinForms;

/// <summary>
/// appsettings.json（Serilog セクション）があれば優先し、無ければコード既定値で初期化するハイブリッド設定ローダー。
/// </summary>
internal static class WinFormsLoggingConfigurator
{
    public static LoggerConfiguration BuildLoggerConfiguration(
        string baseDirectory,
        string defaultLogFilePath,
        out bool usedJsonConfiguration,
        out string logLocationGuide,
        Action<LoggerConfiguration>? configureAdditionalDefaultSinks = null)
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(baseDirectory)
            .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
            .Build();

        var loggerConfig = new LoggerConfiguration();
        var serilogSection = configuration.GetSection("Serilog");

        if (serilogSection.Exists())
        {
            usedJsonConfiguration = true;
            logLocationGuide = ResolveJsonLogLocationGuide(serilogSection, baseDirectory);
            return loggerConfig
                .ReadFrom.Configuration(configuration)
                .Enrich.FromLogContext();
        }

        usedJsonConfiguration = false;
        logLocationGuide = Path.GetDirectoryName(defaultLogFilePath) ?? defaultLogFilePath;
        loggerConfig = loggerConfig
            .MinimumLevel.Information()
            .Enrich.FromLogContext()
            .WriteTo.File(
                defaultLogFilePath,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                buffered: false,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}");

        configureAdditionalDefaultSinks?.Invoke(loggerConfig);
        return loggerConfig;
    }

    private static string ResolveJsonLogLocationGuide(IConfigurationSection serilogSection, string baseDirectory)
    {
        var directories = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in serilogSection.GetSection("WriteTo").GetChildren())
        {
            if (!string.Equals(entry["Name"], "File", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var rawPath = entry["Args:path"];
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            try
            {
                var expanded = Environment.ExpandEnvironmentVariables(rawPath);
                var resolved = Path.IsPathRooted(expanded)
                    ? expanded
                    : Path.GetFullPath(expanded, baseDirectory);
                var dir = Path.GetDirectoryName(resolved);
                if (!string.IsNullOrWhiteSpace(dir) && seen.Add(dir))
                {
                    directories.Add(dir);
                }
            }
            catch (ArgumentException)
            {
                // 不正なパス表記は設定確認案内へフォールバックする
            }
            catch (NotSupportedException)
            {
                // 不正なパス表記は設定確認案内へフォールバックする
            }
        }

        if (directories.Count > 0)
        {
            return string.Join(Environment.NewLine, directories);
        }

        var settingsPath = Path.Combine(baseDirectory, "appsettings.json");
        return $"appsettings.json の Serilog 設定を確認してください（{settingsPath}）";
    }
}
