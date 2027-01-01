using System.ComponentModel;
using System.Text;
using EffectiveLocCounter.Core.Models;

namespace EffectiveLocCounter.WinForms.Controls;

/// <summary>
/// 大容量ファイルでも高速描画できる仮想モード＋OwnerDrawの行レベル色分けプレビューListView (M-5)。
/// ・e.SubItem.Text（Win32 259文字切捨て罠）を使わずメモリ上の LineAnalysisInfo から直接描画
/// ・TextFormatFlags.NoPrefix により C# の '&amp;&amp;' ニーモニック化けを完全防止
/// ・最長行のO(N)幅計算で横スクロールを正確に確保
/// </summary>
public sealed class LinePreviewListView : ListView
{
    private const TextFormatFlags CodeDrawFlags =
        TextFormatFlags.NoPrefix |
        TextFormatFlags.SingleLine |
        TextFormatFlags.VerticalCenter |
        TextFormatFlags.Left;

    private const TextFormatFlags RightAlignedFlags =
        TextFormatFlags.NoPrefix |
        TextFormatFlags.SingleLine |
        TextFormatFlags.VerticalCenter |
        TextFormatFlags.Right;

    private const TextFormatFlags CenterBadgeFlags =
        TextFormatFlags.NoPrefix |
        TextFormatFlags.SingleLine |
        TextFormatFlags.VerticalCenter |
        TextFormatFlags.HorizontalCenter;

    private const TextFormatFlags MeasureSingleCharFlags =
        TextFormatFlags.NoPrefix |
        TextFormatFlags.SingleLine |
        TextFormatFlags.NoPadding;

    private const int FullMeasureLineThreshold = 64;
    private const int CandidateLineCount = 8;

    private IReadOnlyList<LineAnalysisInfo> _lines = [];
    private Font _monoFont;
    private Font _badgeFont;
    private readonly int[] _charWidths = new int[LinePreviewTextHelper.CachedCharCount];
    private int _wideCharWidth = 14;
    private int _zoomWheelDeltaRemainder;
    private readonly Dictionary<Color, SolidBrush> _brushCache = [];
    private readonly Pen _gridPen = new(Color.FromArgb(235, 235, 235));

    public event EventHandler<LineAnalysisInfo?>? SelectedLineChanged;
    public event EventHandler<int>? ZoomStepsRequested;
    public event EventHandler? ZoomResetRequested;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public new ColumnHeaderCollection Columns => base.Columns;

    public LinePreviewListView()
    {
        View = View.Details;
        VirtualMode = true;
        OwnerDraw = true;
        DoubleBuffered = true;
        FullRowSelect = true;
        HideSelection = false;
        GridLines = false;
        HeaderStyle = ColumnHeaderStyle.Nonclickable;

        var defaultCode = FontSetting.CreateDefaultCodePreview();
        var defaultUi = FontSetting.CreateDefaultUi();
        _monoFont = FontFactory.CreateFont(defaultCode, FontTargetKind.CodePreview);
        _badgeFont = FontFactory.CreateFont(
            defaultUi,
            FontTargetKind.Ui,
            sizeOverride: FontSettingsHelper.ComputeBadgeFontSize(defaultCode.Size));
        Font = _monoFont;
        RebuildCharWidthCache();

        Columns.Add("行", 62, HorizontalAlignment.Right);
        Columns.Add("判定", 104, HorizontalAlignment.Center);
        Columns.Add("コード", 900, HorizontalAlignment.Left);
        UpdateLineNumberAndBadgeColumnWidths();

        RetrieveVirtualItem += OnRetrieveVirtualItem;
        DrawColumnHeader += OnDrawColumnHeader;
        DrawItem += (_, _) => { /* DrawSubItem で全列描画 */ };
        DrawSubItem += OnDrawSubItem;
        SelectedIndexChanged += OnSelectedIndexChanged;
        KeyDown += OnPreviewKeyDown;
    }

    public void SetLines(IReadOnlyList<LineAnalysisInfo> lines)
    {
        BeginUpdate();
        try
        {
            _lines = lines;
            VirtualListSize = 0;
            VirtualListSize = lines.Count;
            UpdateLineNumberAndBadgeColumnWidths();
            UpdateCodeColumnWidth(lines);
        }
        finally
        {
            EndUpdate();
        }
        Invalidate();
    }

    public void ClearLines() => SetLines([]);

