using EffectiveLocCounter.Core.Models;
using EffectiveLocCounter.WinForms;

namespace EffectiveLocCounter.Tests.WinForms;

public sealed class ScanDisplayHelperTests
{
    [Fact]
    public void ComputeCompletedProgress_AlignsMaximumAndValueWhenFilesDiscovered()
    {
        // 進捗通知が未到着で Maximum が初期値 100 のまま完了した場合
        Assert.Equal((250, 250), ScanDisplayHelper.ComputeCompletedProgress(discoveredFileCount: 250, currentMaximum: 100));
        Assert.Equal((5, 5), ScanDisplayHelper.ComputeCompletedProgress(discoveredFileCount: 5, currentMaximum: 100));

        // 0 件発見時は Value を 0 にし、既存 Maximum（1 以上）を維持
        Assert.Equal((100, 0), ScanDisplayHelper.ComputeCompletedProgress(discoveredFileCount: 0, currentMaximum: 100));
        Assert.Equal((1, 0), ScanDisplayHelper.ComputeCompletedProgress(discoveredFileCount: 0, currentMaximum: 0));
    }

    [Fact]
    public void FormatPreviewUnavailableText_IncludesFailureMessageWhenPresent()
    {
        var failed = new FailedFileInfo(@"C:\repo\Big.cs", "FileSizeLimitExceeded", "ファイルサイズが上限(10 bytes)を超えています (100 bytes)。");
        Assert.Equal(
            @"プレビュー読込不可: Services\Big.cs (ファイルサイズが上限(10 bytes)を超えています (100 bytes)。)",
            ScanDisplayHelper.FormatPreviewUnavailableText("Services", "Big.cs", failed));

        Assert.Equal(
            @"プレビュー読込不可: .\Note.txt",
            ScanDisplayHelper.FormatPreviewUnavailableText(".", "Note.txt", failed: null));

        var emptyMessageFailure = new FailedFileInfo(@"C:\repo\Empty.cs", "Unknown", "   ");
        Assert.Equal(
            @"プレビュー読込不可: .\Empty.cs",
            ScanDisplayHelper.FormatPreviewUnavailableText(".", "Empty.cs", emptyMessageFailure));
    }
}
