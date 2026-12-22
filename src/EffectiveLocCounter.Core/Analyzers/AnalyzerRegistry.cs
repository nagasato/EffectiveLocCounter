namespace EffectiveLocCounter.Core.Analyzers;

/// <summary>
/// 拡張子から適切な ISourceLineAnalyzer を解決するレジストリ。
/// </summary>
public sealed class AnalyzerRegistry
{
    private readonly List<ISourceLineAnalyzer> _analyzers;
    private readonly HashSet<string> _supportedExtensions;

    public AnalyzerRegistry(IEnumerable<ISourceLineAnalyzer> analyzers)
    {
        _analyzers = analyzers.ToList();
        _supportedExtensions = new HashSet<string>(
            _analyzers.SelectMany(a => a.SupportedExtensions).Select(NormalizeExtension),
            StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyCollection<string> SupportedExtensions => _supportedExtensions;

    public bool IsSupportedFile(string filePath)
    {
        var ext = Path.GetExtension(filePath);
        return !string.IsNullOrEmpty(ext)
            && _supportedExtensions.Contains(ext)
            && Resolve(filePath) is not null;
    }

    public ISourceLineAnalyzer? Resolve(string filePath)
    {
        foreach (var analyzer in _analyzers)
        {
            if (analyzer.CanAnalyze(filePath))
            {
                return analyzer;
            }
        }
        return null;
    }

    private static string NormalizeExtension(string ext)
        => ext.StartsWith('.') ? ext : "." + ext;
}
