namespace EffectiveLocCounter.WinForms;

/// <summary>
/// WinForms 起動時引数を DI へ渡すオプションレコード。
/// </summary>
public sealed record StartupOptions(string? StartupFolder);