    public void ApplyFonts(FontSetting codeSetting, FontSetting uiSetting)
    {
        var badgeUiSetting = new FontSetting
        {
            FamilyName = uiSetting.FamilyName,
            Size = uiSetting.Size,
            Bold = false,
            Italic = false
        };
        var newMonoFont = FontFactory.CreateFont(codeSetting, FontTargetKind.CodePreview);
        var newBadgeFont = FontFactory.CreateFont(
            badgeUiSetting,
            FontTargetKind.Ui,
            sizeOverride: FontSettingsHelper.ComputeBadgeFontSize(codeSetting.Size));

        var monoChanged = FontFactory.ShouldReplaceFont(_monoFont, newMonoFont);
        var badgeChanged = FontFactory.ShouldReplaceFont(_badgeFont, newBadgeFont);

        if (!monoChanged && !badgeChanged)
        {
            newMonoFont.Dispose();
            newBadgeFont.Dispose();
            return;
        }

        Font? oldMonoFont = null;
        Font? oldBadgeFont = null;

        if (monoChanged)
        {
            oldMonoFont = _monoFont;
        }
        else
        {
            newMonoFont.Dispose();
        }

        if (badgeChanged)
        {
            oldBadgeFont = _badgeFont;
        }
        else
        {
            newBadgeFont.Dispose();
        }

        BeginUpdate();
        try
        {
            if (monoChanged)
            {
                _monoFont = newMonoFont;
                Font = newMonoFont;
                RebuildCharWidthCache();
            }

            if (badgeChanged)
            {
                _badgeFont = newBadgeFont;
            }

            UpdateLineNumberAndBadgeColumnWidths();
            UpdateCodeColumnWidth(_lines);
        }
        finally
        {
            EndUpdate();
        }

        FontFactory.DisposeIfUnused(oldMonoFont, this);
        oldBadgeFont?.Dispose();
        Invalidate();
    }

    private void UpdateLineNumberAndBadgeColumnWidths()
    {
        var maxLineNumber = 99999;
        for (var i = _lines.Count - 1; i >= 0; i--)
        {
            if (_lines[i].LineNumber > maxLineNumber)
            {
                maxLineNumber = _lines[i].LineNumber;
            }
        }

        var lineNumberSample = maxLineNumber.ToString();
        var lineNumberMeasured = TextRenderer.MeasureText(
            lineNumberSample,
            _monoFont,
            new Size(int.MaxValue, int.MaxValue),
            RightAlignedFlags);
        Columns[0].Width = Math.Max(54, lineNumberMeasured.Width + 16);

        var maxBadgeWidth = 0;
        foreach (var classification in Enum.GetValues<LineClassification>())
        {
            var (_, _, _, _, label) = GetStyle(classification);
            var badgeMeasured = TextRenderer.MeasureText(
                label,
                _badgeFont,
                new Size(int.MaxValue, int.MaxValue),
                CenterBadgeFlags);
            if (badgeMeasured.Width > maxBadgeWidth)
            {
                maxBadgeWidth = badgeMeasured.Width;
            }
        }
        Columns[1].Width = Math.Max(88, maxBadgeWidth + 22);
    }

    private void RebuildCharWidthCache()
    {
        var maxSize = new Size(int.MaxValue, int.MaxValue);
        for (var code = LinePreviewTextHelper.AsciiMin; code <= LinePreviewTextHelper.AsciiMax; code++)
        {
            var ch = ((char)code).ToString();
            var width = TextRenderer.MeasureText(ch, _monoFont, maxSize, MeasureSingleCharFlags).Width;
            _charWidths[code - LinePreviewTextHelper.AsciiMin] = Math.Max(1, width);
        }

        var spaceWidth = _charWidths[0];
        for (var code = LinePreviewTextHelper.AsciiMax + 1; code < LinePreviewTextHelper.Latin1PrintableMin; code++)
        {
            _charWidths[code - LinePreviewTextHelper.AsciiMin] = spaceWidth;
        }

        for (var code = LinePreviewTextHelper.Latin1PrintableMin; code <= LinePreviewTextHelper.Latin1Max; code++)
        {
            var ch = ((char)code).ToString();
            var width = TextRenderer.MeasureText(ch, _monoFont, maxSize, MeasureSingleCharFlags).Width;
            _charWidths[code - LinePreviewTextHelper.AsciiMin] = Math.Max(1, width);
        }

        _wideCharWidth = Math.Max(
            1,
            TextRenderer.MeasureText("あ", _monoFont, maxSize, MeasureSingleCharFlags).Width);
    }

