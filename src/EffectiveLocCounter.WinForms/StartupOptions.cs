namespace EffectiveLocCounter.WinForms;

/// <summary>
/// WinForms 起動時引数を DI へ渡すオプションレコード。
/// </summary>
public sealed record StartupOptions(string? StartupFolder)
{
    public static string? ResolveStartupFolder(string[] args)
    {
        if (args.Length == 0 || string.IsNullOrWhiteSpace(args[0]))
        {
            return null;
        }

        var candidate = args[0].Trim().Trim('"');
        if (Directory.Exists(candidate))
        {
            return candidate;
        }

        if (File.Exists(candidate))
        {
            return Path.GetDirectoryName(candidate);
        }

        return null;
    }
}
