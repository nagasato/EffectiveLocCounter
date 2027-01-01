using Microsoft.Extensions.Configuration;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace EffectiveLocCounter.Cli;

/// <summary>
/// appsettings.json（Serilog セクション）があれば優先し、無ければコード既定値で初期化するハイブリッド設定ローダー。
/// JSON 使用時も入れ子子ロガーを含む Console Sink の stderr 出力を強制し、CLI 引数で -v / -q / --log-level が明示指定された場合は全 Sink・カテゴリ Override を上書きする。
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

        var rawConfig = new ConfigurationBuilder()
            .SetBasePath(baseDirectory)
            .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
            .Build();

        var loggerConfig = new LoggerConfiguration();
        var serilogSection = rawConfig.GetSection("Serilog");

        if (serilogSection.Exists())
        {
            usedJsonConfiguration = true;
            var effectiveConfig = BuildEffectiveJsonConfiguration(rawConfig, levels);
            loggerConfig = loggerConfig
                .ReadFrom.Configuration(effectiveConfig)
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

    internal static IConfiguration BuildEffectiveJsonConfiguration(IConfiguration rawConfig, CliResolvedLogLevels levels)
    {
        var flat = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in rawConfig.AsEnumerable(makePathsRelative: false))
        {
            if (kv.Value is not null)
            {
                flat[kv.Key] = kv.Value;
            }
        }

        var cliLevel = levels.HasExplicitOverride && levels.ExplicitOverrideLevel.HasValue
            ? levels.ExplicitOverrideLevel.Value.ToString()
            : null;

        var serilogSection = rawConfig.GetSection("Serilog");
        if (serilogSection.Exists())
        {
            NormalizeLoggerSection(serilogSection, flat, cliLevel);
        }

        return new ConfigurationBuilder()
            .AddInMemoryCollection(flat)
            .Build();
    }

    private static void NormalizeLoggerSection(
        IConfigurationSection loggerSection,
        Dictionary<string, string?> flat,
        string? cliLevel)
    {
        var writeToSection = loggerSection.GetSection("WriteTo");
        if (writeToSection.Exists())
        {
            NormalizeWriteToEntries(writeToSection, flat, cliLevel);
        }

        if (cliLevel is not null)
        {
            var prefix = loggerSection.Path;
            flat.Remove($"{prefix}:MinimumLevel");
            flat.Remove($"{prefix}:MinimumLevel:ControlledBy");
            flat[$"{prefix}:MinimumLevel:Default"] = cliLevel;

            var overridePrefix = $"{prefix}:MinimumLevel:Override:";
            var overrideKeys = flat.Keys
                .Where(k => k.StartsWith(overridePrefix, StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (var key in overrideKeys)
            {
                flat[key] = cliLevel;
            }
        }
    }

    private static void NormalizeWriteToEntries(
        IConfigurationSection writeToSection,
        Dictionary<string, string?> flat,
        string? cliLevel)
    {
        foreach (var entry in writeToSection.GetChildren())
        {
            var isShorthandConsole =
                string.Equals(entry.Value, "Console", StringComparison.OrdinalIgnoreCase) &&
                !entry.GetChildren().Any();
            var isObjectConsole =
                string.Equals(entry["Name"], "Console", StringComparison.OrdinalIgnoreCase);

            if (isShorthandConsole)
            {
                flat.Remove(entry.Path);
                flat[$"{entry.Path}:Name"] = "Console";
                flat[$"{entry.Path}:Args:standardErrorFromLevel"] = nameof(LogEventLevel.Verbose);

                if (cliLevel is not null)
                {
                    flat[$"{entry.Path}:Args:restrictedToMinimumLevel"] = cliLevel;
                }
            }
            else if (isObjectConsole)
            {
                flat[$"{entry.Path}:Args:standardErrorFromLevel"] = nameof(LogEventLevel.Verbose);

                if (cliLevel is not null)
                {
                    flat[$"{entry.Path}:Args:restrictedToMinimumLevel"] = cliLevel;
                    flat.Remove($"{entry.Path}:Args:levelSwitch");
                }
            }
            else if (cliLevel is not null)
            {
                // Console 以外の Sink（File 等）でも、制限付き閾値・levelSwitch が設定されていれば CLI 指定で統一上書きする
                var thresholdKey = $"{entry.Path}:Args:restrictedToMinimumLevel";
                var switchKey = $"{entry.Path}:Args:levelSwitch";
                if (flat.ContainsKey(thresholdKey) || flat.ContainsKey(switchKey))
                {
                    flat[thresholdKey] = cliLevel;
                    flat.Remove(switchKey);
                }
            }

            // 入れ子のサブ・ロガー（Name: "Logger" -> Args:configureLogger / Args:configure）も再帰的に正規化する
            var configureLogger = entry.GetSection("Args:configureLogger");
            if (configureLogger.Exists())
            {
                NormalizeLoggerSection(configureLogger, flat, cliLevel);
            }

            var configure = entry.GetSection("Args:configure");
            if (configure.Exists())
            {
                NormalizeWriteToEntries(configure, flat, cliLevel);
            }
        }
    }
}
