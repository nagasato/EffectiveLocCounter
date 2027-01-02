namespace EffectiveLocCounter.Tests.TestSupport;

/// <summary>
/// テスト用の一時ディレクトリを作成し、Dispose 時に安全に削除するスコープ。
/// </summary>
internal sealed class TempDirectoryScope : IDisposable
{
    public string Path { get; }

    public TempDirectoryScope(string prefix = "eloc_test")
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{prefix}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Combine(params string[] segments)
    {
        var parts = new string[segments.Length + 1];
        parts[0] = Path;
        Array.Copy(segments, 0, parts, 1, segments.Length);
        return System.IO.Path.Combine(parts);
    }

    public string CreateSubDirectory(params string[] segments)
    {
        var dir = Combine(segments);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
        catch (IOException)
        {
            // テスト結果を破壊しないため、一時ディレクトリ削除時の I/O 例外は無視する。
        }
        catch (UnauthorizedAccessException)
        {
            // テスト結果を破壊しないため、一時ディレクトリ削除時の権限例外は無視する。
        }
    }
}
