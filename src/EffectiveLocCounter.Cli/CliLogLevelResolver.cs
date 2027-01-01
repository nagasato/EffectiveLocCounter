using Serilog.Events;

namespace EffectiveLocCounter.Cli;

/// <summary>
/// CLI のログレベル文字列パース・スイッチ決定・既定ログパス解決を行う。
/// </summary>
public static class CliLogLevelResolver
{
    public static bool TryParseLogLevel(string raw, out LogEventLevel level)
    {
        switch (raw.Trim().ToLowerInvariant())
        {
            case "trace":
            case "verbose":
                level = LogEventLevel.Verbose;
                return true;

            case "debug":
                level = LogEventLevel.Debug;
                return true;

            case "info":
            case "information":
                level = LogEventLevel.Information;
                return true;

            case "warn":
            case "warning":
                level = LogEventLevel.Warning;
                return true;

            case "error":
                level = LogEventLevel.Error;
                return true;

            case "critical":
            case "fatal":
                level = LogEventLevel.Fatal;
                return true;

            default:
                level = LogEventLevel.Warning;
                return false;
        }
    }

    public static CliResolvedLogLevels ResolveLevels(CliArguments args)
    {
        if (args.LogLevel is LogEventLevel explicitLevel)
        {
            var rootLevel = explicitLevel < LogEventLevel.Information
                ? explicitLevel
                : LogEventLevel.Information;
            return new CliResolvedLogLevels(
                RootLevel: rootLevel,
                ConsoleLevel: explicitLevel,
                HasExplicitOverride: true,
                ExplicitOverrideLevel: explicitLevel);
        }

        if (args.Verbose)
        {
            return new CliResolvedLogLevels(
                RootLevel: LogEventLevel.Debug,
                ConsoleLevel: LogEventLevel.Debug,
                HasExplicitOverride: true,
                ExplicitOverrideLevel: LogEventLevel.Debug);
        }

        if (args.Quiet)
        {
            return new CliResolvedLogLevels(
                RootLevel: LogEventLevel.Information,
                ConsoleLevel: LogEventLevel.Error,
                HasExplicitOverride: true,
                ExplicitOverrideLevel: LogEventLevel.Error);
        }

        return new CliResolvedLogLevels(
            RootLevel: LogEventLevel.Information,
            ConsoleLevel: LogEventLevel.Warning,
            HasExplicitOverride: false,
            ExplicitOverrideLevel: null);
    }

    public static string GetDefaultLogFilePath()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(baseDir))
        {
            baseDir = AppContext.BaseDirectory;
        }

        return Path.Combine(baseDir, "EffectiveLocCounter", "logs", "cli-.log");
    }
}

public readonly record struct CliResolvedLogLevels(
    LogEventLevel RootLevel,
    LogEventLevel ConsoleLevel,
    bool HasExplicitOverride,
    LogEventLevel? ExplicitOverrideLevel);
