#nullable enable

namespace EffectiveLocCounter.WinForms;

partial class MainForm
{
    /// <summary>
    ///  Required designer variable.
    /// </summary>
    private System.ComponentModel.IContainer? components = null;

    /// <summary>
    ///  Clean up any resources being used.
    /// </summary>
    /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing && (components != null))
        {
            components.Dispose();
        }
        try
        {
            base.Dispose(disposing);
        }
        finally
        {
            if (disposing)
            {
                DisposeManagedFonts();
            }
        }
    }

    #region Windows Form Designer generated code

    /// <summary>
    ///  Required method for Designer support - do not modify
    ///  the contents of this method with the code editor.
    /// </summary>
    private void InitializeComponent()
    {
        DataGridViewCellStyle dataGridViewCellStyle1 = new DataGridViewCellStyle();
        DataGridViewCellStyle dataGridViewCellStyle2 = new DataGridViewCellStyle();
        DataGridViewCellStyle dataGridViewCellStyle3 = new DataGridViewCellStyle();
        topPanel = new TableLayoutPanel();
        lblFolder = new Label();
        txtFolder = new TextBox();
        btnBrowse = new Button();
        btnScan = new Button();
        btnCancel = new Button();
        progressBar = new ProgressBar();
        lblProgress = new Label();
        summaryStrip = new Controls.SummaryStripPanel();
        mainSplit = new SplitContainer();
        optionsPanel = new Controls.RuleOptionsPanel();
        rightSplit = new SplitContainer();
        grid = new Controls.DoubleBufferedDataGridView();
        colFolderPath = new DataGridViewTextBoxColumn();
        colFileName = new DataGridViewTextBoxColumn();
        colTotalLines = new DataGridViewTextBoxColumn();
        colEffectiveLines = new DataGridViewTextBoxColumn();
        colEffectiveRatioPercent = new DataGridViewTextBoxColumn();
        colEncoding = new DataGridViewTextBoxColumn();
        gridToolbar = new FlowLayoutPanel();
        lblSearch = new Label();
        txtSearch = new TextBox();
        btnCopy = new Button();
        btnSave = new Button();
        previewList = new Controls.LinePreviewListView();
        previewHeader = new TableLayoutPanel();
        lblPreviewFile = new Label();
        previewFilterFlow = new FlowLayoutPanel();
        rbPreviewAll = new RadioButton();
        rbPreviewCounted = new RadioButton();
        rbPreviewExcluded = new RadioButton();
        lblMatchedRules = new Label();
        topPanel.SuspendLayout();
        ((System.ComponentModel.ISupportInitialize)mainSplit).BeginInit();
        mainSplit.Panel1.SuspendLayout();
        mainSplit.Panel2.SuspendLayout();
        mainSplit.SuspendLayout();
        ((System.ComponentModel.ISupportInitialize)rightSplit).BeginInit();
        rightSplit.Panel1.SuspendLayout();
        rightSplit.Panel2.SuspendLayout();
        rightSplit.SuspendLayout();
        ((System.ComponentModel.ISupportInitialize)grid).BeginInit();
        gridToolbar.SuspendLayout();
        previewHeader.SuspendLayout();
        previewFilterFlow.SuspendLayout();
        SuspendLayout();
        // 
        // topPanel
        // 
        topPanel.AutoSize = true;
        topPanel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        topPanel.ColumnCount = 5;
        topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        topPanel.Controls.Add(lblFolder, 0, 0);
        topPanel.Controls.Add(txtFolder, 1, 0);
        topPanel.Controls.Add(btnBrowse, 2, 0);
        topPanel.Controls.Add(btnScan, 3, 0);
        topPanel.Controls.Add(btnCancel, 4, 0);
        topPanel.Controls.Add(progressBar, 0, 1);
        topPanel.Controls.Add(lblProgress, 3, 1);
        topPanel.Dock = DockStyle.Top;
        topPanel.Location = new Point(0, 0);
        topPanel.Name = "topPanel";
        topPanel.Padding = new Padding(8, 6, 8, 4);
        topPanel.RowCount = 2;
        topPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        topPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        topPanel.Size = new Size(1280, 68);
        topPanel.TabIndex = 0;
        // 
        // lblFolder
        // 
        lblFolder.Anchor = AnchorStyles.Left;
        lblFolder.AutoSize = true;
        lblFolder.Location = new Point(11, 14);
        lblFolder.Name = "lblFolder";
        lblFolder.Size = new Size(73, 15);
        lblFolder.TabIndex = 0;
        lblFolder.Text = "対象フォルダ:";
        // 
        // txtFolder
        // 
        txtFolder.AllowDrop = true;
        txtFolder.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        txtFolder.Location = new Point(90, 10);
        txtFolder.Name = "txtFolder";
        txtFolder.PlaceholderText = "対象フォルダを指定するか、ここにドラッグ＆ドロップしてください...";
        txtFolder.Size = new Size(906, 23);
        txtFolder.TabIndex = 1;
        txtFolder.DragDrop += OnDragDropFolder;
        txtFolder.DragEnter += OnDragEnterFolder;
        // 
        // btnBrowse
        // 
        btnBrowse.Anchor = AnchorStyles.Left;
        btnBrowse.AutoSize = true;
        btnBrowse.Location = new Point(1002, 9);
        btnBrowse.MinimumSize = new Size(76, 26);
        btnBrowse.Name = "btnBrowse";
        btnBrowse.Size = new Size(76, 26);
        btnBrowse.TabIndex = 2;
        btnBrowse.Text = "参照...";
        btnBrowse.UseVisualStyleBackColor = true;
        btnBrowse.Click += btnBrowse_Click;
        // 
        // btnScan
        // 
        btnScan.Anchor = AnchorStyles.Left;
        btnScan.AutoSize = true;
        btnScan.BackColor = Color.FromArgb(25, 118, 210);
        btnScan.FlatAppearance.BorderSize = 0;
        btnScan.FlatStyle = FlatStyle.Flat;
        btnScan.ForeColor = Color.White;
        btnScan.Location = new Point(1084, 9);
        btnScan.MinimumSize = new Size(92, 26);
        btnScan.Name = "btnScan";
        btnScan.Size = new Size(92, 26);
        btnScan.TabIndex = 3;
        btnScan.Text = "解析開始";
        btnScan.UseVisualStyleBackColor = false;
        btnScan.Click += btnScan_Click;
        // 
        // btnCancel
        // 
        btnCancel.Anchor = AnchorStyles.Left;
        btnCancel.AutoSize = true;
        btnCancel.Enabled = false;
        btnCancel.Location = new Point(1182, 9);
        btnCancel.MinimumSize = new Size(84, 26);
        btnCancel.Name = "btnCancel";
        btnCancel.Size = new Size(84, 26);
        btnCancel.TabIndex = 4;
        btnCancel.Text = "キャンセル";
        btnCancel.UseVisualStyleBackColor = true;
        btnCancel.Click += btnCancel_Click;
        // 
        // progressBar
        // 
        topPanel.SetColumnSpan(progressBar, 3);
        progressBar.Dock = DockStyle.Fill;
        progressBar.Location = new Point(11, 41);
        progressBar.Name = "progressBar";
        progressBar.Size = new Size(1067, 20);
        progressBar.Style = ProgressBarStyle.Continuous;
        progressBar.TabIndex = 5;
        // 
        // lblProgress
        // 
        lblProgress.Anchor = AnchorStyles.Left;
        lblProgress.AutoSize = true;
        topPanel.SetColumnSpan(lblProgress, 2);
        lblProgress.ForeColor = Color.DimGray;
        lblProgress.Location = new Point(1084, 43);
        lblProgress.Name = "lblProgress";
        lblProgress.Size = new Size(43, 15);
        lblProgress.TabIndex = 6;
        lblProgress.Text = "待機中";
        // 
        // summaryStrip
        // 
        summaryStrip.BackColor = Color.FromArgb(245, 247, 250);
        summaryStrip.BorderStyle = BorderStyle.FixedSingle;
        summaryStrip.Dock = DockStyle.Top;
        summaryStrip.Location = new Point(0, 68);
        summaryStrip.Name = "summaryStrip";
        summaryStrip.Size = new Size(1280, 36);
        summaryStrip.TabIndex = 1;
        summaryStrip.FailedLinkClicked += summaryStrip_FailedLinkClicked;
        // 
        // mainSplit
        // 
        mainSplit.Dock = DockStyle.Fill;
        mainSplit.Location = new Point(0, 104);
        mainSplit.Name = "mainSplit";
        // 
        // mainSplit.Panel1
        // 
        mainSplit.Panel1.Controls.Add(optionsPanel);
        mainSplit.Panel1MinSize = 260;
        // 
        // mainSplit.Panel2
        // 
        mainSplit.Panel2.Controls.Add(rightSplit);
        mainSplit.Panel2MinSize = 500;
        mainSplit.Size = new Size(1280, 716);
        mainSplit.SplitterDistance = 320;
        mainSplit.TabIndex = 2;
        // 
        // optionsPanel
        // 
        optionsPanel.Dock = DockStyle.Fill;
        optionsPanel.Location = new Point(0, 0);
        optionsPanel.Name = "optionsPanel";
        optionsPanel.Size = new Size(320, 716);
        optionsPanel.TabIndex = 0;
        optionsPanel.DisplaySettingsChanged += optionsPanel_DisplaySettingsChanged;
        optionsPanel.ExportConfigRequested += optionsPanel_ExportConfigRequested;
        optionsPanel.ImportConfigRequested += optionsPanel_ImportConfigRequested;
        optionsPanel.SettingsChanged += optionsPanel_SettingsChanged;
        // 
        // rightSplit
        // 
        rightSplit.Dock = DockStyle.Fill;
        rightSplit.Location = new Point(0, 0);
        rightSplit.Name = "rightSplit";
        rightSplit.Orientation = Orientation.Horizontal;
        // 
        // rightSplit.Panel1
        // 
        rightSplit.Panel1.Controls.Add(grid);
        rightSplit.Panel1.Controls.Add(gridToolbar);
        rightSplit.Panel1MinSize = 180;
        // 
        // rightSplit.Panel2
        // 
        rightSplit.Panel2.Controls.Add(previewList);
        rightSplit.Panel2.Controls.Add(previewHeader);
        rightSplit.Panel2MinSize = 180;
        rightSplit.Size = new Size(956, 716);
        rightSplit.SplitterDistance = 360;
        rightSplit.TabIndex = 0;
        // 
        // grid
        // 
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        grid.BackgroundColor = Color.White;
        grid.BorderStyle = BorderStyle.FixedSingle;
        grid.Columns.AddRange(new DataGridViewColumn[] { colFolderPath, colFileName, colTotalLines, colEffectiveLines, colEffectiveRatioPercent, colEncoding });
        grid.Dock = DockStyle.Fill;
        grid.Location = new Point(0, 36);
        grid.MultiSelect = false;
        grid.Name = "grid";
        grid.ReadOnly = true;
        grid.RowHeadersVisible = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.Size = new Size(956, 324);
        grid.TabIndex = 0;
        grid.SelectionChanged += grid_SelectionChanged;
        // 
        // colFolderPath
        // 
        colFolderPath.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        colFolderPath.DataPropertyName = "FolderPath";
        colFolderPath.HeaderText = "フォルダパス";
        colFolderPath.MinimumWidth = 140;
        colFolderPath.Name = "colFolderPath";
        colFolderPath.ReadOnly = true;
        // 
        // colFileName
        // 
        colFileName.DataPropertyName = "FileName";
        colFileName.HeaderText = "ファイル名";
        colFileName.Name = "colFileName";
        colFileName.ReadOnly = true;
        colFileName.Width = 200;
        // 
        // colTotalLines
        // 
        colTotalLines.DataPropertyName = "TotalLines";
        dataGridViewCellStyle1.Alignment = DataGridViewContentAlignment.MiddleRight;
        dataGridViewCellStyle1.Format = "N0";
        colTotalLines.DefaultCellStyle = dataGridViewCellStyle1;
        colTotalLines.HeaderText = "全体行数";
        colTotalLines.Name = "colTotalLines";
        colTotalLines.ReadOnly = true;
        colTotalLines.Width = 88;
        // 
        // colEffectiveLines
        // 
        colEffectiveLines.DataPropertyName = "EffectiveLines";
        dataGridViewCellStyle2.Alignment = DataGridViewContentAlignment.MiddleRight;
        dataGridViewCellStyle2.Font = new Font("Yu Gothic UI", 9F, FontStyle.Bold, GraphicsUnit.Point);
        dataGridViewCellStyle2.Format = "N0";
        colEffectiveLines.DefaultCellStyle = dataGridViewCellStyle2;
        colEffectiveLines.HeaderText = "実質行数";
        colEffectiveLines.Name = "colEffectiveLines";
        colEffectiveLines.ReadOnly = true;
        colEffectiveLines.Width = 88;
        // 
        // colEffectiveRatioPercent
        // 
        colEffectiveRatioPercent.DataPropertyName = "EffectiveRatioPercent";
        dataGridViewCellStyle3.Alignment = DataGridViewContentAlignment.MiddleRight;
        dataGridViewCellStyle3.Format = "F1";
        colEffectiveRatioPercent.DefaultCellStyle = dataGridViewCellStyle3;
        colEffectiveRatioPercent.HeaderText = "実質率(%)";
        colEffectiveRatioPercent.Name = "colEffectiveRatioPercent";
        colEffectiveRatioPercent.ReadOnly = true;
        colEffectiveRatioPercent.Width = 82;
        // 
        // colEncoding
        // 
        colEncoding.DataPropertyName = "DetectedEncoding";
        colEncoding.HeaderText = "文字コード";
        colEncoding.Name = "colEncoding";
        colEncoding.ReadOnly = true;
        colEncoding.Width = 96;
        // 
        // gridToolbar
        // 
        gridToolbar.AutoSize = true;
        gridToolbar.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        gridToolbar.Controls.Add(lblSearch);
        gridToolbar.Controls.Add(txtSearch);
        gridToolbar.Controls.Add(btnCopy);
        gridToolbar.Controls.Add(btnSave);
        gridToolbar.Dock = DockStyle.Top;
        gridToolbar.Location = new Point(0, 0);
        gridToolbar.Name = "gridToolbar";
        gridToolbar.Padding = new Padding(6, 5, 6, 4);
        gridToolbar.Size = new Size(956, 36);
        gridToolbar.TabIndex = 1;
        gridToolbar.WrapContents = false;
        // 
        // lblSearch
        // 
        lblSearch.AutoSize = true;
        lblSearch.Location = new Point(6, 10);
        lblSearch.Margin = new Padding(0, 5, 4, 0);
        lblSearch.Name = "lblSearch";
        lblSearch.Size = new Size(51, 15);
        lblSearch.TabIndex = 0;
        lblSearch.Text = "絞り込み:";
        // 
        // txtSearch
        // 
        txtSearch.Location = new Point(64, 8);
        txtSearch.Name = "txtSearch";
        txtSearch.PlaceholderText = "フォルダ / ファイル名で絞り込み...";
        txtSearch.Size = new Size(240, 23);
        txtSearch.TabIndex = 1;
        txtSearch.TextChanged += txtSearch_TextChanged;
        // 
        // btnCopy
        // 
        btnCopy.AutoSize = true;
        btnCopy.Enabled = false;
        btnCopy.Location = new Point(310, 8);
        btnCopy.Name = "btnCopy";
        btnCopy.Size = new Size(98, 25);
        btnCopy.TabIndex = 2;
        btnCopy.Text = "TSV/CSVコピー";
        btnCopy.UseVisualStyleBackColor = true;
        btnCopy.Click += btnCopy_Click;
        // 
        // btnSave
        // 
        btnSave.AutoSize = true;
        btnSave.Enabled = false;
        btnSave.Location = new Point(414, 8);
        btnSave.Name = "btnSave";
        btnSave.Size = new Size(88, 25);
        btnSave.TabIndex = 3;
        btnSave.Text = "ファイル保存...";
        btnSave.UseVisualStyleBackColor = true;
        btnSave.Click += btnSave_Click;
        // 
        // previewList
        // 
        previewList.Dock = DockStyle.Fill;
        previewList.FullRowSelect = true;
        previewList.GridLines = false;
        previewList.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        previewList.HideSelection = false;
        previewList.Location = new Point(0, 54);
        previewList.Name = "previewList";
        previewList.OwnerDraw = true;
        previewList.Size = new Size(956, 298);
        previewList.TabIndex = 0;
        previewList.UseCompatibleStateImageBehavior = false;
        previewList.View = View.Details;
        previewList.VirtualMode = true;
        previewList.SelectedLineChanged += previewList_SelectedLineChanged;
        previewList.ZoomResetRequested += previewList_ZoomResetRequested;
        previewList.ZoomStepsRequested += previewList_ZoomStepsRequested;
        // 
        // previewHeader
        // 
        previewHeader.AutoSize = true;
        previewHeader.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        previewHeader.BackColor = Color.FromArgb(248, 249, 252);
        previewHeader.ColumnCount = 2;
        previewHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        previewHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        previewHeader.Controls.Add(lblPreviewFile, 0, 0);
        previewHeader.Controls.Add(previewFilterFlow, 1, 0);
        previewHeader.Controls.Add(lblMatchedRules, 0, 1);
        previewHeader.Dock = DockStyle.Top;
        previewHeader.Location = new Point(0, 0);
        previewHeader.Name = "previewHeader";
        previewHeader.Padding = new Padding(6, 4, 6, 2);
        previewHeader.RowCount = 2;
        previewHeader.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        previewHeader.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        previewHeader.Size = new Size(956, 54);
        previewHeader.TabIndex = 1;
        // 
        // lblPreviewFile
        // 
        lblPreviewFile.Anchor = AnchorStyles.Left;
        lblPreviewFile.AutoSize = true;
        lblPreviewFile.Font = new Font("Yu Gothic UI", 9F, FontStyle.Bold, GraphicsUnit.Point);
        lblPreviewFile.Location = new Point(9, 9);
        lblPreviewFile.Name = "lblPreviewFile";
        lblPreviewFile.Size = new Size(256, 15);
        lblPreviewFile.TabIndex = 0;
        lblPreviewFile.Text = "プレビュー: 一覧からファイルを選択してください";
        // 
        // previewFilterFlow
        // 
        previewFilterFlow.AutoSize = true;
        previewFilterFlow.Controls.Add(rbPreviewAll);
        previewFilterFlow.Controls.Add(rbPreviewCounted);
        previewFilterFlow.Controls.Add(rbPreviewExcluded);
        previewFilterFlow.Location = new Point(700, 4);
        previewFilterFlow.Margin = new Padding(0);
        previewFilterFlow.Name = "previewFilterFlow";
        previewFilterFlow.Size = new Size(250, 25);
        previewFilterFlow.TabIndex = 1;
        previewFilterFlow.WrapContents = false;
        // 
        // rbPreviewAll
        // 
        rbPreviewAll.AutoSize = true;
        rbPreviewAll.Checked = true;
        rbPreviewAll.Location = new Point(3, 3);
        rbPreviewAll.Name = "rbPreviewAll";
        rbPreviewAll.Size = new Size(57, 19);
        rbPreviewAll.TabIndex = 0;
        rbPreviewAll.TabStop = true;
        rbPreviewAll.Text = "すべて";
        rbPreviewAll.UseVisualStyleBackColor = true;
        rbPreviewAll.CheckedChanged += rbPreviewFilter_CheckedChanged;
        // 
        // rbPreviewCounted
        // 
        rbPreviewCounted.AutoSize = true;
        rbPreviewCounted.Location = new Point(66, 3);
        rbPreviewCounted.Name = "rbPreviewCounted";
        rbPreviewCounted.Size = new Size(88, 19);
        rbPreviewCounted.TabIndex = 1;
        rbPreviewCounted.Text = "ロジックのみ";
        rbPreviewCounted.UseVisualStyleBackColor = true;
        rbPreviewCounted.CheckedChanged += rbPreviewFilter_CheckedChanged;
        // 
        // rbPreviewExcluded
        // 
        rbPreviewExcluded.AutoSize = true;
        rbPreviewExcluded.Location = new Point(160, 3);
        rbPreviewExcluded.Name = "rbPreviewExcluded";
        rbPreviewExcluded.Size = new Size(73, 19);
        rbPreviewExcluded.TabIndex = 2;
        rbPreviewExcluded.Text = "除外のみ";
        rbPreviewExcluded.UseVisualStyleBackColor = true;
        rbPreviewExcluded.CheckedChanged += rbPreviewFilter_CheckedChanged;
        // 
        // lblMatchedRules
        // 
        lblMatchedRules.Anchor = AnchorStyles.Left;
        previewHeader.SetColumnSpan(lblMatchedRules, 2);
        lblMatchedRules.AutoSize = true;
        lblMatchedRules.ForeColor = Color.DimGray;
        lblMatchedRules.Location = new Point(9, 33);
        lblMatchedRules.Name = "lblMatchedRules";
        lblMatchedRules.Size = new Size(0, 15);
        lblMatchedRules.TabIndex = 2;
        // 
        // MainForm
        // 
        AllowDrop = true;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1280, 820);
        Controls.Add(mainSplit);
        Controls.Add(summaryStrip);
        Controls.Add(topPanel);
        Font = new Font("Yu Gothic UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
        MinimumSize = new Size(960, 620);
        Name = "MainForm";
        StartPosition = FormStartPosition.CenterScreen;
        Text = "EffectiveLocCounter - 実質的C#コード行数計測 (.NET 10)";
        FormClosing += MainForm_FormClosing;
        Shown += MainForm_Shown;
        Disposed += MainForm_Disposed;
        DragDrop += OnDragDropFolder;
        DragEnter += OnDragEnterFolder;
        topPanel.ResumeLayout(false);
        topPanel.PerformLayout();
        mainSplit.Panel1.ResumeLayout(false);
        mainSplit.Panel2.ResumeLayout(false);
        ((System.ComponentModel.ISupportInitialize)mainSplit).EndInit();
        mainSplit.ResumeLayout(false);
        rightSplit.Panel1.ResumeLayout(false);
        rightSplit.Panel2.ResumeLayout(false);
        ((System.ComponentModel.ISupportInitialize)rightSplit).EndInit();
        rightSplit.ResumeLayout(false);
        ((System.ComponentModel.ISupportInitialize)grid).EndInit();
        gridToolbar.ResumeLayout(false);
        gridToolbar.PerformLayout();
        previewHeader.ResumeLayout(false);
        previewHeader.PerformLayout();
        previewFilterFlow.ResumeLayout(false);
        previewFilterFlow.PerformLayout();
        ResumeLayout(false);
    }

    #endregion

    private TableLayoutPanel topPanel = null!;
    private Label lblFolder = null!;
    private TextBox txtFolder = null!;
    private Button btnBrowse = null!;
    private Button btnScan = null!;
    private Button btnCancel = null!;
    private ProgressBar progressBar = null!;
    private Label lblProgress = null!;
    private Controls.SummaryStripPanel summaryStrip = null!;
    private SplitContainer mainSplit = null!;
    private Controls.RuleOptionsPanel optionsPanel = null!;
    private SplitContainer rightSplit = null!;
    private FlowLayoutPanel gridToolbar = null!;
    private Label lblSearch = null!;
    private TextBox txtSearch = null!;
    private Button btnCopy = null!;
    private Button btnSave = null!;
    private Controls.DoubleBufferedDataGridView grid = null!;
    private DataGridViewTextBoxColumn colFolderPath = null!;
    private DataGridViewTextBoxColumn colFileName = null!;
    private DataGridViewTextBoxColumn colTotalLines = null!;
    private DataGridViewTextBoxColumn colEffectiveLines = null!;
    private DataGridViewTextBoxColumn colEffectiveRatioPercent = null!;
    private DataGridViewTextBoxColumn colEncoding = null!;
    private TableLayoutPanel previewHeader = null!;
    private Label lblPreviewFile = null!;
    private FlowLayoutPanel previewFilterFlow = null!;
    private RadioButton rbPreviewAll = null!;
    private RadioButton rbPreviewCounted = null!;
    private RadioButton rbPreviewExcluded = null!;
    private Label lblMatchedRules = null!;
    private Controls.LinePreviewListView previewList = null!;
}
