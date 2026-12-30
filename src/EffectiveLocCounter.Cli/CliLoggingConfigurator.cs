using Microsoft.Extensions.Configuration;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace EffectiveLocCounter.Cli;

/// <summary>
/// appsettings.json（Serilog セクション）があれば優先し、無ければコード既定値で初期化するハイブリッド設定ローダー。
/// CLI 引数で -v / -q / --log-level が明示指定された場合は、JSON 設定の有無にかかわらず CLI 指定を優先する。
/// </summary>
public static class CliLoggingConfigurator
{
    public static LoggerConfiguration BuildLoggerConfiguration(
        string baseDirectory,
        string defaultLogFilePath,
        CliArguments cliArgs,
        out LoggingLevelSwitch rootLevelSwitch,
        out LoggingLevelSwitch consoleLevelSwitch,
        out bool usedJsonConfiguration)
    {
        var levels = CliLogLevelResolver.ResolveLevels(cliArgs);
        rootLevelSwitch = new LoggingLevelSwitch(
            levels.HasExplicitOverride && levels.ExplicitOverrideLevel.HasValue
                ? levels.ExplicitOverrideLevel.Value
                : levels.RootLevel);
        consoleLevelSwitch = new LoggingLevelSwitch(levels.ConsoleLevel);

        var configuration = new ConfigurationBuilder()
            .SetBasePath(baseDirectory)
            .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
            .Build();

        var loggerConfig = new LoggerConfiguration();
        var serilogSection = configuration.GetSection("Serilog");

        if (serilogSection.Exists())
        {
            usedJsonConfiguration = true;
            loggerConfig = loggerConfig
                .ReadFrom.Configuration(configuration)
                .Enrich.FromLogContext();

            if (levels.HasExplicitOverride)
            {
                loggerConfig = loggerConfig.MinimumLevel.ControlledBy(rootLevelSwitch);
            }

            return loggerConfig;
        }

        usedJsonConfiguration = false;
        // コード既定値モードでは、ルートは最低 Information（--verbose/--log-level Trace 指定時はさらに引き下げ）、
        // コンソールのみ Warning（-q は Error、-v は Debug）でフィルタする。
        rootLevelSwitch.MinimumLevel = levels.RootLevel;

        return loggerConfig
            .MinimumLevel.ControlledBy(rootLevelSwitch)
            .Enrich.FromLogContext()
            .WriteTo.Console(
                levelSwitch: consoleLevelSwitch,
                standardErrorFromLevel: LogEventLevel.Verbose,
                outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
            .WriteTo.File(
                defaultLogFilePath,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                buffered: false,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}");
    }
}
