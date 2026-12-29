namespace EffectiveLocCounter.WinForms.Controls;

/// <summary>
/// WinForms の最大ファイルサイズ設定（MB 単位 NumericUpDown）とバイト単位設定の変換ヘルパー。
/// </summary>
internal static class MaxFileSizeConverter
{
    public const long BytesPerMegabyte = 1024L * 1024L;
    public const int MaxMegabytes = 1024;

    /// <summary>
    /// バイト数を MB 単位の UI 表示値へ変換する。
    /// 0 以下は 0（無制限）、1 バイト以上の値は切り上げて最低 1 MB とし、
    /// オーバーフローを避けつつ long のまま [1, MaxMegabytes] にクランプする。
    /// </summary>
    public static int BytesToMegabytes(long maxFileSizeBytes)
    {
        if (maxFileSizeBytes <= 0)
        {
            return 0;
        }

        // long.MaxValue 付近でもオーバーフローしないよう、加算せず (bytes - 1) / unit + 1 で切り上げる
        var mb = ((maxFileSizeBytes - 1L) / BytesPerMegabyte) + 1L;
        return (int)Math.Clamp(mb, 1L, MaxMegabytes);
    }
}
