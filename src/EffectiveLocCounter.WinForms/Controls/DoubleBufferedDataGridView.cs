using System.ComponentModel;

namespace EffectiveLocCounter.WinForms.Controls;

/// <summary>
/// protected の DoubleBuffered を有効化し、チラつきを抑えた DataGridView サブクラス (M-5)。
/// </summary>
internal sealed class DoubleBufferedDataGridView : DataGridView
{
    public DoubleBufferedDataGridView()
    {
        DoubleBuffered = true;
    }
}

/// <summary>
/// DataGridView のヘッダクリックによるソートに対応した BindingList。
/// </summary>
internal sealed class SortableBindingList<T> : BindingList<T>
{
    private bool _isSorted;
    private ListSortDirection _sortDirection = ListSortDirection.Ascending;
    private PropertyDescriptor? _sortProperty;

    public SortableBindingList() { }

    public SortableBindingList(IList<T> list) : base(list) { }

    protected override bool SupportsSortingCore => true;
    protected override bool IsSortedCore => _isSorted;
    protected override ListSortDirection SortDirectionCore => _sortDirection;
    protected override PropertyDescriptor? SortPropertyCore => _sortProperty;

    protected override void ApplySortCore(PropertyDescriptor prop, ListSortDirection direction)
    {
        if (Items is not List<T> list)
        {
            return;
        }

        list.Sort((a, b) =>
        {
            var va = prop.GetValue(a);
            var vb = prop.GetValue(b);

            int cmp;
            if (va is null && vb is null) cmp = 0;
            else if (va is null) cmp = -1;
            else if (vb is null) cmp = 1;
            else if (va is string sa && vb is string sb) cmp = StringComparer.OrdinalIgnoreCase.Compare(sa, sb);
            else if (va is IComparable ca) cmp = ca.CompareTo(vb);
            else cmp = StringComparer.OrdinalIgnoreCase.Compare(va.ToString(), vb.ToString());

            return direction == ListSortDirection.Ascending ? cmp : -cmp;
        });

        _sortProperty = prop;
        _sortDirection = direction;
        _isSorted = true;
        OnListChanged(new ListChangedEventArgs(ListChangedType.Reset, -1));
    }

    protected override void RemoveSortCore()
    {
        _isSorted = false;
        _sortProperty = null;
    }
}
