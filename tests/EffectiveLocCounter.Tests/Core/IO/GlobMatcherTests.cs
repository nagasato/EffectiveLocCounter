using EffectiveLocCounter.Core.IO;

namespace EffectiveLocCounter.Tests.Core.IO;

public sealed class GlobMatcherTests
{
    [Theory]
    [InlineData("MainForm.Designer.cs", "*.Designer.cs", true)]
    [InlineData("MAINFORM.DESIGNER.CS", "*.designer.cs", true)]
    [InlineData("MainForm.cs", "*.Designer.cs", false)]
    [InlineData("File1.cs", "File?.cs", true)]
    [InlineData("File10.cs", "File?.cs", false)]
    [InlineData("File.cs", "File?.cs", false)]
    [InlineData("Sample.g.cs", "  *.g.cs  ", true)]
    [InlineData("Sample.cs", "", false)]
    [InlineData("Sample.cs", "   ", false)]
    public void IsMatch_WildcardStarAndQuestionMark_MatchesCaseInsensitive(string input, string pattern, bool expected)
    {
        Assert.Equal(expected, GlobMatcher.IsMatch(input, pattern));
    }

    [Theory]
    [InlineData("Foo.cs", "Foo.cs", true)]
    [InlineData("FooXcs", "Foo.cs", false)]
    [InlineData("[a]+(1)^$.cs", "[a]+(1)^$.cs", true)]
    [InlineData("a+(1)^$.cs", "[a]+(1)^$.cs", false)]
    public void IsMatch_EscapesRegexMetaCharacters(string input, string pattern, bool expected)
    {
        Assert.Equal(expected, GlobMatcher.IsMatch(input, pattern));
    }

    [Fact]
    public void MatchesAny_HandlesEmptyPatternsFileNameAndNormalizedRelativePath()
    {
        // 空配列は常に false
        Assert.False(GlobMatcher.MatchesAny("Foo.cs", "src/Foo.cs", []));

        // 空白要素はスキップし、'/' 非含有パターンは fileName のみで判定
        string[] fileNamePatterns = ["   ", "*.g.cs"];
        Assert.True(GlobMatcher.MatchesAny("Model.G.cs", "sub/Model.G.cs", fileNamePatterns));
        Assert.False(GlobMatcher.MatchesAny("Model.cs", "sub.g.cs/Model.cs", fileNamePatterns));

        // '/' または '\' を含むパターンは '\' -> '/' 正規化後の relativePath に対して大文字小文字無視で判定
        string[] pathPatterns = [@"Generated\**\*.cs", "obj/*.cs"];
        Assert.True(GlobMatcher.MatchesAny("Foo.cs", @"generated\sub\Foo.cs", pathPatterns));
        Assert.True(GlobMatcher.MatchesAny("Bar.cs", "OBJ/Bar.cs", pathPatterns));
        Assert.False(GlobMatcher.MatchesAny("Baz.cs", @"src\Baz.cs", pathPatterns));
    }
}
