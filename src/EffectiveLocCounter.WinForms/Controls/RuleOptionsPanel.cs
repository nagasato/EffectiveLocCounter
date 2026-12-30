using EffectiveLocCounter.Core.Models;
using EffectiveLocCounter.Core.Presets;

namespace EffectiveLocCounter.WinForms.Controls;

/// <summary>
/// 左ペインの設定パネル（除外ルールチェックボックス群・プリセット・カスタム除外・出力オプション・JSON入出力）。
/// </summary>
public sealed class RuleOptionsPanel : UserControl
{
    private bool _suppressEvents;
    private readonly Font _sectionLabelFont = new("Yu Gothic UI", 9f, FontStyle.Bold);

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
    public event EventHandler? ExportConfigRequested;
    public event EventHandler? ImportConfigRequested;

    public RuleOptionsPanel()
    {
        Dock = DockStyle.Fill;

        var tabs = new TabControl { Dock = DockStyle.Fill };
        var rulesTab = new TabPage("除外ルール");
        var filterExportTab = new TabPage("フィルタ・出力");

        BuildRulesTab(rulesTab);
        BuildFilterExportTab(filterExportTab);

        tabs.TabPages.Add(rulesTab);
        tabs.TabPages.Add(filterExportTab);
        Controls.Add(tabs);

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

            UpdateSubOptionStates();
        }
        finally
        {
            _suppressEvents = false;
        }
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
            Export = BuildExportSettings()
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

    private static string[] SplitSemicolonList(string text)
        => text.Split([';', '\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static CheckBox MakeCheck(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Margin = new Padding(2, 2, 2, 2)
    };

    private Label MakeSectionLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Font = _sectionLabelFont,
        ForeColor = Color.FromArgb(45, 65, 90),
        Margin = new Padding(0, 8, 0, 2)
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
                _sectionLabelFont.Dispose();
            }
        }
    }
}