    private void UpdateCodeColumnWidth(IReadOnlyList<LineAnalysisInfo> lines)
    {
        var minWidth = Math.Max(400, ClientSize.Width - Columns[0].Width - Columns[1].Width - 24);
        if (lines.Count == 0)
        {
            Columns[2].Width = minWidth;
            return;
        }

        var maxSize = new Size(int.MaxValue, int.MaxValue);
        var maxMeasuredWidth = 0;

        if (lines.Count <= FullMeasureLineThreshold)
        {
            for (var i = 0; i < lines.Count; i++)
            {
                var width = TextRenderer.MeasureText(
                    LinePreviewTextHelper.ExpandTabs(lines[i].Text),
                    _monoFont,
                    maxSize,
                    CodeDrawFlags).Width;
                if (width > maxMeasuredWidth)
                {
                    maxMeasuredWidth = width;
                }
            }
        }
        else
        {
            // 大容量ファイルでは比例幅キャッシュによる概算幅上位候補と等幅最長行だけを実測する
            Span<int> topIndices = stackalloc int[CandidateLineCount];
            Span<int> topScores = stackalloc int[CandidateLineCount];
            topIndices.Fill(-1);
            topScores.Fill(-1);

            var longestMonoIndex = -1;
            var maxMonoScore = -1;

            for (var i = 0; i < lines.Count; i++)
            {
                var text = lines[i].Text;
                var pxScore = LinePreviewTextHelper.EstimatePixelWidth(text, _charWidths, _wideCharWidth);
                if (pxScore > topScores[CandidateLineCount - 1])
                {
                    var insertAt = CandidateLineCount - 1;
                    while (insertAt > 0 && pxScore > topScores[insertAt - 1])
                    {
                        topScores[insertAt] = topScores[insertAt - 1];
                        topIndices[insertAt] = topIndices[insertAt - 1];
                        insertAt--;
                    }
                    topScores[insertAt] = pxScore;
                    topIndices[insertAt] = i;
                }

                var monoScore = LinePreviewTextHelper.EstimateMonospaceColumns(text);
                if (monoScore > maxMonoScore)
                {
                    maxMonoScore = monoScore;
                    longestMonoIndex = i;
                }
            }

            var monoIncluded = false;
            for (var i = 0; i < CandidateLineCount; i++)
            {
                var idx = topIndices[i];
                if (idx < 0)
                {
                    continue;
                }

                if (idx == longestMonoIndex)
                {
                    monoIncluded = true;
                }

                var width = TextRenderer.MeasureText(
                    LinePreviewTextHelper.ExpandTabs(lines[idx].Text),
                    _monoFont,
                    maxSize,
                    CodeDrawFlags).Width;
                if (width > maxMeasuredWidth)
                {
                    maxMeasuredWidth = width;
                }
            }

            if (longestMonoIndex >= 0 && !monoIncluded)
            {
                var width = TextRenderer.MeasureText(
                    LinePreviewTextHelper.ExpandTabs(lines[longestMonoIndex].Text),
                    _monoFont,
                    maxSize,
                    CodeDrawFlags).Width;
                if (width > maxMeasuredWidth)
                {
                    maxMeasuredWidth = width;
                }
            }
        }

        Columns[2].Width = Math.Clamp(maxMeasuredWidth + 32, minWidth, 12000);
    }

    private void OnRetrieveVirtualItem(object? sender, RetrieveVirtualItemEventArgs e)
    {
        // 実描画は OnDrawSubItem で _lines[index] を直接参照するため最小ダミーのみ生成
        var item = new ListViewItem(string.Empty);
        item.SubItems.Add(string.Empty);
        item.SubItems.Add(string.Empty);
        e.Item = item;
    }

    private void OnDrawColumnHeader(object? sender, DrawListViewColumnHeaderEventArgs e)
    {
        e.DrawDefault = true;
    }

