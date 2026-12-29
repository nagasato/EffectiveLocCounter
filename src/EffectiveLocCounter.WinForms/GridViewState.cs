using System.ComponentModel;

namespace EffectiveLocCounter.WinForms;

/// <summary>
/// DataGridView の再バインドをまたいでソート状態・表示パス形式・選択行・スクロール位置を管理する UI 非依存ヘルパー。
/// </summary>
internal sealed class GridViewState
{
    public string? SortColumnName { get; private set; }

    public ListSortDirection? SortDirection { get; private set; }

    public bool? LastDisplayedUseFullPath { get; private set; }

    /// <summary>
    /// 直近でグリッドに反映したフルパス表示設定を記録する。
    /// </summary>
    public void RecordDisplayedUseFullPath(bool useFullPath)
    {
        LastDisplayedUseFullPath = useFullPath;
    }

    /// <summary>
    /// オプション変更時にグリッドを再構築すべきか（UseFullPath が変化したか）を返す。
    /// </summary>
    public bool ShouldRefreshGridForOptionsChange(bool currentUseFullPath)
    {
        return LastDisplayedUseFullPath != currentUseFullPath;
    }

    /// <summary>
    /// 現在のソート状態を記憶する。0 件絞り込み等で一時的にソートが消えた場合は既存記憶を保持する。
    /// </summary>
    public void CaptureSortState(string? sortedColumnName, ListSortDirection? sortDirection)
    {
        if (string.IsNullOrWhiteSpace(sortedColumnName) || !sortDirection.HasValue)
        {
            return;
        }

        SortColumnName = sortedColumnName;
        SortDirection = sortDirection.Value;
    }

    /// <summary>
    /// フルパス一致（大文字小文字無視）で行インデックスを検索する。見つからない場合は -1。
    /// </summary>
    public static int FindRowIndexByFullPath(IReadOnlyList<string> fullPaths, string? selectedFullPath)
    {
        if (string.IsNullOrEmpty(selectedFullPath))
        {
            return -1;
        }

        for (var i = 0; i < fullPaths.Count; i++)
        {
            if (string.Equals(fullPaths[i], selectedFullPath, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// 復元後の選択行インデックスを決定する。空なら -1、未一致なら先頭行 0 へフォールバックする。
    /// </summary>
    public static int ResolveRestoredRowIndex(int rowCount, int matchedIndex)
    {
        if (rowCount <= 0)
        {
            return -1;
        }

        return matchedIndex >= 0 && matchedIndex < rowCount ? matchedIndex : 0;
    }

    /// <summary>
    /// 再バインド後の FirstDisplayedScrollingRowIndex を計算する。
    /// </summary>
    public static int ComputeFirstDisplayedRowIndex(
        int rowCount,
        int restoredRowIndex,
        bool selectionPreserved,
        int previousSelectedRowIndex,
        int previousFirstDisplayedRowIndex)
    {
        if (rowCount <= 0)
        {
            return -1;
        }

        if (!selectionPreserved)
        {
            return 0;
        }

        if (previousFirstDisplayedRowIndex < 0)
        {
            return -1;
        }

        if (restoredRowIndex >= 0 &&
            previousSelectedRowIndex >= 0 &&
            previousSelectedRowIndex >= previousFirstDisplayedRowIndex)
        {
            var offset = previousSelectedRowIndex - previousFirstDisplayedRowIndex;
            return Math.Clamp(restoredRowIndex - offset, 0, rowCount - 1);
        }

        return Math.Clamp(previousFirstDisplayedRowIndex, 0, rowCount - 1);
    }

    /// <summary>
    /// 再バインド後にプレビューを再読込すべきかを判定する。
    /// </summary>
    public static bool ShouldReloadPreview(
        bool forceReloadPreview,
        int displayedFileCount,
        string? previousSelectedFullPath,
        string? newSelectedFullPath)
    {
        if (displayedFileCount <= 0)
        {
            return false;
        }

        if (forceReloadPreview)
        {
            return true;
        }

        return !string.Equals(previousSelectedFullPath, newSelectedFullPath, StringComparison.OrdinalIgnoreCase);
    }
}
