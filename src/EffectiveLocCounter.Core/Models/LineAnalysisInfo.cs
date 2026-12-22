namespace EffectiveLocCounter.Core.Models;

/// <summary>
/// 1物理行の解析結果（色分けプレビューおよび単体テスト検証用）。
/// </summary>
public sealed record LineAnalysisInfo(
    int LineNumber,
    string Text,
    LineClassification PrimaryClassification,
    LineRuleFlags MatchedRules)
{
    public bool IsCounted =>
        PrimaryClassification is LineClassification.Logic
                              or LineClassification.SqlRepresentative;
}