    private void OnDrawSubItem(object? sender, DrawListViewSubItemEventArgs e)
    {
        if (e.ItemIndex < 0 || e.ItemIndex >= _lines.Count)
        {
            return;
        }

        var info = _lines[e.ItemIndex];
        var isSelected = e.Item?.Selected == true;
        var (bgColor, fgColor, badgeBg, badgeFg, badgeText) = GetStyle(info.PrimaryClassification);

        var rowBg = isSelected ? Color.FromArgb(204, 228, 255) : bgColor;
        e.Graphics.FillRectangle(GetBrush(rowBg), e.Bounds);

        // 下端の極薄区切り線
        e.Graphics.DrawLine(_gridPen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);

        if (e.ColumnIndex == 0)
        {
            var rect = new Rectangle(e.Bounds.X, e.Bounds.Y, Math.Max(0, e.Bounds.Width - 6), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, info.LineNumber.ToString(), _monoFont, rect, Color.DimGray, RightAlignedFlags);
        }
        else if (e.ColumnIndex == 1)
        {
            var badgeRect = new Rectangle(
                e.Bounds.X + 4,
                e.Bounds.Y + 2,
                Math.Max(0, e.Bounds.Width - 8),
                Math.Max(0, e.Bounds.Height - 4));
            e.Graphics.FillRectangle(GetBrush(badgeBg), badgeRect);
            TextRenderer.DrawText(e.Graphics, badgeText, _badgeFont, badgeRect, badgeFg, CenterBadgeFlags);
        }
        else if (e.ColumnIndex == 2)
        {
            var textRect = new Rectangle(e.Bounds.X + 6, e.Bounds.Y, Math.Max(0, e.Bounds.Width - 8), e.Bounds.Height);
            var textColor = isSelected ? Color.Black : fgColor;
            var displayText = LinePreviewTextHelper.ExpandTabs(info.Text);
            TextRenderer.DrawText(e.Graphics, displayText, _monoFont, textRect, textColor, CodeDrawFlags);
        }
    }

