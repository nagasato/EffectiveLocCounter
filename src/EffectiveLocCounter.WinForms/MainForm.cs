using System.ComponentModel;
using EffectiveLocCounter.Core;
using EffectiveLocCounter.Core.Analyzers;
using EffectiveLocCounter.Core.Analyzers.CSharp;
using EffectiveLocCounter.Core.IO;
using EffectiveLocCounter.Core.Models;
using EffectiveLocCounter.Core.Services;
using EffectiveLocCounter.WinForms.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace EffectiveLocCounter.WinForms;

public partial class MainForm : Form
{
    private readonly DirectoryScanner _scanner;
    private readonly SettingsStore _settingsStore;
    private readonly TabularExporter _tabularExporter;
    private readonly ScanLifecycleCoordinator _lifecycle;
    private readonly ILogger<MainForm> _logger;

    private DirectoryAnalysisSummary? _lastSummary;
    private IReadOnlyList<FileAnalysisResult> _displayedFiles = [];
    private IReadOnlyList<LineAnalysisInfo> _currentPreviewAllLines = [];
    private readonly GridViewState _gridViewState = new();
    private bool _suppressSelectionChanged;
    private readonly string? _startupFolder;
    private Font? _uiFont;
    private Font? _uiBoldFont;
    private Font? _gridFont;
    private Font? _gridBoldFont;

    public MainForm()
        : this(
            new DirectoryScanner(new AnalyzerRegistry([new CSharpLineAnalyzer()])),
            new SettingsStore(),
            new TabularExporter(),
            new ScanLifecycleCoordinator(),
            new StartupOptions(null),
            NullLogger<MainForm>.Instance)
    {
    }

    [ActivatorUtilitiesConstructor]
    public MainForm(
        DirectoryScanner scanner,
        SettingsStore settingsStore,
        TabularExporter tabularExporter,
        ScanLifecycleCoordinator lifecycle,
        StartupOptions startupOptions,
        ILogger<MainForm> logger)
    {
        _scanner = scanner;
        _settingsStore = settingsStore;
        _tabularExporter = tabularExporter;
        _lifecycle = lifecycle;
        _logger = logger;
        _startupFolder = startupOptions.StartupFolder;

        InitializeComponent();
        Text = WindowTitleHelper.FormatMainWindowTitle(
            AppVersionInfo.GetDisplayVersion(typeof(MainForm).Assembly));
        // AutoGenerateColumns は [Browsable(false)] のため Designer 保存で消えないようここで設定する
        grid.AutoGenerateColumns = false;
        grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;

        // 保存済み設定の復元
        var settings = _settingsStore.LoadOrDefault();
        optionsPanel.LoadFromSettings(settings);
        var initialDisplay = FontSettingsHelper.NormalizeDisplaySettings(settings.Display);
        optionsPanel.LoadDisplaySettings(initialDisplay);
        ApplyDisplaySettings(initialDisplay);
        if (!string.IsNullOrWhiteSpace(_startupFolder))
        {
            txtFolder.Text = _startupFolder;
        }
        else if (!string.IsNullOrWhiteSpace(settings.LastTargetDirectory))
        {
            txtFolder.Text = settings.LastTargetDirectory;
        }
    }

    private bool CanUpdateUi() => !IsDisposed && !Disposing && !_lifecycle.IsClosing;

