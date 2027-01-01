using System.Text;
using EffectiveLocCounter.Core.DependencyInjection;
using EffectiveLocCounter.Core.IO;
using EffectiveLocCounter.Core.Models;
using EffectiveLocCounter.Core.Presets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Serilog;

namespace EffectiveLocCounter.Cli;

public static class CliExitCodes
{
    public const int Success = 0;
    public const int GeneralError = 1;
    public const int InvalidArguments = 2;
    public const int Canceled = 130;
}

public sealed class CliRunner
{
    private readonly DirectoryScanner _scanner;
    private readonly SettingsStore _settingsStore;
    private readonly TabularExporter _tabularExporter;
    private readonly ILogger<CliRunner> _logger;

    public CliRunner(
        DirectoryScanner scanner,
        SettingsStore settingsStore,
        TabularExporter tabularExporter,
        ILogger<CliRunner>? logger = null)
    {
        _scanner = scanner;
        _settingsStore = settingsStore;
        _tabularExporter = tabularExporter;
        _logger = logger ?? NullLogger<CliRunner>.Instance;
    }

    public async Task<int> ExecuteAsync(
        CliArguments cliArgs,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken = default)
    {
        if (cliArgs.ShowHelp)
        {
            await stdout.WriteLineAsync(CliArguments.HelpText).ConfigureAwait(false);
            return CliExitCodes.Success;
        }

        if (cliArgs.ShowVersion)
        {
            await stdout.WriteLineAsync(CliArguments.VersionText).ConfigureAwait(false);
            return CliExitCodes.Success;
        }

        AppSettings settings;
        if (!string.IsNullOrWhiteSpace(cliArgs.ConfigPath))
        {
            try
            {
                settings = _settingsStore.LoadStrict(cliArgs.ConfigPath);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "設定ファイルの読み込みに失敗しました: {ConfigPath}", cliArgs.ConfigPath);
                await stderr.WriteLineAsync($"設定ファイルの読み込みに失敗しました: {ex.Message}").ConfigureAwait(false);
                return CliExitCodes.GeneralError;
            }
        }
        else
        {
            settings = new AppSettings();
        }

        var analysisOptions = settings.ToAnalysisOptions();
        if (cliArgs.Preset is not null)
        {
            analysisOptions = AnalysisPresets.ApplyPreset(analysisOptions, cliArgs.Preset.Value);
        }

        if (cliArgs.IncludeExcludedFiles)
        {
            analysisOptions = analysisOptions with { IncludeExcludedFilesInResult = true };
        }

        var exportSettings = new ExportSettings
        {
            Format = cliArgs.Format ?? settings.Export.Format,
            UseFullPath = cliArgs.FullPath || settings.Export.UseFullPath,
            IncludeBreakdownColumns = cliArgs.IncludeBreakdown || settings.Export.IncludeBreakdownColumns,
            IncludeTotalRow = cliArgs.IncludeTotal || settings.Export.IncludeTotalRow,
            UseUtf8BomForFile = cliArgs.UseBom ?? settings.Export.UseUtf8BomForFile
        };

        var targetDir = cliArgs.TargetDirectory!;
        if (!Directory.Exists(targetDir))
        {
            _logger.LogError("対象フォルダが見つかりません: {DirectoryPath}", targetDir);
            await stderr.WriteLineAsync($"エラー: 対象フォルダが見つかりません: {targetDir}").ConfigureAwait(false);
            return CliExitCodes.GeneralError;
        }

