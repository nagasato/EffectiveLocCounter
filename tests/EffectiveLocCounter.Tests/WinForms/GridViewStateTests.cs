using System.ComponentModel;
using EffectiveLocCounter.WinForms;

namespace EffectiveLocCounter.Tests.WinForms;

public sealed class GridViewStateTests
{
    [Fact]
    public void ShouldRefreshGridForOptionsChange_ReturnsTrueBeforeFirstRecordAndOnlyOnToggle()
    {
        var state = new GridViewState();

        // 初回記録前はどちらの値でも再構築が必要
        Assert.Null(state.LastDisplayedUseFullPath);
        Assert.True(state.ShouldRefreshGridForOptionsChange(false));
        Assert.True(state.ShouldRefreshGridForOptionsChange(true));

        state.RecordDisplayedUseFullPath(false);
        Assert.False(state.LastDisplayedUseFullPath);
        // 同一 UseFullPath の場合は他ルール変更で再構築しない
        Assert.False(state.ShouldRefreshGridForOptionsChange(false));
        Assert.True(state.ShouldRefreshGridForOptionsChange(true));

        state.RecordDisplayedUseFullPath(true);
        Assert.True(state.LastDisplayedUseFullPath);
        Assert.False(state.ShouldRefreshGridForOptionsChange(true));
        Assert.True(state.ShouldRefreshGridForOptionsChange(false));
    }

    [Fact]
    public void CaptureSortState_PreservesAndUpdatesSortAndIgnoresClearedGridState()
    {
        var state = new GridViewState();

        Assert.Null(state.SortColumnName);
        Assert.Null(state.SortDirection);

        state.CaptureSortState("colEffectiveLines", ListSortDirection.Descending);
        Assert.Equal("colEffectiveLines", state.SortColumnName);
        Assert.Equal(ListSortDirection.Descending, state.SortDirection);

        // 0 件絞り込み等で一時的にソート状態が消えても既存記憶を保持する
        state.CaptureSortState(null, null);
        state.CaptureSortState(string.Empty, ListSortDirection.Ascending);
        state.CaptureSortState("   ", ListSortDirection.Ascending);
        state.CaptureSortState("colFileName", null);
        Assert.Equal("colEffectiveLines", state.SortColumnName);
        Assert.Equal(ListSortDirection.Descending, state.SortDirection);

        // 有効な列名と方向が渡された場合は更新する
        state.CaptureSortState("colFileName", ListSortDirection.Ascending);
        Assert.Equal("colFileName", state.SortColumnName);
        Assert.Equal(ListSortDirection.Ascending, state.SortDirection);
    }

    [Theory]
    [InlineData(@"C:\src\B.cs", 1)]
    [InlineData(@"c:\src\b.cs", 1)]
    [InlineData(@"C:\SRC\C.CS", 2)]
    [InlineData(@"C:\src\Missing.cs", -1)]
    [InlineData(null, -1)]
    [InlineData("", -1)]
    public void FindRowIndexByFullPath_MatchesOrdinalIgnoreCase(string? target, int expected)
    {
        string[] paths = [@"C:\src\A.cs", @"C:\src\B.cs", @"C:\src\C.cs"];

        Assert.Equal(expected, GridViewState.FindRowIndexByFullPath(paths, target));
    }

    [Fact]
    public void FindRowIndexByFullPath_EmptyListReturnsMinusOne()
    {
        Assert.Equal(-1, GridViewState.FindRowIndexByFullPath([], @"C:\src\A.cs"));
    }

    [Theory]
    [InlineData(0, 0, -1)]
    [InlineData(0, -1, -1)]
    [InlineData(5, 2, 2)]
    [InlineData(5, -1, 0)]
    [InlineData(5, 5, 0)]
    [InlineData(5, 10, 0)]
    public void ResolveRestoredRowIndex_HandlesEmptyMatchedAndFallback(int rowCount, int matchedIndex, int expected)
    {
        Assert.Equal(expected, GridViewState.ResolveRestoredRowIndex(rowCount, matchedIndex));
    }

