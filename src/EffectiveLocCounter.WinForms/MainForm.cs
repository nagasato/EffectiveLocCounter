using System.Globalization;
using EffectiveLocCounter.Core.Analyzers;
using EffectiveLocCounter.Core.Analyzers.CSharp;
using EffectiveLocCounter.Core.IO;
using EffectiveLocCounter.Core.Models;
using EffectiveLocCounter.Core.Services;
using EffectiveLocCounter.WinForms.Controls;

namespace EffectiveLocCounter.WinForms;

public sealed partial class MainForm : Form
{
    private readonly AnalyzerRegistry _registry;
    private readonly DirectoryScanner _scanner;

    // 上部バー
    private readonly TextBox _txtFolder = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right, PlaceholderText = "対象フォルダを指定するか、ここにドラッグ＆ドロップしてください..." };
    private readonly Button _btnBrowse = new() { Text = "参照...", Width = 76 };
    private readonly Button _btnScan = new() { Text = "解析開始", Width = 92, BackColor = Color.FromArgb(25, 118, 210), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
    private readonly Button _btnCancel = new() { Text = "キャンセル", Width = 84, Enabled = false };
    private readonly ProgressBar _progressBar = new() { Dock = DockStyle.Fill, Style = ProgressBarStyle.Continuous, Height = 16 };
    private readonly Label _lblProgress = new() { AutoSize = true, Text = "待機中", ForeColor = Color.DimGray };

    // サマリー＆設定
    private readonly SummaryStripPanel _summaryStrip = new();
    private readonly RuleOptionsPanel _optionsPanel = new();

    // 右ペイン上部（検索・出力・一覧）
    private readonly TextBox _txtSearch = new() { Width = 240, PlaceholderText = "フォルダ / ファイル名で絞り込み..." };
    private readonly Button _btnCopy = new() { Text = "TSV/CSVコピー", AutoSize = true, Enabled = false };
    private readonly Button _btnSave = new() { Text = "ファイル保存...", AutoSize = true, Enabled = false };
    private readonly DoubleBufferedDataGridView _grid = new() { Dock = DockStyle.Fill };

    // 右ペイン下部（行レベル色分けプレビュー）
    private readonly Label _lblPreviewFile = new() { AutoSize = true, Font = new Font("Yu Gothic UI", 9f, FontStyle.Bold), Text = "プレビュー: 一覧からファイルを選択してください" };
    private readonly Label _lblMatchedRules = new() { AutoSize = true, ForeColor = Color.DimGray, Text = string.Empty };
    private readonly RadioButton _rbPreviewAll = new() { Text = "すべて", AutoSize = true, Checked = true };
    private readonly RadioButton _rbPreviewCounted = new() { Text = "ロジックのみ", AutoSize = true };
    private readonly RadioButton _rbPreviewExcluded = new() { Text = "除外のみ", AutoSize = true };
    private readonly LinePreviewListView _previewList = new() { Dock = DockStyle.Fill };

    private DirectoryAnalysisSummary? _lastSummary;
    private IReadOnlyList<FileAnalysisResult> _displayedFiles = [];
    private IReadOnlyList<LineAnalysisInfo> _currentPreviewAllLines = [];
    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _previewCts;
    private readonly string? _startupFolder;

    public MainForm(string? startupFolder = null)
    {
        _startupFolder = startupFolder;
        _registry = new AnalyzerRegistry([new CSharpLineAnalyzer()]);
        _scanner = new DirectoryScanner(_registry);

        InitializeComponent();
        BuildLayout();
        ConfigureGrid();
        WireEvents();

        // 保存済み設定の復元
        var settings = SettingsStore.LoadOrDefault();
        _optionsPanel.LoadFromSettings(settings);
        if (!string.IsNullOrWhiteSpace(startupFolder))
        {
            _txtFolder.Text = startupFolder;
        }
        else if (!string.IsNullOrWhiteSpace(settings.LastTargetDirectory))
        {
            _txtFolder.Text = settings.LastTargetDirectory;
        }
    }

    private void BuildLayout()
    {
        AllowDrop = true;

        // 1. 上部入力・進捗パネル
        var topPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 5,
            RowCount = 2,
            Height = 68,
            Padding = new Padding(8, 6, 8, 4)
        };
        topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        topPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        topPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));

        var lblFolder = new Label { Text = "対象フォルダ:", AutoSize = true, Anchor = AnchorStyles.Left };
        _txtFolder.Dock = DockStyle.Fill;
        _btnScan.FlatAppearance.BorderSize = 0;

        topPanel.Controls.Add(lblFolder, 0, 0);
        topPanel.Controls.Add(_txtFolder, 1, 0);
        topPanel.Controls.Add(_btnBrowse, 2, 0);
        topPanel.Controls.Add(_btnScan, 3, 0);
        topPanel.Controls.Add(_btnCancel, 4, 0);

        topPanel.Controls.Add(_progressBar, 0, 1);
        topPanel.SetColumnSpan(_progressBar, 3);
        topPanel.Controls.Add(_lblProgress, 3, 1);
        topPanel.SetColumnSpan(_lblProgress, 2);

        // 2. メイン SplitContainer（左：設定パネル / 右：一覧＋プレビュー）
        var mainSplit = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            SplitterDistance = 320,
            Panel1MinSize = 260,
            Panel2MinSize = 500
        };
        mainSplit.Panel1.Controls.Add(_optionsPanel);

        // 3. 右ペイン（上：一覧グリッド / 下：行色分けプレビュー）
        var rightSplit = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            SplitterDistance = 360,
            Panel1MinSize = 180,
            Panel2MinSize = 180
        };

        // 右上：ツールバー＋DataGridView
        var gridToolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 36,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new Padding(6, 5, 6, 4)
        };
        gridToolbar.Controls.Add(new Label { Text = "絞り込み:", AutoSize = true, Margin = new Padding(0, 5, 4, 0) });
        gridToolbar.Controls.Add(_txtSearch);
        gridToolbar.Controls.Add(_btnCopy);
        gridToolbar.Controls.Add(_btnSave);

        rightSplit.Panel1.Controls.Add(_grid);
        rightSplit.Panel1.Controls.Add(gridToolbar);

        // 右下：プレビューヘッダ＋仮想ListView
        var previewHeader = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 2,
            Height = 52,
            BackColor = Color.FromArgb(248, 249, 252),
            Padding = new Padding(6, 4, 6, 2)
        };
        previewHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        previewHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        previewHeader.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        previewHeader.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));

        var previewFilterFlow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        previewFilterFlow.Controls.AddRange([_rbPreviewAll, _rbPreviewCounted, _rbPreviewExcluded]);

        previewHeader.Controls.Add(_lblPreviewFile, 0, 0);
        previewHeader.Controls.Add(previewFilterFlow, 1, 0);
        previewHeader.Controls.Add(_lblMatchedRules, 0, 1);
        previewHeader.SetColumnSpan(_lblMatchedRules, 2);

        rightSplit.Panel2.Controls.Add(_previewList);
        rightSplit.Panel2.Controls.Add(previewHeader);

        mainSplit.Panel2.Controls.Add(rightSplit);

        // Dock 追加順序に注意（Fill → Top → Top）
        Controls.Add(mainSplit);
        Controls.Add(_summaryStrip);
        Controls.Add(topPanel);
    }

    private void ConfigureGrid()
    {
        _grid.ReadOnly = true;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.MultiSelect = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.RowHeadersVisible = false;
        _grid.AutoGenerateColumns = false;
        // M-5: AllCells 禁止（大量行でフリーズするため固定幅＋Fillを採用）
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        _grid.BackgroundColor = Color.White;
        _grid.BorderStyle = BorderStyle.FixedSingle;

        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "FolderPath",
            DataPropertyName = nameof(FileGridRow.FolderPath),
            HeaderText = "フォルダパス",
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            MinimumWidth = 140
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "FileName",
            DataPropertyName = nameof(FileGridRow.FileName),
            HeaderText = "ファイル名",
            Width = 200
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "TotalLines",
            DataPropertyName = nameof(FileGridRow.TotalLines),
            HeaderText = "全体行数",
            Width = 88,
            DefaultCellStyle = new DataGridViewCellStyle { Alignment = DataGridViewContentAlignment.MiddleRight, Format = "N0" }
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "EffectiveLines",
            DataPropertyName = nameof(FileGridRow.EffectiveLines),
            HeaderText = "実質行数",
            Width = 88,
            DefaultCellStyle = new DataGridViewCellStyle { Alignment = DataGridViewContentAlignment.MiddleRight, Format = "N0", Font = new Font("Yu Gothic UI", 9f, FontStyle.Bold) }
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "EffectiveRatioPercent",
            DataPropertyName = nameof(FileGridRow.EffectiveRatioPercent),
            HeaderText = "実質率(%)",
            Width = 82,
            DefaultCellStyle = new DataGridViewCellStyle { Alignment = DataGridViewContentAlignment.MiddleRight, Format = "F1" }
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "Encoding",
            DataPropertyName = nameof(FileGridRow.DetectedEncoding),
            HeaderText = "文字コード",
            Width = 96
        });
    }

    private void WireEvents()
    {
        Shown += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_startupFolder) && Directory.Exists(_startupFolder))
            {
                await StartScanAsync();
            }
        };

        FormClosing += (_, _) => SaveCurrentSettingsQuietly();

        _btnBrowse.Click += (_, _) => BrowseFolder();
        _btnScan.Click += async (_, _) => await StartScanAsync();
        _btnCancel.Click += (_, _) => _scanCts?.Cancel();

        _txtSearch.TextChanged += (_, _) => RefreshGridFilter();
        _btnCopy.Click += (_, _) => CopyToClipboard();
        _btnSave.Click += (_, _) => SaveToFile();

        _grid.SelectionChanged += (_, _) => TriggerDebouncedPreviewLoad();
        _rbPreviewAll.CheckedChanged += (_, _) => ApplyPreviewFilter();
        _rbPreviewCounted.CheckedChanged += (_, _) => ApplyPreviewFilter();
        _rbPreviewExcluded.CheckedChanged += (_, _) => ApplyPreviewFilter();
        _previewList.SelectedLineChanged += (_, info) => UpdateMatchedRulesLabel(info);

        _optionsPanel.SettingsChanged += (_, _) => OnOptionsChanged();
        _optionsPanel.ExportConfigRequested += (_, _) => ExportSettingsJson();
        _optionsPanel.ImportConfigRequested += (_, _) => ImportSettingsJson();

        _summaryStrip.FailedLinkClicked += (_, _) => ShowFailedFilesDialog();

        // ドラッグ＆ドロップ（フォームおよびテキストボックス）
        DragEnter += OnDragEnterFolder;
        DragDrop += OnDragDropFolder;
        _txtFolder.AllowDrop = true;
        _txtFolder.DragEnter += OnDragEnterFolder;
        _txtFolder.DragDrop += OnDragDropFolder;
    }

    private void BrowseFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "解析対象のC#ソースコードフォルダを選択してください",
            UseDescriptionForTitle = true,
            InitialDirectory = Directory.Exists(_txtFolder.Text) ? _txtFolder.Text : string.Empty
        };

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _txtFolder.Text = dialog.SelectedPath;
        }
    }

    private void OnDragEnterFolder(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
        {
            e.Effect = DragDropEffects.Copy;
        }
    }

    private async void OnDragDropFolder(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0)
        {
            return;
        }

        var dropped = paths[0];
        var folder = Directory.Exists(dropped) ? dropped : Path.GetDirectoryName(dropped);
        if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
        {
            _txtFolder.Text = folder;
            await StartScanAsync();
        }
    }

    private async Task StartScanAsync()
    {
        var targetDir = _txtFolder.Text.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(targetDir) || !Directory.Exists(targetDir))
        {
            MessageBox.Show(this, "有効な対象フォルダを指定してください。", "フォルダ未指定", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _scanCts = new CancellationTokenSource();

        var optionsSnapshot = _optionsPanel.BuildAnalysisOptions();
        SetScanningState(isScanning: true);
        _previewList.ClearLines();
        _currentPreviewAllLines = [];
        _lblPreviewFile.Text = "プレビュー: 解析中...";
        _lblMatchedRules.Text = string.Empty;

        var progress = new Progress<ScanProgress>(p =>
        {
            if (p.DiscoveredFiles > 0)
            {
                _progressBar.Maximum = p.DiscoveredFiles;
                _progressBar.Value = Math.Min(p.ProcessedFiles, p.DiscoveredFiles);
                _lblProgress.Text = $"{p.ProcessedFiles:N0} / {p.DiscoveredFiles:N0} 件 ({p.CurrentFile})";
            }
            else
            {
                _lblProgress.Text = "ファイルを探索中...";
            }
        });

        try
        {
            var summary = await _scanner.ScanAsync(targetDir, optionsSnapshot, progress, _scanCts.Token);
            _lastSummary = summary;
            _summaryStrip.SetDirtyWarning(false);

            RefreshGridFilter();
            _lblProgress.Text = $"完了（{summary.TotalFileCount:N0}件 / {summary.Elapsed.TotalSeconds:F2}秒）";
            SaveCurrentSettingsQuietly();
        }
        catch (OperationCanceledException)
        {
            _lblProgress.Text = "キャンセルされました";
        }
        catch (Exception ex)
        {
            _lblProgress.Text = "エラーが発生しました";
            MessageBox.Show(this, $"解析中にエラーが発生しました:\n{ex.Message}", "解析エラー", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetScanningState(isScanning: false);
        }
    }

    private void SetScanningState(bool isScanning)
    {
        _btnScan.Enabled = !isScanning;
        _btnBrowse.Enabled = !isScanning;
        _txtFolder.Enabled = !isScanning;
        _optionsPanel.Enabled = !isScanning;
        _btnCancel.Enabled = isScanning;
        _btnCopy.Enabled = !isScanning && _displayedFiles.Count > 0;
        _btnSave.Enabled = !isScanning && _displayedFiles.Count > 0;

        if (isScanning)
        {
            _progressBar.Value = 0;
            _lblProgress.Text = "開始しています...";
        }
    }

    private void RefreshGridFilter()
    {
        if (_lastSummary is null)
        {
            return;
        }

        var useFullPath = _optionsPanel.BuildExportSettings().UseFullPath;
        _displayedFiles = ResultQueryService.FilterByKeyword(_lastSummary.Files, _txtSearch.Text);
        var metrics = ResultQueryService.ComputeMetrics(_displayedFiles);
        _summaryStrip.UpdateSummary(metrics, _lastSummary.SkippedAutoGeneratedCount, _lastSummary.FailedFiles.Count, _lastSummary.Elapsed);

        var rows = _displayedFiles.Select(f => new FileGridRow(f, useFullPath)).ToList();
        _grid.DataSource = new SortableBindingList<FileGridRow>(rows);

        _btnCopy.Enabled = _displayedFiles.Count > 0;
        _btnSave.Enabled = _displayedFiles.Count > 0;

        if (_displayedFiles.Count == 0)
        {
            _previewList.ClearLines();
            _currentPreviewAllLines = [];
            _lblPreviewFile.Text = "プレビュー: 該当ファイルなし";
            _lblMatchedRules.Text = string.Empty;
        }
    }

    private void OnOptionsChanged()
    {
        if (_lastSummary is null)
        {
            return;
        }

        var currentOptions = _optionsPanel.BuildAnalysisOptions();
        var isDirty = ResultQueryService.HasOptionsChanged(_lastSummary, currentOptions);
        _summaryStrip.SetDirtyWarning(isDirty);

        // フルパス/相対パス表示だけは即座にグリッドへ反映
        RefreshGridFilter();
    }

    /// <summary>
    /// M-5: 50ms デバウンス ＋ 専用 CancellationToken 付き非同期プレビュー読込。
    /// スキャン時点の OptionsSnapshot を使い、一覧の数値とプレビュー色分けの不整合を防ぐ。
    /// </summary>
    private async void TriggerDebouncedPreviewLoad()
    {
        _previewCts?.Cancel();
        _previewCts?.Dispose();
        _previewCts = new CancellationTokenSource();
        var ct = _previewCts.Token;

        if (_lastSummary is null || _grid.CurrentRow?.DataBoundItem is not FileGridRow row)
        {
            return;
        }

        try
        {
            await Task.Delay(50, ct);
            var targetFile = row.Source;
            _lblPreviewFile.Text = $"プレビュー読込中: {targetFile.RelativeFolderPath}\\{targetFile.FileName}...";

            var detailed = await Task.Run(
                () => _scanner.AnalyzeSingleFileAsync(
                    targetFile.FullPath,
                    _lastSummary.RootDirectory,
                    _lastSummary.OptionsSnapshot,
                    includeLineDetails: true,
                    ct),
                ct);

            if (ct.IsCancellationRequested || detailed is null)
            {
                return;
            }

            _currentPreviewAllLines = detailed.LineDetails ?? [];
            var warningSuffix = detailed.ParseWarning is not null ? $"  [⚠ {detailed.ParseWarning}]" : string.Empty;
            _lblPreviewFile.Text = $"プレビュー: {detailed.RelativeFolderPath}\\{detailed.FileName}  ({detailed.DetectedEncoding} / 全体 {detailed.TotalLines:N0} 行 / 実質 {detailed.EffectiveLines:N0} 行){warningSuffix}";
            _lblMatchedRules.Text = "行をクリックすると重複該当ルールを表示します（Ctrl+Cで選択行コピー）";

            ApplyPreviewFilter();
        }
        catch (OperationCanceledException)
        {
            // デバウンスキャンセル時は無視
        }
        catch (Exception ex)
        {
            _lblPreviewFile.Text = $"プレビュー読込エラー: {ex.Message}";
        }
    }

    private void ApplyPreviewFilter()
    {
        var mode = _rbPreviewCounted.Checked
            ? PreviewFilterMode.CountedOnly
            : _rbPreviewExcluded.Checked
                ? PreviewFilterMode.ExcludedOnly
                : PreviewFilterMode.All;

        var filtered = ResultQueryService.FilterPreviewLines(_currentPreviewAllLines, mode);
        _previewList.SetLines(filtered);
    }

    private void UpdateMatchedRulesLabel(LineAnalysisInfo? info)
    {
        if (info is null)
        {
            _lblMatchedRules.Text = string.Empty;
            return;
        }

        var (_, _, _, _, primaryLabel) = LinePreviewListView.GetStyle(info.PrimaryClassification);
        var state = info.IsCounted ? "カウント対象" : "除外";
        var flagsText = info.MatchedRules == LineRuleFlags.None ? "なし" : info.MatchedRules.ToString();
        _lblMatchedRules.Text = $"行 {info.LineNumber}: [{primaryLabel}] ({state})  |  該当フラグ: {flagsText}";
    }

    private IReadOnlyList<FileAnalysisResult> GetOrderedDisplayedFiles()
    {
        if (_grid.DataSource is SortableBindingList<FileGridRow> bound)
        {
            return bound.Select(r => r.Source).ToList();
        }
        return _displayedFiles;
    }

    private void CopyToClipboard()
    {
        var files = GetOrderedDisplayedFiles();
        if (files.Count == 0) return;

        var exportSettings = _optionsPanel.BuildExportSettings();
        // M-7: クリップボードコピーはBOMなし
        var text = TabularExporter.ExportToString(files, exportSettings);
        Clipboard.SetText(text);
        _lblProgress.Text = $"クリップボードに {exportSettings.Format.ToString().ToUpperInvariant()} 形式でコピーしました（{files.Count:N0}件）";
    }

    private void SaveToFile()
    {
        var files = GetOrderedDisplayedFiles();
        if (files.Count == 0) return;

        var exportSettings = _optionsPanel.BuildExportSettings();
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

                TabularExporter.ExportToFile(files, exportSettings, dialog.FileName);
                _lblProgress.Text = $"保存しました: {dialog.FileName}";
                SaveCurrentSettingsQuietly();
            }
            catch (Exception ex)
            {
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
                var settings = _optionsPanel.BuildAppSettings(_txtFolder.Text.Trim());
                SettingsStore.Save(settings, dialog.FileName);
                _lblProgress.Text = $"設定JSONを保存しました: {dialog.FileName}";
            }
            catch (Exception ex)
            {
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
                var loaded = SettingsStore.LoadStrict(dialog.FileName);
                _optionsPanel.LoadFromSettings(loaded);
                OnOptionsChanged();
                _lblProgress.Text = $"設定JSONを読み込みました: {dialog.FileName}";
            }
            catch (Exception ex)
            {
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
        using var form = new Form
        {
            Text = $"スキップ・エラーファイル一覧（{_lastSummary.FailedFiles.Count:N0}件）",
            Size = new Size(760, 420),
            StartPosition = FormStartPosition.CenterParent
        };
        var txt = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            Font = new Font("Consolas", 9f),
            Text = string.Join("\r\n\r\n", lines)
        };
        form.Controls.Add(txt);
        form.ShowDialog(this);
    }

    private void SaveCurrentSettingsQuietly()
    {
        try
        {
            var settings = _optionsPanel.BuildAppSettings(_txtFolder.Text.Trim());
            SettingsStore.Save(settings);
        }
        catch
        {
            // 設定保存失敗でアプリ終了を妨げない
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