    private async void MainForm_Shown(object? sender, EventArgs e)
    {
        if (!CanUpdateUi())
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(_startupFolder) && Directory.Exists(_startupFolder))
        {
            await StartScanAsync();
        }
    }

    private void MainForm_FormClosing(object? sender, FormClosingEventArgs e)
    {
        if (e.Cancel)
        {
            return;
        }

        SaveCurrentSettingsQuietly();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _lifecycle.BeginClosing();
        base.OnFormClosed(e);
    }

    private void MainForm_Disposed(object? sender, EventArgs e)
    {
        _lifecycle.BeginClosing();
    }

    private void btnBrowse_Click(object? sender, EventArgs e)
    {
        BrowseFolder();
    }

    private async void btnScan_Click(object? sender, EventArgs e)
    {
        await StartScanAsync();
    }

    private void btnCancel_Click(object? sender, EventArgs e)
    {
        _lifecycle.CancelActiveScan();
    }

    private void txtSearch_TextChanged(object? sender, EventArgs e)
    {
        RefreshGridFilter(forceReloadPreview: false);
    }

    private void btnCopy_Click(object? sender, EventArgs e)
    {
        CopyToClipboard();
    }

    private void btnSave_Click(object? sender, EventArgs e)
    {
        SaveToFile();
    }

    private void grid_SelectionChanged(object? sender, EventArgs e)
    {
        if (_suppressSelectionChanged)
        {
            return;
        }

        TriggerDebouncedPreviewLoad();
    }

    private void rbPreviewFilter_CheckedChanged(object? sender, EventArgs e)
    {
        ApplyPreviewFilter();
    }

    private void previewList_SelectedLineChanged(object? sender, LineAnalysisInfo? info)
    {
        UpdateMatchedRulesLabel(info);
    }

    private void optionsPanel_SettingsChanged(object? sender, EventArgs e)
    {
        OnOptionsChanged();
    }

    private void optionsPanel_DisplaySettingsChanged(object? sender, EventArgs e)
    {
        ApplyDisplaySettings(optionsPanel.BuildDisplaySettings());
    }

    private void previewList_ZoomStepsRequested(object? sender, int deltaSteps)
    {
        var display = optionsPanel.BuildDisplaySettings();
        var nextSize = FontSettingsHelper.ComputeZoomedCodePreviewSize(display.CodePreviewFont.Size, deltaSteps);
        if (MathF.Abs(nextSize - display.CodePreviewFont.Size) < 0.001f)
        {
            return;
        }

        display.CodePreviewFont.Size = nextSize;
        optionsPanel.SetCodePreviewFontSize(nextSize);
        ApplyDisplaySettings(display);
    }

    private void previewList_ZoomResetRequested(object? sender, EventArgs e)
    {
        var display = optionsPanel.BuildDisplaySettings();
        var reset = FontSettingsHelper.ResetCodePreviewSize(display.CodePreviewFont);
        if (MathF.Abs(reset.Size - display.CodePreviewFont.Size) < 0.001f)
        {
            return;
        }

        display.CodePreviewFont = reset;
        optionsPanel.SetCodePreviewFontSize(reset.Size);
        ApplyDisplaySettings(display);
    }

    private void optionsPanel_ExportConfigRequested(object? sender, EventArgs e)
    {
        ExportSettingsJson();
    }

    private void optionsPanel_ImportConfigRequested(object? sender, EventArgs e)
    {
        ImportSettingsJson();
    }

    private void summaryStrip_FailedLinkClicked(object? sender, EventArgs e)
    {
        ShowFailedFilesDialog();
    }

    private void BrowseFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "解析対象のC#ソースコードフォルダを選択してください",
            UseDescriptionForTitle = true,
            InitialDirectory = Directory.Exists(txtFolder.Text) ? txtFolder.Text : string.Empty
        };

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            txtFolder.Text = dialog.SelectedPath;
        }
    }

    private void OnDragEnterFolder(object? sender, DragEventArgs e)
    {
        if (!_lifecycle.CanStartScan || !CanUpdateUi())
        {
            e.Effect = DragDropEffects.None;
            return;
        }

        e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true
            ? DragDropEffects.Copy
            : DragDropEffects.None;
    }

    private async void OnDragDropFolder(object? sender, DragEventArgs e)
    {
        if (!_lifecycle.CanStartScan || !CanUpdateUi())
        {
            return;
        }

        if (e.Data?.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0)
        {
            return;
        }

        var dropped = paths[0];
        var folder = Directory.Exists(dropped) ? dropped : Path.GetDirectoryName(dropped);
        if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
        {
            txtFolder.Text = folder;
            await StartScanAsync();
        }
    }

    private async Task StartScanAsync()
    {
        if (!_lifecycle.CanStartScan || !CanUpdateUi())
        {
            return;
        }

        var targetDir = txtFolder.Text.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(targetDir) || !Directory.Exists(targetDir))
        {
            MessageBox.Show(this, "有効な対象フォルダを指定してください。", "フォルダ未指定", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var scanOp = _lifecycle.TryBeginScan();
        if (scanOp is null)
        {
            return;
        }

        var ct = scanOp.Token;
        var optionsSnapshot = optionsPanel.BuildAnalysisOptions();
        SetScanningState(isScanning: true);
        ClearPreviewContent();
        lblPreviewFile.Text = "プレビュー: 解析中...";

        var progress = new Progress<ScanProgress>(p =>
        {
            if (!CanUpdateUi() || !_lifecycle.IsActiveScan(scanOp) || ct.IsCancellationRequested)
            {
                return;
            }

            if (p.DiscoveredFiles > 0)
            {
                progressBar.Maximum = p.DiscoveredFiles;
                progressBar.Value = Math.Min(p.ProcessedFiles, p.DiscoveredFiles);
                lblProgress.Text = $"{p.ProcessedFiles:N0} / {p.DiscoveredFiles:N0} 件 ({p.CurrentFile})";
            }
            else
            {
                lblProgress.Text = "ファイルを探索中...";
            }
        });

        var restorePreviousPreview = false;

        try
        {
            var summary = await _scanner.ScanAsync(targetDir, optionsSnapshot, progress, ct);
            ct.ThrowIfCancellationRequested();
            if (!CanUpdateUi() || !_lifecycle.IsActiveScan(scanOp))
            {
                return;
            }

            _lastSummary = summary;
            summaryStrip.SetDirtyWarning(false);

            RefreshGridFilter(forceReloadPreview: true);
            var (completedMax, completedValue) = ScanDisplayHelper.ComputeCompletedProgress(
                summary.DiscoveredFileCount,
                progressBar.Maximum);
            progressBar.Maximum = completedMax;
            progressBar.Value = completedValue;
            lblProgress.Text = $"完了（{summary.TotalFileCount:N0}件 / {summary.Elapsed.TotalSeconds:F2}秒）";
            SaveCurrentSettingsQuietly();
        }
        catch (OperationCanceledException)
        {
            if (CanUpdateUi() && _lifecycle.IsActiveScan(scanOp))
            {
                restorePreviousPreview = true;
                lblProgress.Text = "キャンセルされました";
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "解析中にエラーが発生しました: {DirectoryPath}", targetDir);
            if (CanUpdateUi() && _lifecycle.IsActiveScan(scanOp))
            {
                restorePreviousPreview = true;
                lblProgress.Text = "エラーが発生しました";
                MessageBox.Show(this, $"解析中にエラーが発生しました:\n{ex.Message}", "解析エラー", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        finally
        {
            var shouldRestoreUi = _lifecycle.CompleteScan(scanOp);
            if (shouldRestoreUi && CanUpdateUi())
            {
                SetScanningState(isScanning: false);
                if (restorePreviousPreview)
                {
                    RestorePreviewAfterAbortedScan();
                }
            }
        }
    }

    private void RestorePreviewAfterAbortedScan()
    {
        if (_lastSummary is not null && grid.CurrentRow?.DataBoundItem is FileGridRow)
        {
            TriggerDebouncedPreviewLoad();
            return;
        }

        lblPreviewFile.Text = _lastSummary is not null && _displayedFiles.Count == 0
            ? "プレビュー: 該当ファイルなし"
            : "プレビュー: 一覧からファイルを選択してください";
    }

    private void SetScanningState(bool isScanning)
    {
        btnScan.Enabled = !isScanning;
        btnBrowse.Enabled = !isScanning;
        txtFolder.Enabled = !isScanning;
        optionsPanel.Enabled = !isScanning;
        btnCancel.Enabled = isScanning;
        btnCopy.Enabled = !isScanning && _displayedFiles.Count > 0;
        btnSave.Enabled = !isScanning && _displayedFiles.Count > 0;

        if (isScanning)
        {
            progressBar.Value = 0;
            lblProgress.Text = "開始しています...";
        }
    }

    private void RefreshGridFilter(bool forceReloadPreview = false)
    {
        if (_lastSummary is null)
        {
            return;
        }

        var previousSelectedRow = grid.CurrentRow;
        var previousSelectedPath = (previousSelectedRow?.DataBoundItem as FileGridRow)?.Source.FullPath;
        var previousSelectedRowIndex = previousSelectedRow?.Index ?? -1;
        var previousColumnIndex = grid.CurrentCell?.ColumnIndex ?? 0;
        var previousFirstDisplayedRowIndex = grid.FirstDisplayedScrollingRowIndex;

        if (grid.SortedColumn is not null && grid.SortOrder != SortOrder.None)
        {
            var sortDirection = grid.SortOrder == SortOrder.Descending
                ? ListSortDirection.Descending
                : ListSortDirection.Ascending;
            _gridViewState.CaptureSortState(grid.SortedColumn.Name, sortDirection);
        }

        var useFullPath = optionsPanel.BuildExportSettings().UseFullPath;
        _gridViewState.RecordDisplayedUseFullPath(useFullPath);
        _displayedFiles = ResultQueryService.FilterByKeyword(_lastSummary.Files, txtSearch.Text);
        var metrics = ResultQueryService.ComputeMetrics(_displayedFiles);
        summaryStrip.UpdateSummary(metrics, _lastSummary.SkippedAutoGeneratedCount, _lastSummary.FailedFiles.Count, _lastSummary.Elapsed);

        var rows = _displayedFiles.Select(f => new FileGridRow(f, useFullPath)).ToList();
        var boundRows = new SortableBindingList<FileGridRow>(rows);

        try
        {
            _suppressSelectionChanged = true;
            grid.DataSource = boundRows;

            if (_gridViewState.SortColumnName is string sortColName &&
                _gridViewState.SortDirection is ListSortDirection sortDir &&
                grid.RowCount > 0 &&
                grid.Columns[sortColName] is DataGridViewColumn sortColumn)
            {
                grid.Sort(sortColumn, sortDir);
            }

            if (grid.RowCount > 0)
            {
                var currentPaths = new List<string>(boundRows.Count);
                for (var i = 0; i < boundRows.Count; i++)
                {
                    currentPaths.Add(boundRows[i].Source.FullPath);
                }

                var matchedIndex = GridViewState.FindRowIndexByFullPath(currentPaths, previousSelectedPath);
                var restoredRowIndex = GridViewState.ResolveRestoredRowIndex(grid.RowCount, matchedIndex);
                var selectionPreserved = matchedIndex >= 0;

                var targetColumnIndex = FindVisibleColumnIndex(previousColumnIndex);
                if (restoredRowIndex >= 0 && targetColumnIndex >= 0)
                {
                    grid.ClearSelection();
                    grid.CurrentCell = grid.Rows[restoredRowIndex].Cells[targetColumnIndex];
                    grid.Rows[restoredRowIndex].Selected = true;
                }

                var desiredFirst = GridViewState.ComputeFirstDisplayedRowIndex(
                    grid.RowCount,
                    restoredRowIndex,
                    selectionPreserved,
                    previousSelectedRowIndex,
                    previousFirstDisplayedRowIndex);

                if (desiredFirst >= 0 &&
                    desiredFirst < grid.RowCount &&
                    grid.Rows[desiredFirst].Visible &&
                    grid.DisplayedRowCount(includePartialRow: true) > 0)
                {
                    grid.FirstDisplayedScrollingRowIndex = desiredFirst;
                }
            }
        }
        finally
        {
            _suppressSelectionChanged = false;
        }

        btnCopy.Enabled = !_lifecycle.IsScanning && _displayedFiles.Count > 0;
        btnSave.Enabled = !_lifecycle.IsScanning && _displayedFiles.Count > 0;

        if (_displayedFiles.Count == 0)
        {
            _lifecycle.CancelPreview();
            ClearPreviewContent();
            lblPreviewFile.Text = "プレビュー: 該当ファイルなし";
        }
        else
        {
            var newSelectedPath = (grid.CurrentRow?.DataBoundItem as FileGridRow)?.Source.FullPath;
            if (GridViewState.ShouldReloadPreview(forceReloadPreview, _displayedFiles.Count, previousSelectedPath, newSelectedPath))
            {
                TriggerDebouncedPreviewLoad();
            }
        }
    }

    private int FindVisibleColumnIndex(int preferredIndex)
    {
        if (preferredIndex >= 0 && preferredIndex < grid.Columns.Count && grid.Columns[preferredIndex].Visible)
        {
            return preferredIndex;
        }

        for (var i = 0; i < grid.Columns.Count; i++)
        {
            if (grid.Columns[i].Visible)
            {
                return i;
            }
        }

        return -1;
    }

    private void OnOptionsChanged()
    {
        if (_lastSummary is null)
        {
            return;
        }

        var currentOptions = optionsPanel.BuildAnalysisOptions();
        var isDirty = ResultQueryService.HasOptionsChanged(_lastSummary, currentOptions);
        summaryStrip.SetDirtyWarning(isDirty);

        // フルパス/相対パス表示が変化したときだけグリッドを再構築する
        var useFullPath = optionsPanel.BuildExportSettings().UseFullPath;
        if (_gridViewState.ShouldRefreshGridForOptionsChange(useFullPath))
        {
            RefreshGridFilter(forceReloadPreview: false);
        }
    }

    /// <summary>
    /// M-5: 50ms デバウンス ＋ 専用 CancellationToken 付き非同期プレビュー読込。
    /// スキャン時点の OptionsSnapshot を使い、一覧の数値とプレビュー色分けの不整合を防ぐ。
    /// </summary>
    private async void TriggerDebouncedPreviewLoad()
    {
        if (!CanUpdateUi() || _lastSummary is null || grid.CurrentRow?.DataBoundItem is not FileGridRow row)
        {
            _lifecycle.CancelPreview();
            return;
        }

        var previewOp = _lifecycle.TryBeginPreview();
        if (previewOp is null)
        {
            return;
        }

        var ct = previewOp.Token;
        var summary = _lastSummary;
        var targetFile = row.Source;

        try
        {
            await Task.Delay(50, ct);
            if (!CanUpdateUi() || !_lifecycle.IsActivePreview(previewOp) || ct.IsCancellationRequested)
            {
                return;
            }

            lblPreviewFile.Text = $"プレビュー読込中: {targetFile.RelativeFolderPath}\\{targetFile.FileName}...";

            var outcome = await Task.Run(
                () => _scanner.AnalyzeSingleFileOutcomeAsync(
                    targetFile.FullPath,
                    summary.RootDirectory,
                    summary.OptionsSnapshot,
                    includeLineDetails: true,
                    ct),
                ct);

            if (!CanUpdateUi() || !_lifecycle.IsActivePreview(previewOp) || ct.IsCancellationRequested)
            {
                return;
            }

            if (outcome.Result is null)
            {
                ClearPreviewContent();
                lblPreviewFile.Text = ScanDisplayHelper.FormatPreviewUnavailableText(
                    targetFile.RelativeFolderPath,
                    targetFile.FileName,
                    outcome.Failed);
                return;
            }

            var detailed = outcome.Result;
            _currentPreviewAllLines = detailed.LineDetails ?? [];
            var warningSuffix = detailed.ParseWarning is not null ? $"  [⚠ {detailed.ParseWarning}]" : string.Empty;
            lblPreviewFile.Text = $"プレビュー: {detailed.RelativeFolderPath}\\{detailed.FileName}  ({detailed.DetectedEncoding} / 全体 {detailed.TotalLines:N0} 行 / 実質 {detailed.EffectiveLines:N0} 行){warningSuffix}";
            lblMatchedRules.Text = "行をクリックすると重複該当ルールを表示します（Ctrl+Cで選択行コピー）";

            ApplyPreviewFilter();
        }
        catch (OperationCanceledException)
        {
            // デバウンスキャンセル時は無視
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "プレビュー読込中にエラーが発生しました: {FilePath}", targetFile.FullPath);
            if (CanUpdateUi() && _lifecycle.IsActivePreview(previewOp) && !ct.IsCancellationRequested)
            {
                ClearPreviewContent();
                lblPreviewFile.Text = $"プレビュー読込エラー: {ex.Message}";
            }
        }
        finally
        {
            _lifecycle.CompletePreview(previewOp);
        }
    }

    private void ClearPreviewContent()
    {
        previewList.ClearLines();
        _currentPreviewAllLines = [];
        lblMatchedRules.Text = string.Empty;
    }

    private void ApplyPreviewFilter()
    {
        var mode = rbPreviewCounted.Checked
            ? PreviewFilterMode.CountedOnly
            : rbPreviewExcluded.Checked
                ? PreviewFilterMode.ExcludedOnly
                : PreviewFilterMode.All;

        var filtered = ResultQueryService.FilterPreviewLines(_currentPreviewAllLines, mode);
        previewList.SetLines(filtered);
    }

    private void UpdateMatchedRulesLabel(LineAnalysisInfo? info)
    {
        if (info is null)
        {
            lblMatchedRules.Text = string.Empty;
            return;
        }

        var (_, _, _, _, primaryLabel) = LinePreviewListView.GetStyle(info.PrimaryClassification);
        var state = info.IsCounted ? "カウント対象" : "除外";
        var flagsText = info.MatchedRules == LineRuleFlags.None ? "なし" : info.MatchedRules.ToString();
        lblMatchedRules.Text = $"行 {info.LineNumber}: [{primaryLabel}] ({state})  |  該当フラグ: {flagsText}";
    }

    private IReadOnlyList<FileAnalysisResult> GetOrderedDisplayedFiles()
    {
        if (grid.DataSource is SortableBindingList<FileGridRow> bound)
        {
            return bound.Select(r => r.Source).ToList();
        }
        return _displayedFiles;
    }

    private void CopyToClipboard()
    {
        var files = GetOrderedDisplayedFiles();
        if (files.Count == 0) return;

        var exportSettings = optionsPanel.BuildExportSettings();
        // M-7: クリップボードコピーはBOMなし
        var text = _tabularExporter.ExportToString(files, exportSettings);
        Clipboard.SetText(text);
        lblProgress.Text = $"クリップボードに {exportSettings.Format.ToString().ToUpperInvariant()} 形式でコピーしました（{files.Count:N0}件）";
    }

    private void SaveToFile()
    {
        var files = GetOrderedDisplayedFiles();
        if (files.Count == 0) return;

        var exportSettings = optionsPanel.BuildExportSettings();
        var isCsv = exportSettings.Format == ExportFormat.Csv;

        using var dialog = new SaveFileDialog
        {
            Title = "解析結果の保存",
            Filter = isCsv
                ? "CSVファイル (*.csv)|*.csv|TSVファイル (*.tsv)|*.tsv|すべてのファイル (*.*)|*.*"
                : "TSVファイル (*.tsv)|*.tsv|CSVファイル (*.csv)|*.csv|すべてのファイル (*.*)|*.*",
            DefaultExt = isCsv ? "csv" : "tsv",
            FileName = $"loc_result_{DateTime.Now:yyyyMMdd_HHmmss}.{(isCsv ? "csv" : "tsv")}"
        };

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            try
            {
                // 拡張子に合わせて形式を自動調整
                var ext = Path.GetExtension(dialog.FileName);
                if (string.Equals(ext, ".csv", StringComparison.OrdinalIgnoreCase))
                {
                    exportSettings.Format = ExportFormat.Csv;
                }
                else if (string.Equals(ext, ".tsv", StringComparison.OrdinalIgnoreCase))
                {
                    exportSettings.Format = ExportFormat.Tsv;
                }

                _tabularExporter.ExportToFile(files, exportSettings, dialog.FileName);
                lblProgress.Text = $"保存しました: {dialog.FileName}";
                SaveCurrentSettingsQuietly();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "解析結果ファイルの保存に失敗しました: {OutputPath}", dialog.FileName);
                MessageBox.Show(this, $"ファイルの保存に失敗しました:\n{ex.Message}", "保存エラー", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    private void ExportSettingsJson()
    {
        using var dialog = new SaveFileDialog
        {
            Title = "設定JSONのエクスポート（CLI --config 互換）",
            Filter = "JSONファイル (*.json)|*.json",
            DefaultExt = "json",
            FileName = "eloc-settings.json"
        };

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            try
            {
                var settings = optionsPanel.BuildAppSettings(txtFolder.Text.Trim());
                _settingsStore.Save(settings, dialog.FileName);
                lblProgress.Text = $"設定JSONを保存しました: {dialog.FileName}";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "設定JSONのエクスポートに失敗しました: {SettingsPath}", dialog.FileName);
                MessageBox.Show(this, $"設定の保存に失敗しました:\n{ex.Message}", "エラー", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    private void ImportSettingsJson()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "設定JSONのインポート",
            Filter = "JSONファイル (*.json)|*.json|すべてのファイル (*.*)|*.*"
        };

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            try
            {
                var loaded = _settingsStore.LoadStrict(dialog.FileName);
                var currentDisplay = optionsPanel.BuildDisplaySettings();
                var mergedDisplay = FontSettingsHelper.MergeImportedDisplaySettings(currentDisplay, loaded.Display);
                optionsPanel.LoadFromSettings(loaded);
                optionsPanel.LoadDisplaySettings(mergedDisplay);
                ApplyDisplaySettings(mergedDisplay);
                OnOptionsChanged();
                lblProgress.Text = $"設定JSONを読み込みました: {dialog.FileName}";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "設定JSONのインポートに失敗しました: {SettingsPath}", dialog.FileName);
                MessageBox.Show(this, $"設定の読み込みに失敗しました:\n{ex.Message}", "エラー", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    private void ShowFailedFilesDialog()
    {
        if (_lastSummary is null || _lastSummary.FailedFiles.Count == 0)
        {
            return;
        }

        var lines = _lastSummary.FailedFiles.Select(f => $"[{f.ReasonCode}] {f.FullPath}\r\n  {f.Message}");
        var display = optionsPanel.BuildDisplaySettings();
        // 子コントロールを持つ form を先に破棄してからフォントを破棄するため、フォントを先に宣言する
        using var uiFont = FontFactory.CreateFont(display.UiFont, FontTargetKind.Ui);
        using var codeFont = FontFactory.CreateFont(display.CodePreviewFont, FontTargetKind.CodePreview);
        using var form = new Form
        {
            Text = $"スキップ・エラーファイル一覧（{_lastSummary.FailedFiles.Count:N0}件）",
            Size = new Size(760, 420),
            StartPosition = FormStartPosition.CenterParent,
            Font = uiFont
        };
        var txt = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            Font = codeFont,
            Text = string.Join("\r\n\r\n", lines)
        };
        form.Controls.Add(txt);
        form.ShowDialog(this);
    }

    private void ApplyDisplaySettings(DisplaySettings display)
    {
        var normalized = FontSettingsHelper.NormalizeDisplaySettings(display);
        var newUiFont = FontFactory.CreateFont(normalized.UiFont, FontTargetKind.Ui);
        var newUiBoldFont = FontFactory.CreateFont(normalized.UiFont, FontTargetKind.Ui, forceBold: true);
        var newGridFont = FontFactory.CreateFont(normalized.GridFont, FontTargetKind.Grid);
        var newGridBoldFont = FontFactory.CreateFont(normalized.GridFont, FontTargetKind.Grid, forceBold: true);

        var uiChanged = FontFactory.ShouldReplaceFont(_uiFont, newUiFont);
        var uiBoldChanged = FontFactory.ShouldReplaceFont(_uiBoldFont, newUiBoldFont);
        var gridChanged = FontFactory.ShouldReplaceFont(_gridFont, newGridFont);
        var gridBoldChanged = FontFactory.ShouldReplaceFont(_gridBoldFont, newGridBoldFont);

        Font? oldUiFont = null;
        Font? oldUiBoldFont = null;
        Font? oldGridFont = null;
        Font? oldGridBoldFont = null;

        if (uiChanged) oldUiFont = _uiFont; else newUiFont.Dispose();
        if (uiBoldChanged) oldUiBoldFont = _uiBoldFont; else newUiBoldFont.Dispose();
        if (gridChanged) oldGridFont = _gridFont; else newGridFont.Dispose();
        if (gridBoldChanged) oldGridBoldFont = _gridBoldFont; else newGridBoldFont.Dispose();

        var activeGridFont = gridChanged ? newGridFont : _gridFont!;
        var shouldRebindGrid = (gridChanged || gridBoldChanged) && _lastSummary is not null && grid.RowCount > 0;

        SuspendLayout();
        try
        {
            // 1. UI 全体（先に適用し、Grid / コードプレビューの継承上書きを防ぐ）
            if (uiChanged) Font = newUiFont;
            if (uiBoldChanged) lblPreviewFile.Font = newUiBoldFont;
            summaryStrip.ApplyUiFont(normalized.UiFont);
            optionsPanel.ApplyUiFont(normalized.UiFont);

            // 2. 一覧 (Grid)
            if (gridChanged)
            {
                grid.Font = newGridFont;
                grid.DefaultCellStyle.Font = newGridFont;
                grid.ColumnHeadersDefaultCellStyle.Font = newGridFont;
                grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
            }
            if (gridBoldChanged)
            {
                colEffectiveLines.DefaultCellStyle.Font = newGridBoldFont;
            }
            if (gridChanged || gridBoldChanged)
            {
                grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
                var rowHeight = FontSettingsHelper.ComputeGridRowHeight(activeGridFont.Height);
                grid.RowTemplate.Height = rowHeight;
                UpdateGridColumnWidthsForHeaders(activeGridFont);
                grid.AutoResizeColumnHeadersHeight();
            }

            // 3. コードプレビュー
            previewList.ApplyFonts(normalized.CodePreviewFont, normalized.UiFont);
        }
        finally
        {
            ResumeLayout(true);
        }

        if (shouldRebindGrid)
        {
            // 全行の個別化（unsharing）を避けつつ新しい RowTemplate.Height を反映する
            RefreshGridFilter(forceReloadPreview: false);
        }

        if (uiChanged) _uiFont = newUiFont;
        if (uiBoldChanged) _uiBoldFont = newUiBoldFont;
        if (gridChanged) _gridFont = newGridFont;
        if (gridBoldChanged) _gridBoldFont = newGridBoldFont;

        FontFactory.DisposeIfUnused(oldUiFont, this);
        FontFactory.DisposeIfUnused(oldUiBoldFont, lblPreviewFile);
        if (oldGridFont is not null &&
            !ReferenceEquals(grid.Font, oldGridFont) &&
            !ReferenceEquals(grid.DefaultCellStyle.Font, oldGridFont) &&
            !ReferenceEquals(grid.ColumnHeadersDefaultCellStyle.Font, oldGridFont))
        {
            oldGridFont.Dispose();
        }
        if (oldGridBoldFont is not null &&
            !ReferenceEquals(colEffectiveLines.DefaultCellStyle.Font, oldGridBoldFont))
        {
            oldGridBoldFont.Dispose();
        }
    }

    private void UpdateGridColumnWidthsForHeaders(Font headerFont)
    {
        const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        var maxSize = new Size(int.MaxValue, int.MaxValue);

        int MeasureWidth(DataGridViewColumn column)
            => TextRenderer.MeasureText(column.HeaderText, headerFont, maxSize, flags).Width;

        colTotalLines.Width = FontSettingsHelper.ComputeGridColumnWidth(88, MeasureWidth(colTotalLines));
        colEffectiveLines.Width = FontSettingsHelper.ComputeGridColumnWidth(88, MeasureWidth(colEffectiveLines));
        colEffectiveRatioPercent.Width = FontSettingsHelper.ComputeGridColumnWidth(82, MeasureWidth(colEffectiveRatioPercent));
        colEncoding.Width = FontSettingsHelper.ComputeGridColumnWidth(96, MeasureWidth(colEncoding));
        colFileName.Width = Math.Max(
            colFileName.Width,
            FontSettingsHelper.ComputeGridColumnWidth(200, MeasureWidth(colFileName)));
    }

    private void DisposeManagedFonts()
    {
        _uiFont?.Dispose();
        _uiFont = null;
        _uiBoldFont?.Dispose();
        _uiBoldFont = null;
        _gridFont?.Dispose();
        _gridFont = null;
        _gridBoldFont?.Dispose();
        _gridBoldFont = null;
    }

    private void SaveCurrentSettingsQuietly()
    {
        try
        {
            var settings = optionsPanel.BuildAppSettings(txtFolder.Text.Trim());
            _settingsStore.Save(settings);
        }
        catch (Exception ex)
        {
            // 設定保存失敗でアプリ終了を妨げない
            _logger.LogWarning(ex, "設定ファイルの自動保存に失敗しました。");
        }
    }

    private sealed class FileGridRow
    {
        public FileAnalysisResult Source { get; }
        public string FolderPath { get; }
        public string FileName => Source.FileName;
        public int TotalLines => Source.TotalLines;
        public int EffectiveLines => Source.EffectiveLines;
        public double EffectiveRatioPercent => Math.Round(Source.EffectiveRatio * 100.0, 1, MidpointRounding.AwayFromZero);
        public string DetectedEncoding => Source.DetectedEncoding;

        public FileGridRow(FileAnalysisResult source, bool useFullPath)
        {
            Source = source;
            FolderPath = useFullPath ? source.FullFolderPath : source.RelativeFolderPath;
        }
    }
}
