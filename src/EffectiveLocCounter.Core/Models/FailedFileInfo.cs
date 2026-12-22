namespace EffectiveLocCounter.Core.Models;

/// <summary>
/// 読込失敗やサイズ超過・バイナリ混入等で解析をスキップしたファイルの記録。
/// </summary>
public sealed record FailedFileInfo(
    string FullPath,
    string ReasonCode,
    string Message);