        try
        {
            var summary = await _scanner.ScanAsync(targetDir, analysisOptions, progress: null, cancellationToken).ConfigureAwait(false);

            if (summary.FailedFiles.Count > 0 && !cliArgs.Quiet)
            {
                await stderr.WriteLineAsync($"警告: {summary.FailedFiles.Count} 件のファイルをスキップしました。").ConfigureAwait(false);
                foreach (var failed in summary.FailedFiles)
                {
                    await stderr.WriteLineAsync($"  [{failed.ReasonCode}] {failed.FullPath}: {failed.Message}").ConfigureAwait(false);
                }
            }

            if (!string.IsNullOrWhiteSpace(cliArgs.OutputPath))
            {
                _tabularExporter.ExportToFile(summary, exportSettings, cliArgs.OutputPath);
                if (!cliArgs.Quiet)
                {
                    await stderr.WriteLineAsync(
                        $"完了: {summary.TotalFileCount} ファイル / 全体 {summary.TotalLines:N0} 行 / 実質 {summary.TotalEffectiveLines:N0} 行 → {cliArgs.OutputPath}")
                        .ConfigureAwait(false);
                }
            }
            else
            {
                // M-7: stdout 出力は既定 BOM なし（パイプライン破壊防止）
                var text = _tabularExporter.ExportToString(summary, exportSettings);
                if (cliArgs.UseBom == true)
                {
                    await stdout.WriteAsync('\uFEFF').ConfigureAwait(false);
                }
                await stdout.WriteAsync(text).ConfigureAwait(false);
            }

            return CliExitCodes.Success;
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("解析がキャンセルされました: {DirectoryPath}", targetDir);
            await stderr.WriteLineAsync("解析がキャンセルされました。").ConfigureAwait(false);
            return CliExitCodes.Canceled;
        }
        catch (Exception ex)
        {
            _logger.LogCritical(ex, "CLI 実行中に致命的エラーが発生しました: {DirectoryPath}", targetDir);
            await stderr.WriteLineAsync($"致命的エラー: {ex.Message}").ConfigureAwait(false);
            return CliExitCodes.GeneralError;
        }
    }

    public static async Task<int> RunAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken = default)
    {
        if (!CliArguments.TryParse(args, out var cliArgs, out var parseError))
        {
            await stderr.WriteLineAsync($"エラー: {parseError}").ConfigureAwait(false);
            return CliExitCodes.InvalidArguments;
        }

        if (cliArgs.ShowHelp)
        {
            await stdout.WriteLineAsync(CliArguments.HelpText).ConfigureAwait(false);
            return CliExitCodes.Success;
        }

        if (cliArgs.ShowVersion)
        {
            await stdout.WriteLineAsync(CliArguments.VersionText).ConfigureAwait(false);
            return CliExitCodes.Success;
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddEffectiveLocCounterCore();
        services.AddSingleton<CliRunner>();

        using var provider = services.BuildServiceProvider();
        var runner = provider.GetRequiredService<CliRunner>();
        return await runner.ExecuteAsync(cliArgs, stdout, stderr, cancellationToken).ConfigureAwait(false);
    }
}

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        return await RunMainCoreAsync(
            args,
            AppContext.BaseDirectory,
            Console.Out,
            Console.Error,
            wireCancelKeyPress: true).ConfigureAwait(false);
    }

    internal static async Task<int> RunMainCoreAsync(
        string[] args,
        string baseDirectory,
        TextWriter stdout,
        TextWriter stderr,
        bool wireCancelKeyPress,
        CancellationToken externalCancellationToken = default)
    {
        if (!CliArguments.TryParse(args, out var cliArgs, out var parseError))
        {
            await stderr.WriteLineAsync($"エラー: {parseError}").ConfigureAwait(false);
            return CliExitCodes.InvalidArguments;
        }

        if (cliArgs.ShowHelp)
        {
            await stdout.WriteLineAsync(CliArguments.HelpText).ConfigureAwait(false);
            return CliExitCodes.Success;
        }

        if (cliArgs.ShowVersion)
        {
            await stdout.WriteLineAsync(CliArguments.VersionText).ConfigureAwait(false);
            return CliExitCodes.Success;
        }

        var logFilePath = CliLogLevelResolver.GetDefaultLogFilePath();
        var loggerInitialized = false;

        try
        {
            Log.Logger = CliLoggingConfigurator
                .BuildLoggerConfiguration(
                    baseDirectory,
                    logFilePath,
                    cliArgs,
                    out _,
                    out _,
                    out _)
                .CreateLogger();
            loggerInitialized = true;
        }
        catch (Exception ex)
        {
            await stderr.WriteLineAsync($"エラー: ログ設定の初期化に失敗しました: {ex.Message}").ConfigureAwait(false);
            return CliExitCodes.GeneralError;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(externalCancellationToken);
        var cancelPressCount = 0;
        ConsoleCancelEventHandler cancelHandler = (_, e) =>
        {
            var count = Interlocked.Increment(ref cancelPressCount);
            if (count == 1)
            {
                e.Cancel = true;
                Log.Warning("Ctrl+C を検知しました。現在の処理をキャンセルしています...（もう一度押すと強制終了します）");
                cts.Cancel();
            }
            else
            {
                e.Cancel = false;
            }
        };

        if (wireCancelKeyPress)
        {
            Console.CancelKeyPress += cancelHandler;
        }

        try
        {
            var services = new ServiceCollection();
            services.AddLogging(builder =>
            {
                builder.ClearProviders();
                builder.SetMinimumLevel(LogLevel.Trace);
                builder.AddSerilog(Log.Logger, dispose: false);
            });
            services.AddEffectiveLocCounterCore();
            services.AddSingleton<CliRunner>();

            using var provider = services.BuildServiceProvider();
            var runner = provider.GetRequiredService<CliRunner>();
            return await runner.ExecuteAsync(cliArgs, stdout, stderr, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await stderr.WriteLineAsync("解析がキャンセルされました。").ConfigureAwait(false);
            return CliExitCodes.Canceled;
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "予期しないエラーにより CLI が異常終了しました。");
            await stderr.WriteLineAsync($"致命的エラー: {ex.Message}").ConfigureAwait(false);
            return CliExitCodes.GeneralError;
        }
        finally
        {
            if (wireCancelKeyPress)
            {
                Console.CancelKeyPress -= cancelHandler;
            }

            if (loggerInitialized)
            {
                await Log.CloseAndFlushAsync().ConfigureAwait(false);
            }
        }
    }
}
