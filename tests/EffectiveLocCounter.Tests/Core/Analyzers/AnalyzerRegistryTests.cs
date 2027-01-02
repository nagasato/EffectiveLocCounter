using EffectiveLocCounter.Core.Analyzers;
using EffectiveLocCounter.Core.Analyzers.CSharp;
using EffectiveLocCounter.Core.Models;

namespace EffectiveLocCounter.Tests.Core.Analyzers;

public sealed class AnalyzerRegistryTests
{
    [Fact]
    public void AnalyzerRegistry_NormalizesExtensionsAndResolvesCaseInsensitive()
    {
        var registry = new AnalyzerRegistry([new CSharpLineAnalyzer(), new StubAnalyzer(["vb", ".SQL"])]);

        Assert.Contains(".cs", registry.SupportedExtensions);
        Assert.Contains(".vb", registry.SupportedExtensions);
        Assert.Contains(".sql", registry.SupportedExtensions);

        Assert.True(registry.IsSupportedFile("Test.CS"));
        Assert.IsType<CSharpLineAnalyzer>(registry.Resolve("Test.CS"));
        Assert.True(registry.IsSupportedFile("Query.sql"));
        Assert.IsType<StubAnalyzer>(registry.Resolve("Module.VB"));

        Assert.False(registry.IsSupportedFile("README"));
        Assert.False(registry.IsSupportedFile("note.txt"));
        Assert.Null(registry.Resolve("note.txt"));
    }

    private sealed class StubAnalyzer(IReadOnlyList<string> extensions) : ISourceLineAnalyzer
    {
        public string LanguageId => "stub";
        public IReadOnlyList<string> SupportedExtensions => extensions;
        public bool CanAnalyze(string filePath)
        {
            var ext = Path.GetExtension(filePath);
            return extensions.Any(e =>
                string.Equals(e.StartsWith('.') ? e : "." + e, ext, StringComparison.OrdinalIgnoreCase));
        }

        public FileAnalysisResult Analyze(
            string filePath,
            string rootDirectory,
            string content,
            string detectedEncoding,
            AnalysisOptions options,
            bool includeLineDetails = false)
            => throw new NotSupportedException();
    }
}
