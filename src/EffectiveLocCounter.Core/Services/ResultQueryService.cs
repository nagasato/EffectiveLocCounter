using EffectiveLocCounter.Core.Models;

namespace EffectiveLocCounter.Core.Services;

public sealed record FilteredSummaryMetrics(
    int FileCount,
    int TotalLines,
    int EffectiveLines,
    int ExcludedLines,
    double ReductionRatio);

/// <summary>
/// WinForms の検索絞り込み・サマリー計算・設定変更検知（Dirty判定）を集約するUI非依存サービス。
/// </summary>
public static class ResultQueryService
{
    public static IReadOnlyList<FileAnalysisResult> FilterByKeyword(
        IReadOnlyList<FileAnalysisResult> files,
        string? keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword))
        {
            return files;
        }

        var trimmed = keyword.Trim();
        var filtered = new List<FileAnalysisResult>(files.Count);
        foreach (var file in files)
        {
            if (file.FileName.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                file.RelativeFolderPath.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                file.FullFolderPath.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                filtered.Add(file);
            }
        }
        return filtered;
    }

    public static FilteredSummaryMetrics ComputeMetrics(IReadOnlyList<FileAnalysisResult> files)
    {
        var total = 0;
        var effective = 0;
        foreach (var file in files)
        {
            total += file.TotalLines;
            effective += file.EffectiveLines;
        }

        var excluded = total - effective;
        var ratio = total > 0 ? (double)excluded / total : 0.0;
        return new FilteredSummaryMetrics(files.Count, total, effective, excluded, ratio);
    }

    public static bool HasOptionsChanged(DirectoryAnalysisSummary? lastSummary, AnalysisOptions currentOptions)
    {
        if (lastSummary is null)
        {
            return false;
        }

        return !lastSummary.OptionsSnapshot.ContentEquals(currentOptions);
    }

    public static IReadOnlyList<LineAnalysisInfo> FilterPreviewLines(
        IReadOnlyList<LineAnalysisInfo> lines,
        PreviewFilterMode mode) => mode switch
    {
        PreviewFilterMode.CountedOnly => lines.Where(l => l.IsCounted).ToList(),
        PreviewFilterMode.ExcludedOnly => lines.Where(l => !l.IsCounted).ToList(),
        _ => lines
    };
}

public enum PreviewFilterMode
{
    All,
    CountedOnly,
    ExcludedOnly
}
