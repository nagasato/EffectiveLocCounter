using EffectiveLocCounter.Core.Models;
using EffectiveLocCounter.Core.Presets;

namespace EffectiveLocCounter.WinForms.Controls;

/// <summary>
/// 左ペインの設定パネル（除外ルールチェックボックス群・プリセット・カスタム除外・出力オプション・JSON入出力）。
/// </summary>
public sealed class RuleOptionsPanel : UserControl
{
    private bool _suppressEvents;
    private Font _sectionLabelFont = new("Yu Gothic UI", 9f, FontStyle.Bold);
    private readonly List<Label> _sectionLabels = [];
    private FontSectionControls _codeFontSection = null!;
    private FontSectionControls _gridFontSection = null!;
    private FontSectionControls _uiFontSection = null!;

    // 除外ルール CheckBox
    private readonly CheckBox _chkAutoGen = MakeCheck("自動生成ファイル除外 (*.Designer.cs 等)");
    private readonly CheckBox _chkIncludeExcluded = MakeCheck("  └ 除外ファイルも実質0行で一覧に含める");
    private readonly CheckBox _chkBlank = MakeCheck("空行・空白のみの行");
    private readonly CheckBox _chkSymbolOnly = MakeCheck("括弧・記号のみの行 ( { } ); 等 )");
    private readonly CheckBox _chkComments = MakeCheck("コメント行・XMLドキュメント");
    private readonly CheckBox _chkUsing = MakeCheck("using 句（メソッド内 using var は残す）");
    private readonly CheckBox _chkPreprocessor = MakeCheck("#region / #pragma / #if 等の指令行");
    private readonly CheckBox _chkSqlCompress = MakeCheck("複数行SQLを1行(1文)に圧縮");
    private readonly CheckBox _chkDiBoilerplate = MakeCheck("DIコンストラクタ／プライマリDI注入");
    private readonly CheckBox _chkDiOnlyService = MakeCheck("  └ DIらしい型のみに絞る (I*, *Service等)");
    private readonly CheckBox _chkDiRegistrations = MakeCheck("DIコンテナ登録 (services.AddScoped等)");
    private readonly CheckBox _chkNamespace = MakeCheck("namespace 宣言行");
    private readonly CheckBox _chkAttributes = MakeCheck("属性行 ([HttpGet] 等)");
    private readonly CheckBox _chkAutoProps = MakeCheck("自動実装プロパティ ({ get; set; })");
    private readonly CheckBox _chkFieldsConst = MakeCheck("定数・単純フィールド宣言");
    private readonly CheckBox _chkEnums = MakeCheck("enum 定義・メンバー");
    private readonly CheckBox _chkSimpleRecords = MakeCheck("プライマリコンストラクタのみの record");
    private readonly CheckBox _chkInterfaces = MakeCheck("interface の本体なしシグネチャ");

    // フィルタ設定
    private readonly TextBox _txtIgnoredDirs = new() { Dock = DockStyle.Top, Multiline = true, Height = 48, ScrollBars = ScrollBars.Vertical };
    private readonly TextBox _txtIgnoredFiles = new() { Dock = DockStyle.Top, Multiline = true, Height = 48, ScrollBars = ScrollBars.Vertical };
    private readonly TextBox _txtDiSuffixes = new() { Dock = DockStyle.Top, Multiline = true, Height = 56, ScrollBars = ScrollBars.Vertical };
    private readonly NumericUpDown _numMaxSizeMb = new() { Minimum = 0, Maximum = MaxFileSizeConverter.MaxMegabytes, Value = 16, Width = 80 };

    // 出力設定
    private readonly RadioButton _rbTsv = new() { Text = "TSV (タブ区切り)", AutoSize = true, Checked = true };
    private readonly RadioButton _rbCsv = new() { Text = "CSV (カンマ区切り)", AutoSize = true };
    private readonly CheckBox _chkFullPath = MakeCheck("フォルダパスをフルパスで出力");
    private readonly CheckBox _chkBreakdown = MakeCheck("詳細内訳カラムを追加出力");
    private readonly CheckBox _chkTotalRow = MakeCheck("末尾に TOTAL 合計行を追加");
    private readonly CheckBox _chkUtf8Bom = MakeCheck("ファイル保存時に UTF-8 (BOM付) を使用");

