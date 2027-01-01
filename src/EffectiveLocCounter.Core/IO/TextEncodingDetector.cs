using System.Text;
using EffectiveLocCounter.Core.Logging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace EffectiveLocCounter.Core.IO;

public sealed record TextReadResult(
    bool IsBinary,
    string Content,
    string DetectedEncoding,
    bool IsTruncated = false);

/// <summary>
/// UTF-32 / UTF-8(BOM) / UTF-16 LE・BE(BOM) / 厳密UTF-8 / Shift_JIS(CP932) の自動判別読込。
/// </summary>
public sealed class TextEncodingDetector
{
    private static readonly UTF8Encoding StrictUtf8NoBom = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly Encoding ShiftJisEncoding;
    private readonly ILogger<TextEncodingDetector> _logger;

    static TextEncodingDetector()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        ShiftJisEncoding = Encoding.GetEncoding(932);
    }

    public TextEncodingDetector(ILogger<TextEncodingDetector>? logger = null)
    {
        _logger = logger ?? NullLogger<TextEncodingDetector>.Instance;
    }

    public TextReadResult ReadAllTextAutoDetect(string filePath)
    {
        var bytes = File.ReadAllBytes(filePath);
        return DecodeBytesCore(bytes, isTruncatedPrefix: false, filePath);
    }

    public async Task<TextReadResult> ReadAllTextAutoDetectAsync(string filePath, CancellationToken cancellationToken = default)
    {
        var bytes = await File.ReadAllBytesAsync(filePath, cancellationToken).ConfigureAwait(false);
        return DecodeBytesCore(bytes, isTruncatedPrefix: false, filePath);
    }

    /// <summary>
    /// 先頭最大 maxBytes バイトのみ読み込み、自動生成ヘッダの先行判定用にデコードする。
    /// </summary>
    public TextReadResult ReadPrefixAutoDetect(string filePath, int maxBytes = 4096)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var toRead = (int)Math.Min(maxBytes, fs.Length);
        if (toRead == 0)
        {
            return new TextReadResult(false, string.Empty, "UTF-8");
        }

        var buffer = new byte[toRead];
        var totalRead = 0;
        while (totalRead < toRead)
        {
            var read = fs.Read(buffer, totalRead, toRead - totalRead);
            if (read == 0) break;
            totalRead += read;
        }

        var slice = totalRead == toRead ? buffer : buffer[..totalRead];
        return DecodeBytesCore(slice, isTruncatedPrefix: fs.Length > totalRead, filePath, logFallback: false);
    }

    public TextReadResult DecodeBytes(byte[] bytes, bool isTruncatedPrefix = false)
        => DecodeBytesCore(bytes, isTruncatedPrefix, filePath: null, logFallback: true);

    private TextReadResult DecodeBytesCore(byte[] bytes, bool isTruncatedPrefix, string? filePath, bool logFallback = true)
    {
        if (bytes.Length == 0)
        {
            return new TextReadResult(false, string.Empty, "UTF-8", isTruncatedPrefix);
        }

        // 1. UTF-32 BOM (must be checked BEFORE UTF-16 LE because FF FE 00 00 starts with FF FE)
        if (bytes.Length >= 4)
        {
            if (bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0x00 && bytes[3] == 0x00)
            {
                var enc = new UTF32Encoding(bigEndian: false, byteOrderMark: true);
                return new TextReadResult(false, enc.GetString(bytes, 4, bytes.Length - 4), "UTF-32 LE (BOM)", isTruncatedPrefix);
            }
            if (bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0xFE && bytes[3] == 0xFF)
            {
                var enc = new UTF32Encoding(bigEndian: true, byteOrderMark: true);
                return new TextReadResult(false, enc.GetString(bytes, 4, bytes.Length - 4), "UTF-32 BE (BOM)", isTruncatedPrefix);
            }
        }

        // 2. UTF-8 BOM
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            var length = TrimIncompleteUtf8Tail(bytes, 3, bytes.Length - 3, isTruncatedPrefix);
            var text = Encoding.UTF8.GetString(bytes, 3, length);
            return new TextReadResult(false, text, "UTF-8 (BOM)", isTruncatedPrefix);
        }

        // 3. UTF-16 LE / BE BOM
        if (bytes.Length >= 2)
        {
            if (bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                var byteCount = bytes.Length - 2;
                if (isTruncatedPrefix && (byteCount & 1) == 1) byteCount--;
                return new TextReadResult(false, Encoding.Unicode.GetString(bytes, 2, byteCount), "UTF-16 LE (BOM)", isTruncatedPrefix);
            }
            if (bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                var byteCount = bytes.Length - 2;
                if (isTruncatedPrefix && (byteCount & 1) == 1) byteCount--;
                return new TextReadResult(false, Encoding.BigEndianUnicode.GetString(bytes, 2, byteCount), "UTF-16 BE (BOM)", isTruncatedPrefix);
            }
        }

        // 4. BOMなしファイルに NUL バイトが含まれていればバイナリ扱い
        if (Array.IndexOf(bytes, (byte)0x00) >= 0)
        {
            return new TextReadResult(true, string.Empty, "Binary", isTruncatedPrefix);
        }

        // 5. 厳密 UTF-8 検証（プレフィックス途中切れは末尾の不完全マルチバイトを除外して検証）
        try
        {
            var utf8Len = TrimIncompleteUtf8Tail(bytes, 0, bytes.Length, isTruncatedPrefix);
            var text = StrictUtf8NoBom.GetString(bytes, 0, utf8Len);
            return new TextReadResult(false, text, "UTF-8", isTruncatedPrefix);
        }
        catch (DecoderFallbackException)
        {
            // 6. Shift_JIS (CP932) フォールバック（プレフィックス読込時は重複警告を抑止する）
            if (logFallback)
            {
                _logger.EncodingFallbackToShiftJis(filePath ?? "<bytes>", "Shift_JIS");
            }
            var text = ShiftJisEncoding.GetString(bytes);
            return new TextReadResult(false, text, "Shift_JIS", isTruncatedPrefix);
        }
    }

    /// <summary>
    /// ストリーミングで行数のみを高速計測する（SourceLineNormalizer と同一の末尾改行・0バイト規約）。
    /// </summary>
    public static int CountPhysicalLines(string content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return 0;
        }

        var lines = 0;
        var i = 0;
        var n = content.Length;
        while (i < n)
        {
            lines++;
            while (i < n && content[i] != '\r' && content[i] != '\n')
            {
                i++;
            }

            if (i < n)
            {
                if (content[i] == '\r' && i + 1 < n && content[i + 1] == '\n')
                {
                    i += 2;
                }
                else
                {
                    i++;
                }
            }
        }

        return lines;
    }

    private static int TrimIncompleteUtf8Tail(byte[] bytes, int offset, int count, bool isTruncatedPrefix)
    {
        if (!isTruncatedPrefix || count == 0)
        {
            return count;
        }

        // UTF-8 マルチバイトの途中で切れている場合、末尾最大3バイトを巻き戻して切り落とす
        var end = offset + count;
        var checkStart = Math.Max(offset, end - 3);
        for (var i = end - 1; i >= checkStart; i--)
        {
            var b = bytes[i];
            if ((b & 0x80) == 0)
            {
                return count; // ASCIIで終端している
            }

            if ((b & 0xC0) == 0xC0)
            {
                // リードバイトを発見：必要バイト数を算出
                int expectedLen;
                if ((b & 0xE0) == 0xC0) expectedLen = 2;
                else if ((b & 0xF0) == 0xE0) expectedLen = 3;
                else if ((b & 0xF8) == 0xF0) expectedLen = 4;
                else return count;

                var available = end - i;
                return available < expectedLen ? i - offset : count;
            }
        }

        return count;
    }
}
