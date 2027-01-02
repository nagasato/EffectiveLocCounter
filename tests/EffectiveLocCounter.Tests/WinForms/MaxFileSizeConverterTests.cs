using EffectiveLocCounter.WinForms.Controls;

namespace EffectiveLocCounter.Tests.WinForms;

public sealed class MaxFileSizeConverterTests
{
    private const long Mb = MaxFileSizeConverter.BytesPerMegabyte;

    [Theory]
    [InlineData(0L, 0)]
    [InlineData(-1L, 0)]
    [InlineData(-Mb, 0)]
    [InlineData(long.MinValue, 0)]
    public void BytesToMegabytes_ZeroOrNegative_ReturnsZeroUnlimited(long bytes, int expectedMb)
    {
        Assert.Equal(expectedMb, MaxFileSizeConverter.BytesToMegabytes(bytes));
    }

    [Theory]
    [InlineData(1L, 1)]
    [InlineData(1024L, 1)]
    [InlineData(512L * 1024L, 1)]
    [InlineData(Mb - 1L, 1)]
    public void BytesToMegabytes_SubMegabytePositive_RoundsUpToOneMb(long bytes, int expectedMb)
    {
        var actualMb = MaxFileSizeConverter.BytesToMegabytes(bytes);
        Assert.Equal(expectedMb, actualMb);
        Assert.True((long)actualMb * Mb > 0L);
    }

    [Theory]
    [InlineData(Mb, 1)]
    [InlineData(Mb + 1L, 2)]
    [InlineData(2L * Mb, 2)]
    [InlineData(16L * Mb, 16)]
    [InlineData(1024L * Mb, 1024)]
    public void BytesToMegabytes_MegabyteBoundaries_ConvertsCorrectly(long bytes, int expectedMb)
    {
        Assert.Equal(expectedMb, MaxFileSizeConverter.BytesToMegabytes(bytes));
    }

    [Theory]
    [InlineData(1024L * Mb + 1L)]
    [InlineData(1025L * Mb)]
    [InlineData((long)int.MaxValue * Mb)]
    [InlineData(((long)int.MaxValue + 1L) * Mb)]
    [InlineData(long.MaxValue - 1L)]
    [InlineData(long.MaxValue)]
    public void BytesToMegabytes_ExceedsMaximumOrIntRange_ClampsToMaximumWithoutOverflow(long bytes)
    {
        var actualMb = MaxFileSizeConverter.BytesToMegabytes(bytes);
        Assert.Equal(MaxFileSizeConverter.MaxMegabytes, actualMb);
        Assert.Equal((long)MaxFileSizeConverter.MaxMegabytes * Mb, (long)actualMb * Mb);
    }
}