    [Fact]
    public void ComputeFirstDisplayedRowIndex_PreservesViewportOffset()
    {
        // 前回 first=10, selected=13（offset=3）→ 再バインド後 selected=20 なら first=17
        var result = GridViewState.ComputeFirstDisplayedRowIndex(
            rowCount: 50,
            restoredRowIndex: 20,
            selectionPreserved: true,
            previousSelectedRowIndex: 13,
            previousFirstDisplayedRowIndex: 10);

        Assert.Equal(17, result);
    }

    [Fact]
    public void ComputeFirstDisplayedRowIndex_ClampsOnRowMovementAndShrink()
    {
        // 上端クランプ: offset=5 で restored=2 → 0
        var clampedLow = GridViewState.ComputeFirstDisplayedRowIndex(
            rowCount: 20,
            restoredRowIndex: 2,
            selectionPreserved: true,
            previousSelectedRowIndex: 10,
            previousFirstDisplayedRowIndex: 5);
        Assert.Equal(0, clampedLow);

        // 下端クランプ（絞り込み縮小）: 画面外上方ケースで previousFirst=25, rowCount=10 → 9
        var clampedHigh = GridViewState.ComputeFirstDisplayedRowIndex(
            rowCount: 10,
            restoredRowIndex: 2,
            selectionPreserved: true,
            previousSelectedRowIndex: 2,
            previousFirstDisplayedRowIndex: 25);
        Assert.Equal(9, clampedHigh);
    }

    [Fact]
    public void ComputeFirstDisplayedRowIndex_KeepsPreviousFirstWhenSelectedWasAboveViewport()
    {
        // 選択行(5)がビューポート(20..)より上方にあった場合は前回先頭行を維持
        var result = GridViewState.ComputeFirstDisplayedRowIndex(
            rowCount: 50,
            restoredRowIndex: 3,
            selectionPreserved: true,
            previousSelectedRowIndex: 5,
            previousFirstDisplayedRowIndex: 20);

        Assert.Equal(20, result);
    }

    [Fact]
    public void ComputeFirstDisplayedRowIndex_ReturnsZeroOnFallbackAndMinusOneWhenEmpty()
    {
        // 選択行が消えて先頭行フォールバックした際は 0 復帰
        Assert.Equal(0, GridViewState.ComputeFirstDisplayedRowIndex(
            rowCount: 30,
            restoredRowIndex: 0,
            selectionPreserved: false,
            previousSelectedRowIndex: 15,
            previousFirstDisplayedRowIndex: 12));

        // 空一覧時は -1
        Assert.Equal(-1, GridViewState.ComputeFirstDisplayedRowIndex(
            rowCount: 0,
            restoredRowIndex: -1,
            selectionPreserved: false,
            previousSelectedRowIndex: 0,
            previousFirstDisplayedRowIndex: 0));

        // 前回先頭行が負値（未表示）の場合は -1
        Assert.Equal(-1, GridViewState.ComputeFirstDisplayedRowIndex(
            rowCount: 10,
            restoredRowIndex: 2,
            selectionPreserved: true,
            previousSelectedRowIndex: 2,
            previousFirstDisplayedRowIndex: -1));
    }

    [Theory]
    [InlineData(false, 5, @"C:\src\A.cs", @"C:\src\A.cs", false)]
    [InlineData(false, 5, @"C:\src\A.cs", @"c:\src\a.cs", false)]
    [InlineData(false, 5, @"C:\src\A.cs", @"C:\src\B.cs", true)]
    [InlineData(false, 5, null, @"C:\src\A.cs", true)]
    [InlineData(true, 5, @"C:\src\A.cs", @"C:\src\A.cs", true)]
    [InlineData(true, 0, @"C:\src\A.cs", @"C:\src\A.cs", false)]
    [InlineData(false, 0, @"C:\src\A.cs", null, false)]
    public void ShouldReloadPreview_EvaluatesReloadConditions(
        bool forceReload,
        int displayedFileCount,
        string? previousPath,
        string? newPath,
        bool expected)
    {
        Assert.Equal(expected, GridViewState.ShouldReloadPreview(forceReload, displayedFileCount, previousPath, newPath));
    }
}
