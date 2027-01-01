using EffectiveLocCounter.Core;
using EffectiveLocCounter.Core.Models;
using EffectiveLocCounter.Core.Presets;
using Serilog.Events;

namespace EffectiveLocCounter.Cli;

public sealed record CliArguments
{
    public string? TargetDirectory { get; init; }
    public ExportFormat? Format { get; init; }
    public string? OutputPath { get; init; }
    public string? ConfigPath { get; init; }
    public AnalysisPresetKind? Preset { get; init; }
    public bool FullPath { get; init; }
    public bool IncludeBreakdown { get; init; }
    public bool IncludeTotal { get; init; }
    public bool IncludeExcludedFiles { get; init; }
    public bool? UseBom { get; init; }
    public bool Verbose { get; init; }
    public bool Quiet { get; init; }
    public LogEventLevel? LogLevel { get; init; }
    public bool ShowVersion { get; init; }
    public bool ShowHelp { get; init; }

    public static bool TryParse(string[] args, out CliArguments parsed, out string? errorMessage)
    {
        string? targetDir = null;
        ExportFormat? format = null;
        string? outputPath = null;
        string? configPath = null;
        AnalysisPresetKind? preset = null;
        var fullPath = false;
        var includeBreakdown = false;
        var includeTotal = false;
        var includeExcluded = false;
        bool? useBom = null;
        var verbose = false;
        var quiet = false;
        LogEventLevel? logLevel = null;
        var showVersion = false;
        var showHelp = false;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "-V":
                case "--version":
                    showVersion = true;
                    break;

                case "-h":
                case "--help":
                    showHelp = true;
                    break;

                case "-f":
                case "--format":
                    if (i + 1 >= args.Length)
                    {
                        errorMessage = $"{arg} には tsv または csv を指定してください。";
                        parsed = new CliArguments();
                        return false;
                    }
                    var fmtVal = args[++i].Trim().ToLowerInvariant();
                    if (fmtVal == "tsv") format = ExportFormat.Tsv;
                    else if (fmtVal == "csv") format = ExportFormat.Csv;
                    else
                    {
                        errorMessage = $"不正な形式です: {fmtVal}（tsv または csv を指定してください）。";
                        parsed = new CliArguments();
                        return false;
                    }
                    break;

                case "-o":
                case "--output":
                    if (i + 1 >= args.Length)
                    {
                        errorMessage = $"{arg} には出力先ファイルパスを指定してください。";
                        parsed = new CliArguments();
                        return false;
                    }
                    outputPath = NormalizePathArgument(args[++i]);
                    break;

                case "-c":
                case "--config":
                    if (i + 1 >= args.Length)
                    {
                        errorMessage = $"{arg} には設定JSONファイルパスを指定してください。";
                        parsed = new CliArguments();
                        return false;
                    }
                    configPath = NormalizePathArgument(args[++i]);
                    break;

                case "-p":
                case "--preset":
                    if (i + 1 >= args.Length)
                    {
                        errorMessage = $"{arg} には all / basic / logic のいずれかを指定してください。";
                        parsed = new CliArguments();
                        return false;
                    }
                    var presetStr = args[++i];
                    if (!AnalysisPresets.TryParsePreset(presetStr, out var parsedPreset))
                    {
                        errorMessage = $"不正なプリセットです: {presetStr}（all / basic / logic のいずれかを指定してください）。";
                        parsed = new CliArguments();
                        return false;
                    }
                    preset = parsedPreset;
                    break;

                case "--full-path":
                    fullPath = true;
                    break;

                case "--include-breakdown":
                    includeBreakdown = true;
                    break;

                case "--include-total":
                    includeTotal = true;
                    break;

                case "--include-excluded-files":
                    includeExcluded = true;
                    break;

                case "--bom":
                    useBom = true;
                    break;

                case "--no-bom":
                    useBom = false;
                    break;

                case "-v":
                case "--verbose":
                    verbose = true;
                    break;

                case "-q":
                case "--quiet":
                    quiet = true;
                    break;

                case "--log-level":
                    if (i + 1 >= args.Length)
                    {
                        errorMessage = $"{arg} には Trace / Verbose / Debug / Information / Warning / Error / Critical / Fatal のいずれかを指定してください。";
                        parsed = new CliArguments();
                        return false;
                    }
                    var levelStr = args[++i];
                    if (!CliLogLevelResolver.TryParseLogLevel(levelStr, out var parsedLevel))
                    {
                        errorMessage = $"不正なログレベルです: {levelStr}（Trace / Verbose / Debug / Information / Warning / Error / Critical / Fatal を指定してください）。";
                        parsed = new CliArguments();
                        return false;
                    }
                    logLevel = parsedLevel;
                    break;

                default:
                    if (arg.StartsWith('-'))
                    {
                        errorMessage = $"未知のオプションです: {arg}";
                        parsed = new CliArguments();
                        return false;
                    }

                    if (targetDir is not null)
                    {
                        errorMessage = $"対象フォルダが複数指定されています: {arg}";
                        parsed = new CliArguments();
                        return false;
                    }

                    targetDir = NormalizePathArgument(arg);
                    break;
            }
        }

        var isInfoOnly = showHelp || showVersion;
        if (!isInfoOnly && verbose && quiet && logLevel is null)
        {
            errorMessage = "--verbose (-v) と --quiet (-q) は同時に指定できません。";
            parsed = new CliArguments();
            return false;
        }

        if (!isInfoOnly && string.IsNullOrWhiteSpace(targetDir))
        {
            errorMessage = "対象フォルダを指定してください。詳細は --help を参照してください。";
            parsed = new CliArguments();
            return false;
        }

        errorMessage = null;
        parsed = new CliArguments
        {
            TargetDirectory = targetDir,
            Format = format,
            OutputPath = outputPath,
            ConfigPath = configPath,
            Preset = preset,
            FullPath = fullPath,
            IncludeBreakdown = includeBreakdown,
            IncludeTotal = includeTotal,
            IncludeExcludedFiles = includeExcluded,
            UseBom = useBom,
            Verbose = verbose,
            Quiet = quiet,
            LogLevel = logLevel,
            ShowVersion = showVersion,
            ShowHelp = showHelp
        };
        return true;
    }

    /// <summary>
    /// Windows で "C:\Repo\" のように末尾バックスラッシュ付きで渡された際に混入する末尾クォートを正規化する (m-2)。
    /// </summary>
    public static string NormalizePathArgument(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.EndsWith('"') && !trimmed.StartsWith('"'))
        {
            trimmed = trimmed.TrimEnd('"');
        }
        else if (trimmed.Length >= 2 && trimmed.StartsWith('"') && trimmed.EndsWith('"'))
        {
            trimmed = trimmed[1..^1];
        }

        // ルートパス ("/" や "C:\" 等) の先頭区切り文字を保護しつつ末尾区切り文字を除去（OS非依存で '/' と '\' を処理）
        if (trimmed.Length > 0 && trimmed[^1] is '\\' or '/')
        {
            var trimmedEnd = trimmed.TrimEnd('\\', '/');
            if (trimmedEnd.Length == 0)
            {
                // "/", "///", "\", "\\\" など区切り文字のみの場合は先頭 1 文字を保持
                trimmed = trimmed[..1];
            }
            else if (trimmedEnd.Length == 2 && char.IsAsciiLetter(trimmedEnd[0]) && trimmedEnd[1] == ':')
            {
                // "C:\", "C:\\", "C:///", "C:/\" などドライブルートの場合は最初の区切り文字 1 文字を保持
                trimmed = trimmed[..3];
            }
            else
            {
                trimmed = trimmedEnd;
            }
        }

        return trimmed;
    }

    public static string VersionText =>
        $"EffectiveLocCounter.Cli {AppVersionInfo.GetDetailedVersion(typeof(CliArguments).Assembly)}";

    public static string HelpText => """
        EffectiveLocCounter.Cli - 実質的C#コード行数計測CLI (.NET 10)

        Usage:
          EffectiveLocCounter.Cli <target-directory> [options]

        Options:
          -f, --format <tsv|csv>          出力形式（既定: tsv）
          -o, --output <file-path>        出力先ファイル（省略時は標準出力 stdout へBOMなし出力）
          -c, --config <settings.json>    WinFormsと共通のJSON設定ファイルを読み込み
          -p, --preset <all|basic|logic>  プリセット指定（--config より後勝ちで上書き）
          --full-path                     フォルダパスをフルパスで出力（既定: 相対パス）
          --include-breakdown             詳細内訳カラムを追加出力
          --include-total                 末尾に TOTAL 合計行を追加
          --include-excluded-files        自動生成ファイル等も実質行数0として一覧に含める
          --bom / --no-bom                ファイル保存時の UTF-8 BOM 有無を明示指定（既定: ファイル保存はBOM有）
          -v, --verbose                   詳細ログ（Debug）を標準エラー出力 stderr へ表示（appsettings.json 使用時は全 Sink・Override に適用）
          -q, --quiet                     コンソール出力をエラーのみに抑制（既定時はファイルログ継続、appsettings.json 使用時は全 Sink・Override に適用）
          --log-level <level>             ログレベルを明示指定（Trace/Verbose/Debug/Information/Warning/Error/Critical/Fatal。appsettings.json 使用時は全 Sink・Override に適用）
          -V, --version                   バージョン情報を表示
          -h, --help                      このヘルプを表示

        Exit Codes:
          0    正常完了
          1    一般エラー（設定ファイル読込失敗・対象フォルダ不在・致命的I/Oエラー）
          2    引数エラー
          130  キャンセル（Ctrl+C）
        """;
}
