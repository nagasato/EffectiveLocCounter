using EffectiveLocCounter.WinForms.Controls;

namespace EffectiveLocCounter.Tests;

public sealed class LinePreviewTextHelperTests
{
    [Fact]
    public void TabConstants_AreConsistent()
    {
        Assert.Equal(4, LinePreviewTextHelper.TabWidth);
        Assert.Equal("    ", LinePreviewTextHelper.TabSpaces);
        Assert.Equal(LinePreviewTextHelper.TabWidth, LinePreviewTextHelper.TabSpaces.Length);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("var x = 1;", "var x = 1;")]
    [InlineData("\tvar x = 1;", "    var x = 1;")]
    [InlineData("\t\tvar x = 1;", "        var x = 1;")]
    [InlineData("a\tb\tc\t", "a    b    c    ")]
    [InlineData("\tvar ok = a && b;", "    var ok = a && b;")]
    public void ExpandTabs_ReplacesEachTabWithFourSpaces(string input, string expected)
    {
        var actual = LinePreviewTextHelper.ExpandTabs(input);
        Assert.Equal(expected, actual);
        Assert.DoesNotContain('\t', actual);
    }

    [Fact]
    public void ExpandTabs_WithoutTabs_ReturnsSameInstance()
    {
        const string input = "public sealed class Sample {}";
        Assert.Same(input, LinePreviewTextHelper.ExpandTabs(input));
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("abc", 3)]
    [InlineData("\t", 4)]
    [InlineData("\t\tabc", 11)]
    [InlineData("a\tb", 6)]
    [InlineData("日本語", 6)]
    [InlineData("\t日本語\tabc", 17)]
    public void EstimateMonospaceColumns_MatchesExpectedAndExpandedText(string input, int expectedColumns)
    {
        var expanded = LinePreviewTextHelper.ExpandTabs(input);

        Assert.Equal(expectedColumns, LinePreviewTextHelper.EstimateMonospaceColumns(input));
        Assert.Equal(expectedColumns, LinePreviewTextHelper.EstimateMonospaceColumns(expanded));
    }

    [Fact]
    public void EstimatePixelWidth_PrefersWiderProportionalLineAndHandlesTabsAndWideChars()
    {
        var widths = new int[LinePreviewTextHelper.AsciiCount];
        Array.Fill(widths, 8);
        widths[' ' - LinePreviewTextHelper.AsciiMin] = 4;
        widths['i' - LinePreviewTextHelper.AsciiMin] = 3;
        widths['W' - LinePreviewTextHelper.AsciiMin] = 14;

        var narrowLong = new string('i', 40); // 120px
        var wideShort = new string('W', 15);  // 210px

        Assert.True(
            LinePreviewTextHelper.EstimatePixelWidth(wideShort, widths, 16) >
            LinePreviewTextHelper.EstimatePixelWidth(narrowLong, widths, 16));

        // '\t' = 4 * 4 = 16, "あ" = 16, 'W' = 14, 'i' = 3 => 49
        Assert.Equal(49, LinePreviewTextHelper.EstimatePixelWidth("\tあWi", widths, 16));
    }
}
