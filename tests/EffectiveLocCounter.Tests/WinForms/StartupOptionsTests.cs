using EffectiveLocCounter.Tests.TestSupport;
using EffectiveLocCounter.WinForms;

namespace EffectiveLocCounter.Tests.WinForms;

[Trait("Category", "Integration")]
public sealed class StartupOptionsTests
{
    [Fact]
    public void ResolveStartupFolder_ReturnsNullForEmptyOrWhitespaceOrMissingPath()
    {
        using var temp = new TempDirectoryScope("eloc_startup_missing");

        Assert.Null(StartupOptions.ResolveStartupFolder([]));
        Assert.Null(StartupOptions.ResolveStartupFolder([""]));
        Assert.Null(StartupOptions.ResolveStartupFolder(["   "]));
        Assert.Null(StartupOptions.ResolveStartupFolder([temp.Combine("does_not_exist")]));
    }

    [Fact]
    public void ResolveStartupFolder_ResolvesExistingDirectoryAndFileParent_IncludingQuotedArguments()
    {
        using var temp = new TempDirectoryScope("eloc_startup");
        var subDir = temp.CreateSubDirectory("repo");
        var filePath = temp.Combine("repo", "Sample.cs");
        File.WriteAllText(filePath, "class Sample {}");

        Assert.Equal(subDir, StartupOptions.ResolveStartupFolder([subDir]));
        Assert.Equal(subDir, StartupOptions.ResolveStartupFolder([$"  \"{subDir}\"  "]));
        Assert.Equal(subDir, StartupOptions.ResolveStartupFolder([filePath]));
        Assert.Equal(subDir, StartupOptions.ResolveStartupFolder([$"\"{filePath}\""]));
    }
}