    public event EventHandler? SettingsChanged;
    public event EventHandler? DisplaySettingsChanged;
    public event EventHandler? ExportConfigRequested;
    public event EventHandler? ImportConfigRequested;

    public RuleOptionsPanel()
    {
        Dock = DockStyle.Fill;

        var tabs = new TabControl { Dock = DockStyle.Fill };
        var rulesTab = new TabPage("除外ルール");
        var filterExportTab = new TabPage("フィルタ・出力");
        var displayTab = new TabPage("表示");

        BuildRulesTab(rulesTab);
        BuildFilterExportTab(filterExportTab);
        BuildDisplayTab(displayTab);

        tabs.TabPages.Add(rulesTab);
        tabs.TabPages.Add(filterExportTab);
        tabs.TabPages.Add(displayTab);
        Controls.Add(tabs);

        LoadDisplaySettings(FontSettingsHelper.NormalizeDisplaySettings(null));
        WireEvents();
    }

    private void BuildRulesTab(TabPage tab)
    {
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(6) };
        var stack = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top
        };

        // プリセットボタン行
        var presetLabel = MakeSectionLabel("プリセット一括切替");
        var presetRow = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 2, 0, 6) };
        var btnAll = new Button { Text = "すべてON", AutoSize = true, Padding = new Padding(4, 1, 4, 1) };
        var btnBasic = new Button { Text = "基本のみ", AutoSize = true, Padding = new Padding(4, 1, 4, 1) };
        var btnLogic = new Button { Text = "ロジック特化", AutoSize = true, Padding = new Padding(4, 1, 4, 1) };

        btnAll.Click += (_, _) => ApplyPreset(AnalysisPresetKind.All);
        btnBasic.Click += (_, _) => ApplyPreset(AnalysisPresetKind.Basic);
        btnLogic.Click += (_, _) => ApplyPreset(AnalysisPresetKind.LogicFocused);

        presetRow.Controls.AddRange([btnAll, btnBasic, btnLogic]);

        stack.Controls.Add(presetLabel);
        stack.Controls.Add(presetRow);

        stack.Controls.Add(MakeSectionLabel("■ ファイル・基本構文"));
        stack.Controls.AddRange([_chkAutoGen, _chkIncludeExcluded, _chkBlank, _chkSymbolOnly, _chkComments, _chkUsing, _chkPreprocessor]);

        stack.Controls.Add(MakeSectionLabel("■ SQL・DIボイラープレート"));
        stack.Controls.AddRange([_chkSqlCompress, _chkDiBoilerplate, _chkDiOnlyService, _chkDiRegistrations]);

        stack.Controls.Add(MakeSectionLabel("■ 宣言・DTO系"));
        stack.Controls.AddRange([_chkNamespace, _chkAttributes, _chkAutoProps, _chkFieldsConst, _chkEnums, _chkSimpleRecords, _chkInterfaces]);

        scroll.Controls.Add(stack);
        tab.Controls.Add(scroll);
    }

    private void BuildFilterExportTab(TabPage tab)
    {
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(8) };
        var layout = new TableLayoutPanel
        {
            ColumnCount = 1,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        void AddRow(Control c)
        {
            var row = layout.RowCount++;
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(c, 0, row);
        }

        AddRow(MakeSectionLabel("■ 出力形式（TSV / CSV）"));
        var fmtFlow = new FlowLayoutPanel { AutoSize = true, WrapContents = true };
        fmtFlow.Controls.AddRange([_rbTsv, _rbCsv]);
        AddRow(fmtFlow);
        AddRow(_chkFullPath);
        AddRow(_chkBreakdown);
        AddRow(_chkTotalRow);
        AddRow(_chkUtf8Bom);

        AddRow(MakeSectionLabel("■ 探索除外フォルダ名（; 区切り）"));
        AddRow(_txtIgnoredDirs);

        AddRow(MakeSectionLabel("■ 除外ファイルパターン（; 区切り / * 使用可）"));
        AddRow(_txtIgnoredFiles);

        AddRow(MakeSectionLabel("■ DI型判定サフィックス（; 区切り）"));
        AddRow(_txtDiSuffixes);

        AddRow(MakeSectionLabel("■ 最大ファイルサイズ (MB, 0=無制限)"));
        AddRow(_numMaxSizeMb);

        AddRow(MakeSectionLabel("■ 設定JSON（CLI --config 互換）"));
        var jsonRow = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 4, 0, 8) };
        var btnExportCfg = new Button { Text = "JSON保存...", AutoSize = true };
        var btnImportCfg = new Button { Text = "JSON読込...", AutoSize = true };
        btnExportCfg.Click += (_, _) => ExportConfigRequested?.Invoke(this, EventArgs.Empty);
        btnImportCfg.Click += (_, _) => ImportConfigRequested?.Invoke(this, EventArgs.Empty);
        jsonRow.Controls.AddRange([btnExportCfg, btnImportCfg]);
        AddRow(jsonRow);

        scroll.Controls.Add(layout);
        tab.Controls.Add(scroll);
    }

    private void BuildDisplayTab(TabPage tab)
    {
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(8) };
        var layout = new TableLayoutPanel
        {
            ColumnCount = 1,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        void AddRow(Control c)
        {
            var row = layout.RowCount++;
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(c, 0, row);
        }

        var installedFamilies = FontFactory.GetInstalledFontFamilyNames();

        _codeFontSection = new FontSectionControls(
            FontTargetKind.CodePreview,
            MakeSectionLabel("■ コードプレビュー（等幅）"),
            "var x = 0; // 日本語 0O1lI",
            installedFamilies,
            () => RaiseDisplayChanged(),
            () => FindForm());

        _gridFontSection = new FontSectionControls(
            FontTargetKind.Grid,
            MakeSectionLabel("■ ファイル一覧 (Grid)"),
            "MainForm.cs  1,234  85.2%",
            installedFamilies,
            () => RaiseDisplayChanged(),
            () => FindForm());

        _uiFontSection = new FontSectionControls(
            FontTargetKind.Ui,
            MakeSectionLabel("■ その他のUI全体"),
            "実質ロジック行数: 1,234",
            installedFamilies,
            () => RaiseDisplayChanged(),
            () => FindForm());

        AddRow(_codeFontSection.Container);
        AddRow(_gridFontSection.Container);
        AddRow(_uiFontSection.Container);

        var resetAllRow = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = true,
            Margin = new Padding(0, 10, 0, 8)
        };
        var btnResetAll = new Button
        {
            Text = "すべて既定に戻す",
            AutoSize = true,
            Padding = new Padding(6, 2, 6, 2)
        };
        btnResetAll.Click += (_, _) =>
        {
            LoadDisplaySettings(FontSettingsHelper.NormalizeDisplaySettings(null));
            RaiseDisplayChanged();
        };
        resetAllRow.Controls.Add(btnResetAll);
        AddRow(resetAllRow);

        scroll.Controls.Add(layout);
        tab.Controls.Add(scroll);
    }

    private void WireEvents()
    {
        CheckBox[] allChecks =
        [
            _chkAutoGen, _chkIncludeExcluded, _chkBlank, _chkSymbolOnly, _chkComments, _chkUsing,
            _chkPreprocessor, _chkSqlCompress, _chkDiBoilerplate, _chkDiOnlyService, _chkDiRegistrations,
            _chkNamespace, _chkAttributes, _chkAutoProps, _chkFieldsConst, _chkEnums, _chkSimpleRecords,
            _chkInterfaces, _chkFullPath, _chkBreakdown, _chkTotalRow, _chkUtf8Bom
        ];

        foreach (var cb in allChecks)
        {
            cb.CheckedChanged += (_, _) =>
            {
                UpdateSubOptionStates();
                RaiseChanged();
            };
        }

        _rbTsv.CheckedChanged += (_, _) => RaiseChanged();
        _rbCsv.CheckedChanged += (_, _) => RaiseChanged();
        _txtIgnoredDirs.TextChanged += (_, _) => RaiseChanged();
        _txtIgnoredFiles.TextChanged += (_, _) => RaiseChanged();
        _txtDiSuffixes.TextChanged += (_, _) => RaiseChanged();
        _numMaxSizeMb.ValueChanged += (_, _) => RaiseChanged();
    }

    private void UpdateSubOptionStates()
    {
        _chkIncludeExcluded.Enabled = _chkAutoGen.Checked;
        _chkDiOnlyService.Enabled = _chkDiBoilerplate.Checked;
    }

    private void ApplyPreset(AnalysisPresetKind preset)
    {
        var current = BuildAnalysisOptions();
        var updated = AnalysisPresets.ApplyPreset(current, preset);
        var tempSettings = new AppSettings();
        tempSettings.ApplyFromAnalysisOptions(updated);
        tempSettings.Export = BuildExportSettings();
        LoadFromSettings(tempSettings);
        RaiseChanged();
    }

    public void LoadFromSettings(AppSettings settings)
    {
        _suppressEvents = true;
        try
        {
            var r = settings.Rules;
            _chkAutoGen.Checked = r.ExcludeAutoGeneratedFiles;
            _chkIncludeExcluded.Checked = r.IncludeExcludedFilesInResult;
            _chkBlank.Checked = r.ExcludeBlankLines;
            _chkSymbolOnly.Checked = r.ExcludeSymbolOnlyLines;
            _chkComments.Checked = r.ExcludeComments;
            _chkUsing.Checked = r.ExcludeUsingDirectives;
            _chkPreprocessor.Checked = r.ExcludePreprocessorDirectives;
            _chkSqlCompress.Checked = r.CompressMultiLineSqlToOneLine;
            _chkDiBoilerplate.Checked = r.ExcludeDiBoilerplate;
            _chkDiOnlyService.Checked = r.DiOnlyLikelyServiceTypes;
            _chkDiRegistrations.Checked = r.ExcludeDiRegistrations;
            _chkNamespace.Checked = r.ExcludeNamespaceDeclarations;
            _chkAttributes.Checked = r.ExcludeAttributes;
            _chkAutoProps.Checked = r.ExcludeAutoProperties;
            _chkFieldsConst.Checked = r.ExcludeFieldsAndConstants;
            _chkEnums.Checked = r.ExcludeEnums;
            _chkSimpleRecords.Checked = r.ExcludeSimpleRecords;
            _chkInterfaces.Checked = r.ExcludeInterfaces;

            _txtIgnoredDirs.Text = string.Join("; ", settings.Filters.IgnoredDirectoryNames);
            _txtIgnoredFiles.Text = string.Join("; ", settings.Filters.IgnoredFilePatterns);
            _txtDiSuffixes.Text = string.Join("; ", settings.Filters.DiTypeSuffixes);
            _numMaxSizeMb.Value = MaxFileSizeConverter.BytesToMegabytes(settings.Filters.MaxFileSizeBytes);

            _rbTsv.Checked = settings.Export.Format == ExportFormat.Tsv;
            _rbCsv.Checked = settings.Export.Format == ExportFormat.Csv;
            _chkFullPath.Checked = settings.Export.UseFullPath;
            _chkBreakdown.Checked = settings.Export.IncludeBreakdownColumns;
            _chkTotalRow.Checked = settings.Export.IncludeTotalRow;
            _chkUtf8Bom.Checked = settings.Export.UseUtf8BomForFile;

            if (settings.Display is not null)
            {
                ApplyDisplaySettingsToControls(settings.Display);
            }

            UpdateSubOptionStates();
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    public void LoadDisplaySettings(DisplaySettings display)
    {
        _suppressEvents = true;
        try
        {
            ApplyDisplaySettingsToControls(display);
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void ApplyDisplaySettingsToControls(DisplaySettings display)
    {
        var normalized = FontSettingsHelper.NormalizeDisplaySettings(display);
        _codeFontSection.Load(normalized.CodePreviewFont);
        _gridFontSection.Load(normalized.GridFont);
        _uiFontSection.Load(normalized.UiFont);
    }

    public DisplaySettings BuildDisplaySettings() => FontSettingsHelper.NormalizeDisplaySettings(new DisplaySettings
    {
        CodePreviewFont = _codeFontSection.CurrentSetting,
        GridFont = _gridFontSection.CurrentSetting,
        UiFont = _uiFontSection.CurrentSetting
    });

    public void SetCodePreviewFontSize(float size)
    {
        _suppressEvents = true;
        try
        {
            _codeFontSection.SetSize(size);
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    public void ApplyUiFont(FontSetting uiSetting)
    {
        var newFont = FontFactory.CreateFont(uiSetting, FontTargetKind.Ui, forceBold: true);
        if (!FontFactory.ShouldReplaceFont(_sectionLabelFont, newFont))
        {
            newFont.Dispose();
            return;
        }

        var oldFont = _sectionLabelFont;
        _sectionLabelFont = newFont;
        foreach (var label in _sectionLabels)
        {
            label.Font = newFont;
        }
        FontFactory.DisposeIfUnused(oldFont, _sectionLabels);
    }

    public AnalysisOptions BuildAnalysisOptions() => new()
    {
        ExcludeAutoGeneratedFiles = _chkAutoGen.Checked,
        IncludeExcludedFilesInResult = _chkIncludeExcluded.Checked,
        ExcludeBlankLines = _chkBlank.Checked,
        ExcludeSymbolOnlyLines = _chkSymbolOnly.Checked,
        ExcludeComments = _chkComments.Checked,
        ExcludeUsingDirectives = _chkUsing.Checked,
        ExcludePreprocessorDirectives = _chkPreprocessor.Checked,
        CompressMultiLineSqlToOneLine = _chkSqlCompress.Checked,
        ExcludeDiBoilerplate = _chkDiBoilerplate.Checked,
        DiOnlyLikelyServiceTypes = _chkDiOnlyService.Checked,
        ExcludeDiRegistrations = _chkDiRegistrations.Checked,
        ExcludeNamespaceDeclarations = _chkNamespace.Checked,
        ExcludeAttributes = _chkAttributes.Checked,
        ExcludeAutoProperties = _chkAutoProps.Checked,
        ExcludeFieldsAndConstants = _chkFieldsConst.Checked,
        ExcludeEnums = _chkEnums.Checked,
        ExcludeSimpleRecords = _chkSimpleRecords.Checked,
        ExcludeInterfaces = _chkInterfaces.Checked,
        IgnoredDirectoryNames = SplitSemicolonList(_txtIgnoredDirs.Text),
        IgnoredFilePatterns = SplitSemicolonList(_txtIgnoredFiles.Text),
        DiTypeSuffixes = SplitSemicolonList(_txtDiSuffixes.Text),
        MaxFileSizeBytes = (long)_numMaxSizeMb.Value * MaxFileSizeConverter.BytesPerMegabyte
    };

    public ExportSettings BuildExportSettings() => new()
    {
        Format = _rbCsv.Checked ? ExportFormat.Csv : ExportFormat.Tsv,
        UseFullPath = _chkFullPath.Checked,
        IncludeBreakdownColumns = _chkBreakdown.Checked,
        IncludeTotalRow = _chkTotalRow.Checked,
        UseUtf8BomForFile = _chkUtf8Bom.Checked
    };

    public AppSettings BuildAppSettings(string lastTargetDirectory)
    {
        var settings = new AppSettings
        {
            LastTargetDirectory = lastTargetDirectory,
            Export = BuildExportSettings(),
            Display = BuildDisplaySettings()
        };
        settings.ApplyFromAnalysisOptions(BuildAnalysisOptions());
        return settings;
    }

    private void RaiseChanged()
    {
        if (!_suppressEvents)
        {
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void RaiseDisplayChanged()
    {
        if (!_suppressEvents)
        {
            DisplaySettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static string[] SplitSemicolonList(string text)
        => text.Split([';', '\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static CheckBox MakeCheck(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Margin = new Padding(2, 2, 2, 2)
    };

    private Label MakeSectionLabel(string text)
    {
        var label = new Label
        {
            Text = text,
            AutoSize = true,
            Font = _sectionLabelFont,
            ForeColor = Color.FromArgb(45, 65, 90),
            Margin = new Padding(0, 8, 0, 2)
        };
        _sectionLabels.Add(label);
        return label;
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
                _codeFontSection?.Dispose();
                _gridFontSection?.Dispose();
                _uiFontSection?.Dispose();
                _sectionLabelFont.Dispose();
            }
        }
    }

    private sealed class FontSectionControls : IDisposable
    {
        private readonly FontTargetKind _kind;
        private readonly IReadOnlyList<string> _installedFamilies;
        private readonly Dictionary<string, string> _familyLookup;
        private readonly Action _onChanged;
        private readonly Func<IWin32Window?> _ownerProvider;
        private readonly ComboBox _cmbFamily;
        private readonly NumericUpDown _numSize;
        private readonly Label _lblSample;
        private FontSetting _currentSetting;
        private Font? _sampleFont;
        private bool _updating;
        private bool _clearSelectionPending;
        private bool _clearSelectionAllowWhenFocused;

        public TableLayoutPanel Container { get; }
        public FontSetting CurrentSetting => _currentSetting.Clone();

        public FontSectionControls(
            FontTargetKind kind,
            Label headerLabel,
            string sampleText,
            IReadOnlyList<string> installedFamilies,
            Action onChanged,
            Func<IWin32Window?> ownerProvider)
        {
            _kind = kind;
            _installedFamilies = installedFamilies;
            _familyLookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in installedFamilies)
            {
                _familyLookup.TryAdd(name, name);
            }
            _onChanged = onChanged;
            _ownerProvider = ownerProvider;
            _currentSetting = FontSettingsHelper.CreateDefaultFontSetting(kind);

            var (minSize, maxSize, defaultSize) = FontSettingsHelper.GetSizeBounds(kind);

            Container = new TableLayoutPanel
            {
                ColumnCount = 1,
                RowCount = 4,
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = new Padding(0, 0, 0, 6)
            };
            Container.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Container.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Container.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Container.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Container.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _cmbFamily = new ComboBox
            {
                Dock = DockStyle.Top,
                DropDownStyle = ComboBoxStyle.DropDown,
                AutoCompleteMode = AutoCompleteMode.SuggestAppend,
                AutoCompleteSource = AutoCompleteSource.ListItems,
                Margin = new Padding(0, 2, 0, 4)
            };
            _cmbFamily.BeginUpdate();
            foreach (var family in installedFamilies)
            {
                _cmbFamily.Items.Add(family);
            }
            _cmbFamily.EndUpdate();

            var controlsRow = new FlowLayoutPanel
            {
                AutoSize = true,
                WrapContents = true,
                Margin = new Padding(0, 0, 0, 4)
            };
            var lblSize = new Label
            {
                Text = "サイズ:",
                AutoSize = true,
                Margin = new Padding(0, 5, 2, 0)
            };
            _numSize = new NumericUpDown
            {
                DecimalPlaces = 1,
                Increment = 0.5m,
                Minimum = (decimal)minSize,
                Maximum = (decimal)maxSize,
                Value = (decimal)defaultSize,
                Width = 68,
                Margin = new Padding(0, 2, 6, 0)
            };
            var btnDialog = new Button
            {
                Text = "詳細...",
                AutoSize = true,
                Padding = new Padding(4, 1, 4, 1),
                Margin = new Padding(0, 0, 4, 0)
            };
            var btnReset = new Button
            {
                Text = "既定",
                AutoSize = true,
                Padding = new Padding(4, 1, 4, 1),
                Margin = new Padding(0, 0, 0, 0)
            };
            controlsRow.Controls.AddRange([lblSize, _numSize, btnDialog, btnReset]);

            _lblSample = new Label
            {
                Text = sampleText,
                Dock = DockStyle.Top,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.White,
                ForeColor = Color.FromArgb(30, 30, 30),
                Padding = new Padding(6, 4, 6, 4),
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0, 0, 0, 2)
            };

            Container.Controls.Add(headerLabel, 0, 0);
            Container.Controls.Add(_cmbFamily, 0, 1);
            Container.Controls.Add(controlsRow, 0, 2);
            Container.Controls.Add(_lblSample, 0, 3);

            _cmbFamily.HandleCreated += (_, _) => ScheduleClearComboSelection(allowWhenFocused: false);
            _cmbFamily.VisibleChanged += (_, _) =>
            {
                if (_cmbFamily.Visible)
                {
                    ScheduleClearComboSelection(allowWhenFocused: false);
                }
            };
            _cmbFamily.Resize += (_, _) => ScheduleClearComboSelection(allowWhenFocused: false);
            _cmbFamily.DropDownClosed += (_, _) => ScheduleClearComboSelection(allowWhenFocused: true);

            _cmbFamily.SelectedIndexChanged += (_, _) =>
            {
                if (_updating || _cmbFamily.SelectedItem is not string selected)
                {
                    return;
                }

                if (string.Equals(_currentSetting.FamilyName, selected, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                _currentSetting.FamilyName = selected;
                UpdateSampleFont();
                _onChanged();
            };

            _cmbFamily.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    CommitTypedFamily();
                    ScheduleClearComboSelection(allowWhenFocused: true);
                    e.SuppressKeyPress = true;
                    e.Handled = true;
                }
            };

            _cmbFamily.Leave += (_, _) =>
            {
                CommitTypedFamily();
                ScheduleClearComboSelection(allowWhenFocused: false);
            };

            _numSize.ValueChanged += (_, _) =>
            {
                if (_updating)
                {
                    return;
                }

                var nextSize = FontSettingsHelper.NormalizeSize((float)_numSize.Value, _kind);
                var normalizedDecimal = (decimal)nextSize;
                if (_numSize.Value != normalizedDecimal)
                {
                    _updating = true;
                    try
                    {
                        _numSize.Value = normalizedDecimal;
                    }
                    finally
                    {
                        _updating = false;
                    }
                }

                if (MathF.Abs(_currentSetting.Size - nextSize) < 0.001f)
                {
                    return;
                }

                _currentSetting.Size = nextSize;
                UpdateSampleFont();
                _onChanged();
            };

            btnDialog.Click += (_, _) => ShowFontDialog();

            btnReset.Click += (_, _) =>
            {
                Load(FontSettingsHelper.CreateDefaultFontSetting(_kind));
                _onChanged();
            };
        }

        public void Load(FontSetting setting)
        {
            _updating = true;
            try
            {
                _currentSetting = FontSettingsHelper.NormalizeFontSetting(setting, _kind);
                var displayFamily = FontFactory.ResolveDisplayFamilyName(_currentSetting, _kind);
                var idx = FindComboIndex(displayFamily);
                if (idx >= 0)
                {
                    _cmbFamily.SelectedIndex = idx;
                }
                else
                {
                    _cmbFamily.SelectedIndex = -1;
                    _cmbFamily.Text = displayFamily;
                }

                _numSize.Value = (decimal)_currentSetting.Size;
                UpdateSampleFont();
            }
            finally
            {
                _updating = false;
            }
            ScheduleClearComboSelection(allowWhenFocused: false);
        }

        public void SetSize(float size)
        {
            _updating = true;
            try
            {
                var normalized = FontSettingsHelper.NormalizeSize(size, _kind);
                _currentSetting.Size = normalized;
                _numSize.Value = (decimal)normalized;
                UpdateSampleFont();
            }
            finally
            {
                _updating = false;
            }
        }

        private void CommitTypedFamily()
        {
            if (_updating)
            {
                return;
            }

            var typed = _cmbFamily.Text.Trim();
            var resolvedCurrent = FontFactory.ResolveDisplayFamilyName(_currentSetting, _kind);

            if (!string.IsNullOrEmpty(typed) && _familyLookup.TryGetValue(typed, out var canonical))
            {
                if (!string.Equals(canonical, resolvedCurrent, StringComparison.OrdinalIgnoreCase))
                {
                    _currentSetting.FamilyName = canonical;
                    SetComboSelectionSilently(canonical);
                    UpdateSampleFont();
                    _onChanged();
                    return;
                }

                SetComboSelectionSilently(canonical);
                return;
            }

            SetComboSelectionSilently(resolvedCurrent);
        }

        private void SetComboSelectionSilently(string familyName)
        {
            var prev = _updating;
            _updating = true;
            try
            {
                var idx = FindComboIndex(familyName);
                if (idx >= 0)
                {
                    _cmbFamily.SelectedIndex = idx;
                }
                else
                {
                    _cmbFamily.SelectedIndex = -1;
                    _cmbFamily.Text = familyName;
                }
            }
            finally
            {
                _updating = prev;
            }
            ScheduleClearComboSelection(allowWhenFocused: false);
        }

        private void ScheduleClearComboSelection(bool allowWhenFocused)
        {
            if (_cmbFamily.IsDisposed || !_cmbFamily.IsHandleCreated)
            {
                return;
            }

            _clearSelectionAllowWhenFocused |= allowWhenFocused;
            if (_clearSelectionPending)
            {
                return;
            }

            _clearSelectionPending = true;
            _cmbFamily.BeginInvoke(ClearComboSelection);
        }

        private void ClearComboSelection()
        {
            var allowWhenFocused = _clearSelectionAllowWhenFocused;
            _clearSelectionPending = false;
            _clearSelectionAllowWhenFocused = false;

            if (_cmbFamily.IsDisposed || !_cmbFamily.IsHandleCreated)
            {
                return;
            }

            if (!allowWhenFocused && _cmbFamily.Focused)
            {
                return;
            }

            _cmbFamily.Select(0, 0);
        }

        private int FindComboIndex(string familyName)
        {
            for (var i = 0; i < _installedFamilies.Count; i++)
            {
                if (string.Equals(_installedFamilies[i], familyName, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
            return -1;
        }

        private void ShowFontDialog()
        {
            var (minSize, maxSize, _) = FontSettingsHelper.GetSizeBounds(_kind);
            using var currentFont = FontFactory.CreateFont(_currentSetting, _kind);
            using var dialog = new FontDialog
            {
                Font = currentFont,
                ShowEffects = false,
                FontMustExist = true,
                MinSize = (int)MathF.Ceiling(minSize),
                MaxSize = (int)MathF.Floor(maxSize)
            };

            if (dialog.ShowDialog(_ownerProvider()) != DialogResult.OK)
            {
                return;
            }

            dialog.MinSize = 0;
            dialog.MaxSize = 0;
            var dialogFont = dialog.Font;
            try
            {
                var selected = new FontSetting
                {
                    FamilyName = dialogFont.FontFamily.Name,
                    Size = FontSettingsHelper.NormalizeFontDialogSize(dialogFont.SizeInPoints, _kind),
                    Bold = dialogFont.Bold,
                    Italic = dialogFont.Italic
                };
                Load(selected);
                _onChanged();
            }
            finally
            {
                if (!ReferenceEquals(dialogFont, currentFont))
                {
                    dialogFont.Dispose();
                }
            }
        }

        private void UpdateSampleFont()
        {
            var newFont = FontFactory.CreateFont(_currentSetting, _kind);
            if (!FontFactory.ShouldReplaceFont(_sampleFont, newFont))
            {
                newFont.Dispose();
                _lblSample.Height = Math.Max(26, _sampleFont!.Height + 12);
                return;
            }

            var oldFont = _sampleFont;
            _sampleFont = newFont;
            _lblSample.Font = newFont;
            _lblSample.Height = Math.Max(26, newFont.Height + 12);
            FontFactory.DisposeIfUnused(oldFont, _lblSample);
        }

        public void Dispose()
        {
            _sampleFont?.Dispose();
            _sampleFont = null;
        }
    }
}
