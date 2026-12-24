namespace SkyRoof
{
  partial class TelemetryPanel
  {
    /// <summary>
    /// Required designer variable.
    /// </summary>
    private System.ComponentModel.IContainer components = null;

    /// <summary>
    /// Clean up any resources being used.
    /// </summary>
    /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
    protected override void Dispose(bool disposing)
    {
      if (disposing && (components != null))
      {
        components.Dispose();
      }
      base.Dispose(disposing);
    }

    #region Windows Form Designer generated code

    /// <summary>
    /// Required method for Designer support - do not modify
    /// the contents of this method with the code editor.
    /// </summary>
    private void InitializeComponent()
    {
      components = new System.ComponentModel.Container();
      SatNameLabel = new Label();
      toolTip1 = new VE3NEA.ToolTipEx(components);
      SettingsButton = new Button();
      StatusLabel = new Label();
      treeView1 = new TreeView();
      FilterPanel = new Panel();
      FilterBox = new VE3NEA.TextBoxEx();
      ExpandAllBtn = new Button();
      CollapseAllBtn = new Button();
      FilterSearchBtn = new Button();
      FilterClearBtn = new Button();
      SkyHeatBtn = new Button();
      ViewPanel = new Panel();
      ViewRowPanel = new Panel();
      ViewModeCombo = new ComboBox();
      ViewSatCombo = new ComboBox();
      ViewAgeCombo = new ComboBox();
      MenuStrip = new ContextMenuStrip(components);
      richTextBox1 = new RichTextBox();
      splitContainer1 = new SplitContainer();
      ImageSplitContainer = new SplitContainer();
      ImageBox = new PictureBox();
      ImageMenu = new ContextMenuStrip(components);
      SaveImageMNU = new ToolStripMenuItem();
      CopyImageMNU = new ToolStripMenuItem();
      OpenImageMNU = new ToolStripMenuItem();
      ImageMenuSeparator = new ToolStripSeparator();
      CombineImageMNU = new ToolStripMenuItem();
      RepairImageMNU = new ToolStripMenuItem();
      DenoiseImageMNU = new ToolStripMenuItem();
      VoiceMenu = new ContextMenuStrip(components);
      PlayVoiceMNU = new ToolStripMenuItem();
      SaveVoiceMNU = new ToolStripMenuItem();
      OpenVoiceMNU = new ToolStripMenuItem();
      DeleteMNU = new ToolStripMenuItem();
      DeleteImageMNU = new ToolStripMenuItem();
      DeleteVoiceMNU = new ToolStripMenuItem();
      MenuStrip.SuspendLayout();
      ((System.ComponentModel.ISupportInitialize)splitContainer1).BeginInit();
      splitContainer1.Panel1.SuspendLayout();
      splitContainer1.Panel2.SuspendLayout();
      splitContainer1.SuspendLayout();
      FilterPanel.SuspendLayout();
      ViewPanel.SuspendLayout();
      ViewRowPanel.SuspendLayout();
      ((System.ComponentModel.ISupportInitialize)ImageSplitContainer).BeginInit();
      ImageSplitContainer.Panel1.SuspendLayout();
      ImageSplitContainer.SuspendLayout();
      ((System.ComponentModel.ISupportInitialize)ImageBox).BeginInit();
      ImageMenu.SuspendLayout();
      VoiceMenu.SuspendLayout();
      SuspendLayout();
      // 
      // SatNameLabel
      // 
      SatNameLabel.Dock = DockStyle.Top;
      SatNameLabel.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
      SatNameLabel.Location = new Point(0, 0);
      SatNameLabel.Name = "SatNameLabel";
      SatNameLabel.Size = new Size(669, 23);
      SatNameLabel.TabIndex = 1;
      SatNameLabel.Text = "___";
      SatNameLabel.TextAlign = ContentAlignment.MiddleCenter;
      // 
      // SettingsButton
      // 
      SettingsButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
      SettingsButton.BackColor = SystemColors.ButtonFace;
      SettingsButton.Cursor = Cursors.Hand;
      SettingsButton.Image = Properties.Resources.gear_1_;
      SettingsButton.Location = new Point(637, 0);
      SettingsButton.Name = "SettingsButton";
      SettingsButton.Size = new Size(32, 32);
      SettingsButton.TabIndex = 0;
      toolTip1.SetToolTip(SettingsButton, "Signal Parameters");
      SettingsButton.UseVisualStyleBackColor = false;
      SettingsButton.Click += SettingsButton_Click;
      // 
      // StatusLabel
      // 
      StatusLabel.Dock = DockStyle.Top;
      StatusLabel.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
      StatusLabel.Location = new Point(0, 23);
      StatusLabel.Name = "StatusLabel";
      StatusLabel.Size = new Size(669, 23);
      StatusLabel.TabIndex = 2;
      StatusLabel.Text = "___";
      StatusLabel.TextAlign = ContentAlignment.MiddleCenter;
      // 
      // treeView1
      // 
      treeView1.ContextMenuStrip = MenuStrip;
      treeView1.Dock = DockStyle.Fill;
      treeView1.FullRowSelect = true;
      treeView1.HideSelection = false;
      treeView1.Location = new Point(0, 27);
      treeView1.Name = "treeView1";
      treeView1.ShowNodeToolTips = true;
      treeView1.Size = new Size(247, 499);
      treeView1.TabIndex = 3;
      treeView1.AfterSelect += treeView1_AfterSelect;
      treeView1.BeforeExpand += treeView1_BeforeExpand;
      treeView1.MouseDown += treeView1_MouseDown;
      // 
      // FilterPanel
      // 
      FilterPanel.Controls.Add(FilterBox);
      FilterPanel.Controls.Add(FilterClearBtn);
      FilterPanel.Controls.Add(FilterSearchBtn);
      FilterPanel.Controls.Add(ExpandAllBtn);
      FilterPanel.Controls.Add(CollapseAllBtn);
      FilterPanel.Controls.Add(SkyHeatBtn);
      FilterPanel.Dock = DockStyle.Top;
      FilterPanel.Location = new Point(0, 0);
      FilterPanel.Name = "FilterPanel";
      FilterPanel.Padding = new Padding(2, 2, 2, 2);
      FilterPanel.Size = new Size(247, 27);
      FilterPanel.TabIndex = 6;
      // 
      // FilterBox
      // 
      FilterBox.Dock = DockStyle.Fill;
      FilterBox.Location = new Point(2, 2);
      FilterBox.Name = "FilterBox";
      FilterBox.PlaceholderText = "Filter";
      FilterBox.Size = new Size(195, 23);
      FilterBox.TabIndex = 0;
      FilterBox.TextChanged += FilterBox_TextChanged;
      FilterBox.KeyDown += FilterBox_KeyDown;
      // 
      // ExpandAllBtn
      // 
      ExpandAllBtn.Dock = DockStyle.Right;
      ExpandAllBtn.Location = new Point(197, 2);
      ExpandAllBtn.Name = "ExpandAllBtn";
      ExpandAllBtn.Size = new Size(24, 23);
      ExpandAllBtn.TabIndex = 2;
      ExpandAllBtn.Text = "↓";
      ExpandAllBtn.UseVisualStyleBackColor = true;
      toolTip1.SetToolTip(ExpandAllBtn, "Expand all passes");
      ExpandAllBtn.Click += ExpandAllBtn_Click;
      // 
      // CollapseAllBtn
      // 
      CollapseAllBtn.Dock = DockStyle.Right;
      CollapseAllBtn.Location = new Point(221, 2);
      CollapseAllBtn.Name = "CollapseAllBtn";
      CollapseAllBtn.Size = new Size(24, 23);
      CollapseAllBtn.TabIndex = 3;
      CollapseAllBtn.Text = "↑";
      CollapseAllBtn.UseVisualStyleBackColor = true;
      toolTip1.SetToolTip(CollapseAllBtn, "Collapse all passes");
      CollapseAllBtn.Click += CollapseAllBtn_Click;
      // 
      // SkyHeatBtn
      // 
      SkyHeatBtn.Dock = DockStyle.Right;
      SkyHeatBtn.Location = new Point(245, 2);
      SkyHeatBtn.Name = "SkyHeatBtn";
      SkyHeatBtn.Size = new Size(24, 23);
      SkyHeatBtn.TabIndex = 5;
      SkyHeatBtn.UseVisualStyleBackColor = true;
      toolTip1.SetToolTip(SkyHeatBtn, "Sky map of received packets");
      SkyHeatBtn.Click += SkyHeatBtn_Click;
      // 
      // FilterClearBtn
      // 
      FilterClearBtn.Dock = DockStyle.Right;
      FilterClearBtn.Enabled = false;
      FilterClearBtn.Font = new Font("Wingdings 2", 9F, FontStyle.Regular, GraphicsUnit.Point, 2);
      FilterClearBtn.ForeColor = SystemColors.ControlDarkDark;
      FilterClearBtn.Location = new Point(149, 2);
      FilterClearBtn.Name = "FilterClearBtn";
      FilterClearBtn.Size = new Size(24, 23);
      FilterClearBtn.TabIndex = 1;
      FilterClearBtn.Text = "Ò";
      FilterClearBtn.UseVisualStyleBackColor = true;
      toolTip1.SetToolTip(FilterClearBtn, "Clear filter");
      FilterClearBtn.Click += FilterClearBtn_Click;
      // 
      // FilterSearchBtn
      // 
      FilterSearchBtn.Dock = DockStyle.Right;
      FilterSearchBtn.Location = new Point(173, 2);
      FilterSearchBtn.Name = "FilterSearchBtn";
      FilterSearchBtn.Size = new Size(24, 23);
      FilterSearchBtn.TabIndex = 4;
      FilterSearchBtn.UseVisualStyleBackColor = true;
      toolTip1.SetToolTip(FilterSearchBtn, "Search");
      FilterSearchBtn.Click += FilterSearchBtn_Click;
      // 
      // ViewPanel
      // 
      ViewPanel.Controls.Add(ViewSatCombo);
      ViewPanel.Controls.Add(ViewRowPanel);
      ViewPanel.Dock = DockStyle.Top;
      ViewPanel.Location = new Point(0, 27);
      ViewPanel.Name = "ViewPanel";
      ViewPanel.Padding = new Padding(2, 2, 2, 2);
      ViewPanel.Size = new Size(247, 54);
      ViewPanel.TabIndex = 7;
      // 
      // ViewRowPanel
      // 
      ViewRowPanel.Controls.Add(ViewAgeCombo);
      ViewRowPanel.Controls.Add(ViewModeCombo);
      ViewRowPanel.Dock = DockStyle.Top;
      ViewRowPanel.Location = new Point(2, 2);
      ViewRowPanel.Name = "ViewRowPanel";
      ViewRowPanel.Size = new Size(243, 25);
      ViewRowPanel.TabIndex = 0;
      // 
      // ViewModeCombo
      // 
      ViewModeCombo.Dock = DockStyle.Fill;
      ViewModeCombo.DropDownStyle = ComboBoxStyle.DropDownList;
      ViewModeCombo.Location = new Point(0, 0);
      ViewModeCombo.Name = "ViewModeCombo";
      ViewModeCombo.Size = new Size(163, 23);
      ViewModeCombo.TabIndex = 0;
      toolTip1.SetToolTip(ViewModeCombo, "View by date or by satellite");
      ViewModeCombo.SelectedIndexChanged += ViewModeCombo_SelectedIndexChanged;
      // 
      // ViewAgeCombo
      // 
      ViewAgeCombo.Dock = DockStyle.Right;
      ViewAgeCombo.DropDownStyle = ComboBoxStyle.DropDownList;
      ViewAgeCombo.Location = new Point(163, 0);
      ViewAgeCombo.Name = "ViewAgeCombo";
      ViewAgeCombo.Size = new Size(80, 23);
      ViewAgeCombo.TabIndex = 2;
      toolTip1.SetToolTip(ViewAgeCombo, "Hide entries older than this");
      ViewAgeCombo.SelectedIndexChanged += ViewAgeCombo_SelectedIndexChanged;
      // 
      // ViewSatCombo
      // 
      ViewSatCombo.Dock = DockStyle.Fill;
      ViewSatCombo.DropDownStyle = ComboBoxStyle.DropDownList;
      ViewSatCombo.Enabled = false;
      ViewSatCombo.Location = new Point(2, 27);
      ViewSatCombo.Name = "ViewSatCombo";
      ViewSatCombo.Size = new Size(243, 23);
      ViewSatCombo.TabIndex = 1;
      toolTip1.SetToolTip(ViewSatCombo, "Satellite to show");
      ViewSatCombo.SelectedIndexChanged += ViewSatCombo_SelectedIndexChanged;
      // 
      // MenuStrip
      // 
      MenuStrip.Items.AddRange(new ToolStripItem[] { DeleteMNU });
      MenuStrip.Name = "MenuStrip";
      MenuStrip.Size = new Size(181, 26);
      MenuStrip.Opening += MenuStrip_Opening;
      // 
      // DeleteMNU
      // 
      DeleteMNU.Name = "DeleteMNU";
      DeleteMNU.Size = new Size(180, 22);
      DeleteMNU.Text = "Delete";
      DeleteMNU.Click += DeleteMNU_Click;
      // 
      // richTextBox1
      // 
      richTextBox1.BackColor = SystemColors.Window;
      richTextBox1.Dock = DockStyle.Fill;
      richTextBox1.Font = new Font("Courier New", 11.25F, FontStyle.Regular, GraphicsUnit.Point, 0);
      richTextBox1.Location = new Point(0, 0);
      richTextBox1.Name = "richTextBox1";
      richTextBox1.ReadOnly = true;
      richTextBox1.Size = new Size(418, 526);
      richTextBox1.TabIndex = 4;
      richTextBox1.Text = "";
      // 
      // splitContainer1
      // 
      splitContainer1.Dock = DockStyle.Fill;
      splitContainer1.FixedPanel = FixedPanel.Panel1;
      splitContainer1.Location = new Point(0, 46);
      splitContainer1.Name = "splitContainer1";
      // 
      // splitContainer1.Panel1
      // 
      splitContainer1.Panel1.Controls.Add(treeView1);
      splitContainer1.Panel1.Controls.Add(ViewPanel);
      splitContainer1.Panel1.Controls.Add(FilterPanel);
      // 
      // splitContainer1.Panel2
      // 
      splitContainer1.Panel2.Controls.Add(ImageSplitContainer);
      splitContainer1.Panel2.Controls.Add(richTextBox1);
      splitContainer1.Size = new Size(669, 526);
      splitContainer1.SplitterDistance = 247;
      splitContainer1.TabIndex = 5;
      // 
      // ImageSplitContainer
      // 
      ImageSplitContainer.Dock = DockStyle.Fill;
      ImageSplitContainer.FixedPanel = FixedPanel.Panel2;
      ImageSplitContainer.Location = new Point(0, 0);
      ImageSplitContainer.Name = "ImageSplitContainer";
      ImageSplitContainer.Orientation = Orientation.Horizontal;
      // 
      // ImageSplitContainer.Panel1
      // 
      ImageSplitContainer.Panel1.Controls.Add(ImageBox);
      ImageSplitContainer.Size = new Size(418, 526);
      ImageSplitContainer.SplitterDistance = 416;
      ImageSplitContainer.TabIndex = 6;
      ImageSplitContainer.Visible = false;
      ImageSplitContainer.SplitterMoved += ImageSplitContainer_SplitterMoved;
      // 
      // ImageBox
      // 
      ImageBox.BackColor = SystemColors.ControlDarkDark;
      ImageBox.ContextMenuStrip = ImageMenu;
      ImageBox.Dock = DockStyle.Fill;
      ImageBox.Location = new Point(0, 0);
      ImageBox.Name = "ImageBox";
      ImageBox.Size = new Size(418, 416);
      ImageBox.SizeMode = PictureBoxSizeMode.Zoom;
      ImageBox.TabIndex = 0;
      ImageBox.TabStop = false;
      // 
      // ImageMenu
      // 
      ImageMenu.Items.AddRange(new ToolStripItem[] { SaveImageMNU, CopyImageMNU, OpenImageMNU, ImageMenuSeparator, CombineImageMNU, RepairImageMNU, DenoiseImageMNU, DeleteImageMNU });
      ImageMenu.Name = "ImageMenu";
      ImageMenu.Size = new Size(155, 114);
      ImageMenu.Opening += ImageMenu_Opening;
      // 
      // SaveImageMNU
      // 
      SaveImageMNU.Name = "SaveImageMNU";
      SaveImageMNU.Size = new Size(154, 22);
      SaveImageMNU.Text = "Save As...";
      SaveImageMNU.Click += SaveImageMNU_Click;
      // 
      // CopyImageMNU
      // 
      CopyImageMNU.Name = "CopyImageMNU";
      CopyImageMNU.Size = new Size(154, 22);
      CopyImageMNU.Text = "Copy";
      CopyImageMNU.Click += CopyImageMNU_Click;
      // 
      // OpenImageMNU
      // 
      OpenImageMNU.Name = "OpenImageMNU";
      OpenImageMNU.Size = new Size(154, 22);
      OpenImageMNU.Text = "Open in Viewer";
      OpenImageMNU.Click += OpenImageMNU_Click;
      //
      // ImageMenuSeparator
      //
      ImageMenuSeparator.Name = "ImageMenuSeparator";
      ImageMenuSeparator.Size = new Size(151, 6);
      //
      // CombineImageMNU
      //
      CombineImageMNU.CheckOnClick = false;
      CombineImageMNU.Name = "CombineImageMNU";
      CombineImageMNU.Size = new Size(154, 22);
      CombineImageMNU.Text = "Combine with Previous Passes";
      CombineImageMNU.Click += CombineImageMNU_Click;
      //
      // RepairImageMNU
      //
      RepairImageMNU.CheckOnClick = false;
      RepairImageMNU.Name = "RepairImageMNU";
      RepairImageMNU.Size = new Size(154, 22);
      RepairImageMNU.Text = "Repair Damaged Image";
      RepairImageMNU.Click += RepairImageMNU_Click;
      //
      // DenoiseImageMNU
      //
      DenoiseImageMNU.Name = "DenoiseImageMNU";
      DenoiseImageMNU.Size = new Size(154, 22);
      DenoiseImageMNU.Text = "Denoise Image...";
      DenoiseImageMNU.Click += DenoiseImageMNU_Click;
      //
      // DeleteImageMNU
      //
      DeleteImageMNU.Name = "DeleteImageMNU";
      DeleteImageMNU.Size = new Size(154, 22);
      DeleteImageMNU.Text = "Delete";
      DeleteImageMNU.Click += DeleteMNU_Click;
      //
      // VoiceMenu
      //
      VoiceMenu.Items.AddRange(new ToolStripItem[] { PlayVoiceMNU, SaveVoiceMNU, OpenVoiceMNU, DeleteVoiceMNU });
      VoiceMenu.Name = "VoiceMenu";
      VoiceMenu.Size = new Size(155, 70);
      VoiceMenu.Opening += VoiceMenu_Opening;
      //
      // PlayVoiceMNU
      //
      PlayVoiceMNU.Name = "PlayVoiceMNU";
      PlayVoiceMNU.Size = new Size(154, 22);
      PlayVoiceMNU.Text = "Play";
      PlayVoiceMNU.Click += PlayVoiceMNU_Click;
      //
      // SaveVoiceMNU
      //
      SaveVoiceMNU.Name = "SaveVoiceMNU";
      SaveVoiceMNU.Size = new Size(154, 22);
      SaveVoiceMNU.Text = "Save As...";
      SaveVoiceMNU.Click += SaveVoiceMNU_Click;
      //
      // OpenVoiceMNU
      //
      OpenVoiceMNU.Name = "OpenVoiceMNU";
      OpenVoiceMNU.Size = new Size(154, 22);
      OpenVoiceMNU.Text = "Open in Player";
      OpenVoiceMNU.Click += OpenVoiceMNU_Click;
      //
      // DeleteVoiceMNU
      //
      DeleteVoiceMNU.Name = "DeleteVoiceMNU";
      DeleteVoiceMNU.Size = new Size(154, 22);
      DeleteVoiceMNU.Text = "Delete";
      DeleteVoiceMNU.Click += DeleteMNU_Click;
      // 
      // TelemetryPanel
      // 
      AutoScaleDimensions = new SizeF(7F, 15F);
      AutoScaleMode = AutoScaleMode.Font;
      ClientSize = new Size(669, 572);
      Controls.Add(SettingsButton);
      Controls.Add(splitContainer1);
      Controls.Add(StatusLabel);
      Controls.Add(SatNameLabel);
      Name = "TelemetryPanel";
      StartPosition = FormStartPosition.CenterParent;
      Text = "Telemetry";
      FormClosing += TelemetryPanel_FormClosing;
      Shown += TelemetryPanel_Shown;
      MenuStrip.ResumeLayout(false);
      splitContainer1.Panel1.ResumeLayout(false);
      splitContainer1.Panel2.ResumeLayout(false);
      FilterPanel.ResumeLayout(false);
      FilterPanel.PerformLayout();
      ViewRowPanel.ResumeLayout(false);
      ViewPanel.ResumeLayout(false);
      ((System.ComponentModel.ISupportInitialize)splitContainer1).EndInit();
      splitContainer1.ResumeLayout(false);
      ImageSplitContainer.Panel1.ResumeLayout(false);
      ((System.ComponentModel.ISupportInitialize)ImageSplitContainer).EndInit();
      ImageSplitContainer.ResumeLayout(false);
      ((System.ComponentModel.ISupportInitialize)ImageBox).EndInit();
      ImageMenu.ResumeLayout(false);
      VoiceMenu.ResumeLayout(false);
      ResumeLayout(false);
    }

    #endregion
    public Label SatNameLabel;
    private VE3NEA.ToolTipEx toolTip1;
    private Button SettingsButton;
    public Label StatusLabel;
    private TreeView treeView1;
    private Panel FilterPanel;
    private VE3NEA.TextBoxEx FilterBox;
    private Button ExpandAllBtn;
    private Button CollapseAllBtn;
    private Button FilterSearchBtn;
    private Button FilterClearBtn;
    private Button SkyHeatBtn;
    private Panel ViewPanel;
    private Panel ViewRowPanel;
    private ComboBox ViewModeCombo;
    private ComboBox ViewSatCombo;
    private ComboBox ViewAgeCombo;
    private RichTextBox richTextBox1;
    private SplitContainer splitContainer1;
    private ContextMenuStrip MenuStrip;
    private SplitContainer ImageSplitContainer;
    private PictureBox ImageBox;
    private ContextMenuStrip ImageMenu;
    private ToolStripMenuItem SaveImageMNU;
    private ToolStripMenuItem CopyImageMNU;
    private ToolStripMenuItem OpenImageMNU;
    private ToolStripSeparator ImageMenuSeparator;
    private ToolStripMenuItem CombineImageMNU;
    private ToolStripMenuItem RepairImageMNU;
    private ToolStripMenuItem DenoiseImageMNU;
    private ToolStripMenuItem DeleteImageMNU;
    // the voice node's own menu, attached per-node in ShowVoiceMessage rather than to the whole tree —
    // the tree's MenuStrip belongs to the pass and frame nodes
    private ContextMenuStrip VoiceMenu;
    private ToolStripMenuItem PlayVoiceMNU;
    private ToolStripMenuItem SaveVoiceMNU;
    private ToolStripMenuItem OpenVoiceMNU;
    private ToolStripMenuItem DeleteVoiceMNU;
    private ToolStripMenuItem DeleteMNU;
  }
}
