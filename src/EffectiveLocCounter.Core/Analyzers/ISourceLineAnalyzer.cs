using EffectiveLocCounter.Core.Models;

namespace EffectiveLocCounter.Core.Analyzers;

/// <summary>
/// 言語ごとの実質行数解析エンジンの共通インターフェース（将来的な他言語拡張用）。
/// </summary>
public interface ISourceLineAnalyzer
{
    string LanguageId { get; }
    IReadOnlyList<string> SupportedExtensions { get; }
    bool CanAnalyze(string filePath);

    FileAnalysisResult Analyze(
        string filePath,
        string rootDirectory,
        string content,
        string detectedEncoding,
        AnalysisOptions options,
        bool includeLineDetails = false);
}
