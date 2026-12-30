using System.Text;
using EffectiveLocCounter.Core.Analyzers;
using EffectiveLocCounter.Core.Analyzers.CSharp;
using EffectiveLocCounter.Core.IO;
using EffectiveLocCounter.Core.Models;
using EffectiveLocCounter.Core.Presets;

namespace EffectiveLocCounter.Cli;

public static class CliRunner
{
    public static async Task<int> RunAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken = default)
    {
        if (!CliArguments.TryParse(args, out var cliArgs, out var parseError))
        {
            await stderr.WriteLineAsync($"エラー: {parseError}").ConfigureAwait(false);
            return 1;
        }

        if (cliArgs.ShowHelp)
        {
            await stdout.WriteLineAsync(CliArguments.HelpText).ConfigureAwait(false);
            return 0;
        }

        AppSettings settings;
        var settingsStore = new SettingsStore();
        if (!string.IsNullOrWhiteSpace(cliArgs.ConfigPath))
        {
            try
            {
                settings = settingsStore.LoadStrict(cliArgs.ConfigPath);
            }
            catch (Exception ex)
            {
                await stderr.WriteLineAsync($"設定ファイルの読み込みに失敗しました: {ex.Message}").ConfigureAwait(false);
                return 1;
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
            await stderr.WriteLineAsync($"エラー: 対象フォルダが見つかりません: {targetDir}").ConfigureAwait(false);
            return 2;
        }

        try
        {
            var registry = new AnalyzerRegistry([new CSharpLineAnalyzer()]);
            var scanner = new DirectoryScanner(registry);
            var summary = await scanner.ScanAsync(targetDir, analysisOptions, progress: null, cancellationToken).ConfigureAwait(false);

            if (summary.FailedFiles.Count > 0)
            {
                await stderr.WriteLineAsync($"警告: {summary.FailedFiles.Count} 件のファイルをスキップしました。").ConfigureAwait(false);
                foreach (var failed in summary.FailedFiles)
                {
                    await stderr.WriteLineAsync($"  [{failed.ReasonCode}] {failed.FullPath}: {failed.Message}").ConfigureAwait(false);
                }
            }

            var exporter = new TabularExporter();
            if (!string.IsNullOrWhiteSpace(cliArgs.OutputPath))
            {
                exporter.ExportToFile(summary, exportSettings, cliArgs.OutputPath);
                await stderr.WriteLineAsync(
                    $"完了: {summary.TotalFileCount} ファイル / 全体 {summary.TotalLines:N0} 行 / 実質 {summary.TotalEffectiveLines:N0} 行 → {cliArgs.OutputPath}")
                    .ConfigureAwait(false);
            }
            else
            {
                // M-7: stdout 出力は既定 BOM なし（パイプライン破壊防止）
                var text = exporter.ExportToString(summary, exportSettings);
                if (cliArgs.UseBom == true)
                {
                    await stdout.WriteAsync('\uFEFF').ConfigureAwait(false);
                }
                await stdout.WriteAsync(text).ConfigureAwait(false);
            }

            return 0;
        }
        catch (OperationCanceledException)
        {
            await stderr.WriteLineAsync("解析がキャンセルされました。").ConfigureAwait(false);
            return 2;
        }
        catch (Exception ex)
        {
            await stderr.WriteLineAsync($"致命的エラー: {ex.Message}").ConfigureAwait(false);
            return 2;
        }
    }
}

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        return await CliRunner.RunAsync(args, Console.Out, Console.Error, cts.Token).ConfigureAwait(false);
    }
}
