using System.Text;
using EffectiveLocCounter.Core.IO;
using EffectiveLocCounter.Tests.TestSupport;

namespace EffectiveLocCounter.Tests.Core.IO;

public sealed class TextEncodingDetectorTests
{
    [Fact]
    public void TextEncodingDetector_DetectsUtf8BomNoBomUtf16ShiftJisAndBinary()
    {
        var sample = "// 日本語コメント\nvar 名前 = \"テスト\";\n";

        var detector = new TextEncodingDetector();

        var utf8Bom = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(sample)).ToArray();
        var r1 = detector.DecodeBytes(utf8Bom);
        Assert.Equal("UTF-8 (BOM)", r1.DetectedEncoding);
        Assert.Equal(sample, r1.Content);

        var utf8NoBom = Encoding.UTF8.GetBytes(sample);
        var r2 = detector.DecodeBytes(utf8NoBom);
        Assert.Equal("UTF-8", r2.DetectedEncoding);
        Assert.Equal(sample, r2.Content);

        var utf16Le = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(sample)).ToArray();
        var r3 = detector.DecodeBytes(utf16Le);
        Assert.Equal("UTF-16 LE (BOM)", r3.DetectedEncoding);
        Assert.Equal(sample, r3.Content);

        var utf16Be = Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes(sample)).ToArray();
        var r4 = detector.DecodeBytes(utf16Be);
        Assert.Equal("UTF-16 BE (BOM)", r4.DetectedEncoding);
        Assert.Equal(sample, r4.Content);

        var sjis = Encoding.GetEncoding(932).GetBytes(sample);
        var r5 = detector.DecodeBytes(sjis);
        Assert.Equal("Shift_JIS", r5.DetectedEncoding);
        Assert.Equal(sample, r5.Content);

        var binary = new byte[] { 0x41, 0x42, 0x00, 0x43 };
        var r6 = detector.DecodeBytes(binary);
        Assert.True(r6.IsBinary);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public void TextEncodingDetector_DetectsUtf32LeAndBeBom_AndEmptyContent()
    {
        var sample = "// 日本語\nclass C {}\n";
        var detector = new TextEncodingDetector();

        var utf32LeEnc = new UTF32Encoding(bigEndian: false, byteOrderMark: true);
        var utf32LeBytes = utf32LeEnc.GetPreamble().Concat(utf32LeEnc.GetBytes(sample)).ToArray();
        var leResult = detector.DecodeBytes(utf32LeBytes);
        Assert.False(leResult.IsBinary);
        Assert.Equal("UTF-32 LE (BOM)", leResult.DetectedEncoding);
        Assert.Equal(sample, leResult.Content);

        var utf32BeEnc = new UTF32Encoding(bigEndian: true, byteOrderMark: true);
        var utf32BeBytes = utf32BeEnc.GetPreamble().Concat(utf32BeEnc.GetBytes(sample)).ToArray();
        var beResult = detector.DecodeBytes(utf32BeBytes);
        Assert.False(beResult.IsBinary);
        Assert.Equal("UTF-32 BE (BOM)", beResult.DetectedEncoding);
        Assert.Equal(sample, beResult.Content);

        var emptyResult = detector.DecodeBytes([]);
        Assert.False(emptyResult.IsBinary);
        Assert.Equal(string.Empty, emptyResult.Content);
        Assert.Equal("UTF-8", emptyResult.DetectedEncoding);

        using var temp = new TempDirectoryScope("eloc_empty_file");
        var emptyFile = temp.Combine("Empty.cs");
        File.WriteAllBytes(emptyFile, []);

        var prefixEmpty = detector.ReadPrefixAutoDetect(emptyFile);
        Assert.False(prefixEmpty.IsBinary);
        Assert.Equal(string.Empty, prefixEmpty.Content);
        Assert.Equal("UTF-8", prefixEmpty.DetectedEncoding);
        Assert.False(prefixEmpty.IsTruncated);

        var fullEmpty = detector.ReadAllTextAutoDetect(emptyFile);
        Assert.False(fullEmpty.IsBinary);
        Assert.Equal(string.Empty, fullEmpty.Content);
        Assert.Equal("UTF-8", fullEmpty.DetectedEncoding);
        Assert.False(fullEmpty.IsTruncated);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public void TextEncodingDetector_TruncatedPrefix_TrimsIncompleteUtf8AndUtf16Tails()
    {
        var detector = new TextEncodingDetector();
        var utf8NoBom = new UTF8Encoding(false);
        var utf8Bom = new UTF8Encoding(true);

        // 3バイト文字 'あ' と 4バイト文字 '😀' の途中切れ（BOMなし）
        var full3 = utf8NoBom.GetBytes("abあ");
        Assert.Equal("ab", detector.DecodeBytes(full3[..^1], isTruncatedPrefix: true).Content);
        Assert.Equal("UTF-8", detector.DecodeBytes(full3[..^1], isTruncatedPrefix: true).DetectedEncoding);
        Assert.Equal("ab", detector.DecodeBytes(full3[..^2], isTruncatedPrefix: true).Content);

        var full4 = utf8NoBom.GetBytes("a😀");
        for (var cut = 1; cut <= 3; cut++)
        {
            var r = detector.DecodeBytes(full4[..^cut], isTruncatedPrefix: true);
            Assert.Equal("UTF-8", r.DetectedEncoding);
            Assert.Equal("a", r.Content);
            Assert.True(r.IsTruncated);
        }

        // BOM付き UTF-8 の途中切れ
        var bomFull = utf8Bom.GetPreamble().Concat(utf8NoBom.GetBytes("okあ")).ToArray();
        var bomResult = detector.DecodeBytes(bomFull[..^1], isTruncatedPrefix: true);
        Assert.Equal("UTF-8 (BOM)", bomResult.DetectedEncoding);
        Assert.Equal("ok", bomResult.Content);
        Assert.True(bomResult.IsTruncated);

        // 実ファイルの ReadPrefixAutoDetect でも途中切れマルチバイトを安全に切り落とす
        using var temp = new TempDirectoryScope("eloc_utf8_trunc");
        var filePath = temp.Combine("Trunc.cs");
        File.WriteAllBytes(filePath, utf8NoBom.GetBytes("// あいう"));
        // "// " (3) + 'あ' (3) + 'い' 先頭2バイト = 8バイト
        var filePrefix = detector.ReadPrefixAutoDetect(filePath, maxBytes: 8);
        Assert.True(filePrefix.IsTruncated);
        Assert.Equal("UTF-8", filePrefix.DetectedEncoding);
        Assert.Equal("// あ", filePrefix.Content);

        // UTF-16 LE / BE（BOMあり）奇数バイト切り詰め
        var u16LeBytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("ABC")).ToArray();
        var u16LeResult = detector.DecodeBytes(u16LeBytes[..^1], isTruncatedPrefix: true);
        Assert.Equal("UTF-16 LE (BOM)", u16LeResult.DetectedEncoding);
        Assert.Equal("AB", u16LeResult.Content);

        var u16BeBytes = Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes("ABC")).ToArray();
        var u16BeResult = detector.DecodeBytes(u16BeBytes[..^1], isTruncatedPrefix: true);
        Assert.Equal("UTF-16 BE (BOM)", u16BeResult.DetectedEncoding);
        Assert.Equal("AB", u16BeResult.Content);
    }
}