    private void OnSelectedIndexChanged(object? sender, EventArgs e)
    {
        if (SelectedIndices.Count > 0)
        {
            var idx = SelectedIndices[0];
            if (idx >= 0 && idx < _lines.Count)
            {
                SelectedLineChanged?.Invoke(this, _lines[idx]);
                return;
            }
        }
        SelectedLineChanged?.Invoke(this, null);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if ((ModifierKeys & Keys.Control) != 0 && e.Delta != 0)
        {
            var (steps, nextRemainder) = FontSettingsHelper.ConsumeZoomWheelDelta(
                _zoomWheelDeltaRemainder,
                e.Delta,
                SystemInformation.MouseWheelScrollDelta);
            _zoomWheelDeltaRemainder = nextRemainder;
            if (steps != 0)
            {
                ZoomStepsRequested?.Invoke(this, steps);
            }
            if (e is HandledMouseEventArgs hme)
            {
                hme.Handled = true;
            }
            return;
        }

        _zoomWheelDeltaRemainder = 0;
        base.OnMouseWheel(e);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        _zoomWheelDeltaRemainder = 0;
        base.OnLostFocus(e);
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (!e.Control)
        {
            return;
        }

        if (e.KeyCode == Keys.C && SelectedIndices.Count > 0)
        {
            var sb = new StringBuilder();
            foreach (int idx in SelectedIndices)
            {
                if (idx >= 0 && idx < _lines.Count)
                {
                    sb.AppendLine(_lines[idx].Text);
                }
            }

            if (sb.Length > 0)
            {
                Clipboard.SetText(sb.ToString());
            }
            e.Handled = true;
            return;
        }

        if (e.KeyCode is Keys.Oemplus or Keys.Add)
        {
            _zoomWheelDeltaRemainder = 0;
            ZoomStepsRequested?.Invoke(this, 1);
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
        else if (e.KeyCode is Keys.OemMinus or Keys.Subtract)
        {
            _zoomWheelDeltaRemainder = 0;
            ZoomStepsRequested?.Invoke(this, -1);
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
        else if (e.KeyCode is Keys.D0 or Keys.NumPad0)
        {
            _zoomWheelDeltaRemainder = 0;
            ZoomResetRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
    }

    private SolidBrush GetBrush(Color color)
    {
        if (!_brushCache.TryGetValue(color, out var brush))
        {
            brush = new SolidBrush(color);
            _brushCache[color] = brush;
        }
        return brush;
    }

    public static (Color Bg, Color Fg, Color BadgeBg, Color BadgeFg, string Label) GetStyle(LineClassification classification) =>
        classification switch
        {
            LineClassification.Logic => (
                Color.White, Color.FromArgb(30, 30, 30),
                Color.FromArgb(220, 237, 200), Color.FromArgb(27, 94, 32), "ロジック"),
            LineClassification.SqlRepresentative => (
                Color.FromArgb(255, 248, 225), Color.FromArgb(40, 30, 0),
                Color.FromArgb(255, 213, 79), Color.FromArgb(100, 60, 0), "SQL代表(1)"),
            LineClassification.SqlCompressed => (
                Color.FromArgb(253, 235, 208), Color.FromArgb(130, 100, 70),
                Color.FromArgb(245, 203, 167), Color.FromArgb(120, 66, 18), "SQL圧縮"),
            LineClassification.DiBoilerplate => (
                Color.FromArgb(237, 231, 246), Color.FromArgb(105, 85, 130),
                Color.FromArgb(209, 196, 233), Color.FromArgb(74, 20, 140), "DI"),
            LineClassification.Comment => (
                Color.FromArgb(238, 247, 238), Color.FromArgb(75, 125, 75),
                Color.FromArgb(200, 230, 201), Color.FromArgb(46, 125, 50), "コメント"),
            LineClassification.UsingDirective => (
                Color.FromArgb(235, 243, 250), Color.FromArgb(95, 115, 135),
                Color.FromArgb(187, 222, 251), Color.FromArgb(13, 71, 161), "using"),
            LineClassification.PreprocessorDirective => (
                Color.FromArgb(235, 243, 250), Color.FromArgb(95, 115, 135),
                Color.FromArgb(207, 216, 220), Color.FromArgb(55, 71, 79), "プリプロセッサ"),
            LineClassification.NamespaceDeclaration => (
                Color.FromArgb(235, 243, 250), Color.FromArgb(95, 115, 135),
                Color.FromArgb(187, 222, 251), Color.FromArgb(21, 101, 192), "namespace"),
            LineClassification.Attribute => (
                Color.FromArgb(235, 243, 250), Color.FromArgb(95, 115, 135),
                Color.FromArgb(179, 229, 252), Color.FromArgb(1, 87, 155), "属性"),
            LineClassification.InterfaceDeclaration => (
                Color.FromArgb(224, 242, 241), Color.FromArgb(75, 115, 112),
                Color.FromArgb(178, 223, 219), Color.FromArgb(0, 77, 64), "interface"),
            LineClassification.EnumDeclaration => (
                Color.FromArgb(224, 242, 241), Color.FromArgb(75, 115, 112),
                Color.FromArgb(178, 223, 219), Color.FromArgb(0, 77, 64), "enum"),
            LineClassification.RecordDeclaration => (
                Color.FromArgb(224, 242, 241), Color.FromArgb(75, 115, 112),
                Color.FromArgb(178, 223, 219), Color.FromArgb(0, 77, 64), "record"),
            LineClassification.AutoProperty => (
                Color.FromArgb(224, 242, 241), Color.FromArgb(75, 115, 112),
                Color.FromArgb(178, 223, 219), Color.FromArgb(0, 105, 92), "自動Prop"),
            LineClassification.FieldOrConstant => (
                Color.FromArgb(224, 242, 241), Color.FromArgb(75, 115, 112),
                Color.FromArgb(178, 223, 219), Color.FromArgb(0, 105, 92), "定数/Fld"),
            LineClassification.Blank => (
                Color.FromArgb(247, 247, 247), Color.FromArgb(150, 150, 150),
                Color.FromArgb(230, 230, 230), Color.FromArgb(110, 110, 110), "空行"),
            LineClassification.SymbolOnly => (
                Color.FromArgb(245, 245, 245), Color.FromArgb(140, 140, 140),
                Color.FromArgb(224, 224, 224), Color.FromArgb(97, 97, 97), "記号のみ"),
            LineClassification.AutoGeneratedFile => (
                Color.FromArgb(252, 228, 236), Color.FromArgb(136, 14, 79),
                Color.FromArgb(248, 187, 208), Color.FromArgb(136, 14, 79), "自動生成"),
            _ => (Color.White, Color.Black, Color.LightGray, Color.Black, classification.ToString())
        };

    protected override void Dispose(bool disposing)
    {
        try
        {
            base.Dispose(disposing);
        }
        finally
        {
            if (disposing)
            {
                foreach (var brush in _brushCache.Values)
                {
                    brush.Dispose();
                }
                _brushCache.Clear();
                _gridPen.Dispose();
                _monoFont.Dispose();
                _badgeFont.Dispose();
            }
        }
    }
}
