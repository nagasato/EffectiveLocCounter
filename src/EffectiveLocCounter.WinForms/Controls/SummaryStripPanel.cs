using System.Globalization;
using EffectiveLocCounter.Core.Models;
using EffectiveLocCounter.Core.Services;

namespace EffectiveLocCounter.WinForms.Controls;

/// <summary>
/// 一覧上部のサマリーストリップ（総ファイル数・全体行数・実質行数・削減率・エラー詳細リンク・設定変更バナー）。
/// </summary>
public sealed class SummaryStripPanel : UserControl
{
    private Font _effectiveFont = new("Yu Gothic UI", 9.5f, FontStyle.Bold);
    private readonly Label _lblFiles = new() { AutoSize = true, Margin = new Padding(4, 6, 12, 4) };
    private readonly Label _lblTotal = new() { AutoSize = true, Margin = new Padding(4, 6, 12, 4) };
    private readonly Label _lblEffective = new() { AutoSize = true, Margin = new Padding(4, 6, 12, 4), ForeColor = Color.FromArgb(21, 101, 192) };
    private readonly Label _lblReduction = new() { AutoSize = true, Margin = new Padding(4, 6, 12, 4), ForeColor = Color.FromArgb(46, 125, 50) };
    private readonly LinkLabel _lnkFailed = new() { AutoSize = true, Margin = new Padding(4, 6, 12, 4), Visible = false, LinkColor = Color.Firebrick };
    private readonly Label _lblDirty = new()
    {
        AutoSize = true,
        Visible = false,
        BackColor = Color.FromArgb(255, 243, 205),
        ForeColor = Color.FromArgb(133, 100, 4),
        Padding = new Padding(6, 2, 6, 2),
        Margin = new Padding(8, 4, 4, 4),
        Text = "⚠ 設定変更あり（再解析で一覧・プレビューに反映）"
    };

    private readonly FlowLayoutPanel _flow = new()
    {
        Dock = DockStyle.Fill,
        FlowDirection = FlowDirection.LeftToRight,
        WrapContents = true,
        Padding = new Padding(6, 2, 6, 2)
    };
    private int _lastLayoutWidth = -1;

    public event EventHandler? FailedLinkClicked;

    public SummaryStripPanel()
    {
        Height = 36;
        Dock = DockStyle.Top;
        BackColor = Color.FromArgb(245, 247, 250);
        BorderStyle = BorderStyle.FixedSingle;

        _lblEffective.Font = _effectiveFont;
        _lnkFailed.LinkClicked += (_, _) => FailedLinkClicked?.Invoke(this, EventArgs.Empty);

        _flow.Controls.Add(_lblFiles);
        _flow.Controls.Add(_lblTotal);
        _flow.Controls.Add(_lblEffective);
        _flow.Controls.Add(_lblReduction);
        _flow.Controls.Add(_lnkFailed);
        _flow.Controls.Add(_lblDirty);
        Controls.Add(_flow);

        Reset();
    }

    public void Reset()
    {
        _lblFiles.Text = "対象ファイル: 0件";
        _lblTotal.Text = "全体行数: 0";
        _lblEffective.Text = "実質ロジック行数: 0";
        _lblReduction.Text = "削減率: 0.0%";
        _lnkFailed.Visible = false;
        _lblDirty.Visible = false;
        UpdateLayoutHeight();
    }

    public void UpdateSummary(FilteredSummaryMetrics metrics, int skippedAutoGenCount, int failedCount, TimeSpan elapsed)
    {
        _lblFiles.Text = $"対象ファイル: {metrics.FileCount:N0}件（自動生成除外: {skippedAutoGenCount:N0}件 / {elapsed.TotalMilliseconds:F0}ms）";
        _lblTotal.Text = $"全体行数: {metrics.TotalLines:N0}";
        _lblEffective.Text = $"実質ロジック行数: {metrics.EffectiveLines:N0}";
        _lblReduction.Text = string.Format(
            CultureInfo.InvariantCulture,
            "除外: {0:N0}行（削減率 {1:F1}%）",
            metrics.ExcludedLines,
            metrics.ReductionRatio * 100.0);

        if (failedCount > 0)
        {
            _lnkFailed.Text = $"スキップ/エラー: {failedCount:N0}件（詳細）";
            _lnkFailed.Visible = true;
        }
        else
        {
            _lnkFailed.Visible = false;
        }
        UpdateLayoutHeight();
    }

    public void SetDirtyWarning(bool isDirty)
    {
        _lblDirty.Visible = isDirty;
        UpdateLayoutHeight();
    }

    public void ApplyUiFont(FontSetting uiSetting)
    {
        var newFont = FontFactory.CreateFont(
            uiSetting,
            FontTargetKind.Ui,
            forceBold: true,
            sizeOverride: FontSettingsHelper.ComputeSummaryEffectiveFontSize(uiSetting.Size));
        if (!FontFactory.ShouldReplaceFont(_effectiveFont, newFont))
        {
            newFont.Dispose();
            UpdateLayoutHeight();
            return;
        }

        var oldFont = _effectiveFont;
        _effectiveFont = newFont;
        _lblEffective.Font = newFont;
        UpdateLayoutHeight();
        FontFactory.DisposeIfUnused(oldFont, _lblEffective);
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (ClientSize.Width != _lastLayoutWidth)
        {
            _lastLayoutWidth = ClientSize.Width;
            UpdateLayoutHeight();
        }
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        UpdateLayoutHeight();
    }

    private void UpdateLayoutHeight()
    {
        if (IsDisposed || Disposing || _flow is null || _flow.IsDisposed)
        {
            return;
        }

        var width = ClientSize.Width;
        if (width <= 0)
        {
            Height = Math.Max(36, _effectiveFont.Height + 18);
            return;
        }

        var preferred = _flow.GetPreferredSize(new Size(width, 0));
        var borderHeight = Math.Max(0, Height - ClientSize.Height);
        var desiredHeight = Math.Max(36, preferred.Height + borderHeight);
        if (Height != desiredHeight)
        {
            Height = desiredHeight;
        }
    }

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
                _effectiveFont.Dispose();
            }
        }
    }
}
