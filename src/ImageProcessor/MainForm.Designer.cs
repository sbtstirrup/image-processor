namespace ImageProcessor;

partial class MainForm
{
    private System.ComponentModel.IContainer components = null!;

    protected override void Dispose(bool disposing)
    {
        if (disposing && components != null)
        {
            components.Dispose();
        }
        base.Dispose(disposing);
    }

    #region Windows Form Designer generated code

    private void InitializeComponent()
    {
        menuStrip = new MenuStrip();
        fileMenuItem = new ToolStripMenuItem();
        openFolderMenuItem = new ToolStripMenuItem();
        exitMenuItem = new ToolStripMenuItem();
        topPanel = new TableLayoutPanel();
        folderLabel = new Label();
        folderTextBox = new TextBox();
        browseButton = new Button();
        splitContainer = new SplitContainer();
        imageListView = new ListView();
        nameColumn = new ColumnHeader();
        sizeColumn = new ColumnHeader();
        modifiedColumn = new ColumnHeader();
        previewPictureBox = new PictureBox();
        statusStrip = new StatusStrip();
        statusLabel = new ToolStripStatusLabel();
        menuStrip.SuspendLayout();
        topPanel.SuspendLayout();
        ((System.ComponentModel.ISupportInitialize)splitContainer).BeginInit();
        splitContainer.Panel1.SuspendLayout();
        splitContainer.Panel2.SuspendLayout();
        splitContainer.SuspendLayout();
        ((System.ComponentModel.ISupportInitialize)previewPictureBox).BeginInit();
        statusStrip.SuspendLayout();
        SuspendLayout();
        //
        // menuStrip
        //
        menuStrip.Items.AddRange(new ToolStripItem[] { fileMenuItem });
        menuStrip.Name = "menuStrip";
        //
        // fileMenuItem
        //
        fileMenuItem.DropDownItems.AddRange(new ToolStripItem[] { openFolderMenuItem, exitMenuItem });
        fileMenuItem.Name = "fileMenuItem";
        fileMenuItem.Text = "&File";
        //
        // openFolderMenuItem
        //
        openFolderMenuItem.Name = "openFolderMenuItem";
        openFolderMenuItem.ShortcutKeys = Keys.Control | Keys.O;
        openFolderMenuItem.Text = "&Open Folder...";
        openFolderMenuItem.Click += BrowseButton_Click;
        //
        // exitMenuItem
        //
        exitMenuItem.Name = "exitMenuItem";
        exitMenuItem.Text = "E&xit";
        exitMenuItem.Click += ExitMenuItem_Click;
        //
        // topPanel
        //
        topPanel.AutoSize = true;
        topPanel.ColumnCount = 3;
        topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        topPanel.Controls.Add(folderLabel, 0, 0);
        topPanel.Controls.Add(folderTextBox, 1, 0);
        topPanel.Controls.Add(browseButton, 2, 0);
        topPanel.Dock = DockStyle.Top;
        topPanel.Name = "topPanel";
        topPanel.Padding = new Padding(8);
        topPanel.RowCount = 1;
        topPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        //
        // folderLabel
        //
        folderLabel.Anchor = AnchorStyles.Left;
        folderLabel.AutoSize = true;
        folderLabel.Name = "folderLabel";
        folderLabel.Text = "Photo folder:";
        //
        // folderTextBox
        //
        folderTextBox.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        folderTextBox.Name = "folderTextBox";
        folderTextBox.ReadOnly = true;
        //
        // browseButton
        //
        browseButton.AutoSize = true;
        browseButton.Name = "browseButton";
        browseButton.Text = "Browse...";
        browseButton.UseVisualStyleBackColor = true;
        browseButton.Click += BrowseButton_Click;
        //
        // splitContainer
        //
        splitContainer.Dock = DockStyle.Fill;
        splitContainer.Name = "splitContainer";
        splitContainer.Panel1.Controls.Add(imageListView);
        splitContainer.Panel2.Controls.Add(previewPictureBox);
        splitContainer.SplitterDistance = 450;
        //
        // imageListView
        //
        imageListView.Columns.AddRange(new ColumnHeader[] { nameColumn, sizeColumn, modifiedColumn });
        imageListView.Dock = DockStyle.Fill;
        imageListView.FullRowSelect = true;
        imageListView.MultiSelect = false;
        imageListView.Name = "imageListView";
        imageListView.UseCompatibleStateImageBehavior = false;
        imageListView.View = View.Details;
        imageListView.SelectedIndexChanged += ImageListView_SelectedIndexChanged;
        //
        // columns
        //
        nameColumn.Text = "File";
        nameColumn.Width = 260;
        sizeColumn.Text = "Size";
        sizeColumn.TextAlign = HorizontalAlignment.Right;
        sizeColumn.Width = 80;
        modifiedColumn.Text = "Modified";
        modifiedColumn.Width = 120;
        //
        // previewPictureBox
        //
        previewPictureBox.BackColor = SystemColors.ControlDark;
        previewPictureBox.Dock = DockStyle.Fill;
        previewPictureBox.Name = "previewPictureBox";
        previewPictureBox.SizeMode = PictureBoxSizeMode.Zoom;
        previewPictureBox.TabStop = false;
        //
        // statusStrip
        //
        statusStrip.Items.AddRange(new ToolStripItem[] { statusLabel });
        statusStrip.Name = "statusStrip";
        //
        // statusLabel
        //
        statusLabel.Name = "statusLabel";
        statusLabel.Text = "Select a folder to begin.";
        //
        // MainForm
        //
        AutoScaleDimensions = new SizeF(7F, 15F);
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(1000, 650);
        Controls.Add(splitContainer);
        Controls.Add(topPanel);
        Controls.Add(statusStrip);
        Controls.Add(menuStrip);
        MainMenuStrip = menuStrip;
        MinimumSize = new Size(700, 450);
        Name = "MainForm";
        StartPosition = FormStartPosition.CenterScreen;
        Text = "Image Processor";
        menuStrip.ResumeLayout(false);
        menuStrip.PerformLayout();
        topPanel.ResumeLayout(false);
        topPanel.PerformLayout();
        splitContainer.Panel1.ResumeLayout(false);
        splitContainer.Panel2.ResumeLayout(false);
        ((System.ComponentModel.ISupportInitialize)splitContainer).EndInit();
        splitContainer.ResumeLayout(false);
        ((System.ComponentModel.ISupportInitialize)previewPictureBox).EndInit();
        statusStrip.ResumeLayout(false);
        statusStrip.PerformLayout();
        ResumeLayout(false);
        PerformLayout();
    }

    #endregion

    private MenuStrip menuStrip;
    private ToolStripMenuItem fileMenuItem;
    private ToolStripMenuItem openFolderMenuItem;
    private ToolStripMenuItem exitMenuItem;
    private TableLayoutPanel topPanel;
    private Label folderLabel;
    private TextBox folderTextBox;
    private Button browseButton;
    private SplitContainer splitContainer;
    private ListView imageListView;
    private ColumnHeader nameColumn;
    private ColumnHeader sizeColumn;
    private ColumnHeader modifiedColumn;
    private PictureBox previewPictureBox;
    private StatusStrip statusStrip;
    private ToolStripStatusLabel statusLabel;
}
