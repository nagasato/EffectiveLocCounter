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
            return loggerConfig
                .ReadFrom.Configuration(configuration)
                .Enrich.FromLogContext();
        }

        usedJsonConfiguration = false;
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
}
