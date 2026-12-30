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
        components = new System.ComponentModel.Container();
        viewTabControl = new TabControl();
        filesTabPage = new TabPage();
        screenshotsTabPage = new TabPage();
        blurryTabPage = new TabPage();
        similarShotsTabPage = new TabPage();
        matchingShotsTabPage = new TabPage();
        croppedTabPage = new TabPage();
        duplicatesTabPage = new TabPage();
        pairsTabPage = new TabPage();
        livePhotosTabPage = new TabPage();
        orphanClipsTabPage = new TabPage();
        unreadableTabPage = new TabPage();
        menuStrip = new MenuStrip();
        fileMenuItem = new ToolStripMenuItem();
        openFolderMenuItem = new ToolStripMenuItem();
        deleteMenuItem = new ToolStripMenuItem();
        deleteGroupMenuItem = new ToolStripMenuItem();
        keepThisFileMenuItem = new ToolStripMenuItem();
        keepGroupMenuItem = new ToolStripMenuItem();
        keepOneMenuItem = new ToolStripMenuItem();
        keepOneContextMenuItem = new ToolStripMenuItem();
        compareGroupMenuItem = new ToolStripMenuItem();
        selectAllButBestMenuItem = new ToolStripMenuItem();
        keepGroupContextMenuItem = new ToolStripMenuItem();
        deleteGroupContextMenuItem = new ToolStripMenuItem();
        deleteLivePhotoClipsMenuItem = new ToolStripMenuItem();
        deleteOrphanClipsMenuItem = new ToolStripMenuItem();
        deleteDuplicateCopiesMenuItem = new ToolStripMenuItem();
        deletePairCopiesMenuItem = new ToolStripMenuItem();
        deleteHeicMenuItem = new ToolStripMenuItem();
        deleteHeicWithJpegMenuItem = new ToolStripMenuItem();
        moveSeparator = new ToolStripSeparator();
        moveSelectedToUploadMenuItem = new ToolStripMenuItem();
        keepMatchingShotsMenuItem = new ToolStripMenuItem();
        moveSelectedContextMenuItem = new ToolStripMenuItem();
        moveToUploadMenuItem = new ToolStripMenuItem();
        fileSeparator = new ToolStripSeparator();
        listContextMenu = new ContextMenuStrip();
        keepThisMenuItem = new ToolStripMenuItem();
        deleteContextMenuItem = new ToolStripMenuItem();
        exitMenuItem = new ToolStripMenuItem();
        analyseMenuItem = new ToolStripMenuItem();
        runAllMenuItem = new ToolStripMenuItem();
        runAllSeparator = new ToolStripSeparator();
        findDuplicatesMenuItem = new ToolStripMenuItem();
        findSimilarShotsMenuItem = new ToolStripMenuItem();
        findCroppedCopiesMenuItem = new ToolStripMenuItem();
        findBlurryMenuItem = new ToolStripMenuItem();
        findScreenshotsMenuItem = new ToolStripMenuItem();
        findUnreadableMenuItem = new ToolStripMenuItem();
        findHiddenDamageMenuItem = new ToolStripMenuItem();
        restoreDamagedMenuItem = new ToolStripMenuItem();
        findLivePhotosMenuItem = new ToolStripMenuItem();
        findDateProblemsMenuItem = new ToolStripMenuItem();
        dateProblemsTabPage = new TabPage();
        largestTabPage = new TabPage();
        analyseSeparator = new ToolStripSeparator();
        blurThresholdMenuItem = new ToolStripMenuItem();
        clearCacheMenuItem = new ToolStripMenuItem();
        topPanel = new TableLayoutPanel();
        folderLabel = new Label();
        folderTextBox = new TextBox();
        browseButton = new Button();
        cancelButton = new Button();
        onlyFlaggedCheckBox = new CheckBox();
        splitContainer = new SplitContainer();
        imageListView = new ListView();
        nameColumn = new ColumnHeader();
        sizeColumn = new ColumnHeader();
        modifiedColumn = new ColumnHeader();
        issueColumn = new ColumnHeader();
        qualityColumn = new ColumnHeader();
        previewPictureBox = new PictureBox();
        statusStrip = new StatusStrip();
        statusLabel = new ToolStripStatusLabel();
        progressBar = new ToolStripProgressBar();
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
        menuStrip.Items.AddRange(new ToolStripItem[] { fileMenuItem, analyseMenuItem });
        menuStrip.Name = "menuStrip";
        //
        // fileMenuItem
        //
        fileMenuItem.DropDownItems.AddRange(new ToolStripItem[] { openFolderMenuItem, selectAllButBestMenuItem, deleteMenuItem, compareGroupMenuItem, keepThisFileMenuItem, keepOneMenuItem, keepGroupMenuItem, deleteGroupMenuItem, deleteDuplicateCopiesMenuItem, deletePairCopiesMenuItem, deleteLivePhotoClipsMenuItem, deleteOrphanClipsMenuItem, deleteHeicWithJpegMenuItem, deleteHeicMenuItem, restoreDamagedMenuItem, moveSeparator, moveSelectedToUploadMenuItem, keepMatchingShotsMenuItem, moveToUploadMenuItem, fileSeparator, exitMenuItem });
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
        // deleteMenuItem
        //
        deleteMenuItem.Name = "deleteMenuItem";
        deleteMenuItem.ShortcutKeys = Keys.Delete;
        deleteMenuItem.Text = "Move to &Recycle Bin";
        deleteMenuItem.Click += DeleteMenuItem_Click;
        //
        // keepThisFileMenuItem
        //
        keepThisFileMenuItem.Name = "keepThisFileMenuItem";
        keepThisFileMenuItem.ShortcutKeys = Keys.F10;
        keepThisFileMenuItem.Text = "&Keep This, Move Rest of Group to Recycle Bin";
        keepThisFileMenuItem.Click += KeepThisMenuItem_Click;
        //
        // selectAllButBestMenuItem
        //
        selectAllButBestMenuItem.Name = "selectAllButBestMenuItem";
        selectAllButBestMenuItem.ShortcutKeys = Keys.Control | Keys.Shift | Keys.A;
        selectAllButBestMenuItem.Text = "&Select All But Best of Each Group";
        selectAllButBestMenuItem.Click += SelectAllButBestMenuItem_Click;
        //
        // compareGroupMenuItem
        //
        compareGroupMenuItem.Name = "compareGroupMenuItem";
        compareGroupMenuItem.ShortcutKeys = Keys.F9;
        compareGroupMenuItem.Text = "&Compare Group Side by Side...";
        compareGroupMenuItem.Click += CompareGroupMenuItem_Click;
        //
        // keepOneMenuItem
        //
        keepOneMenuItem.Name = "keepOneMenuItem";
        keepOneMenuItem.ShortcutKeys = Keys.F11;
        keepOneMenuItem.Text = "Keep This &One, Leave Rest in Group";
        keepOneMenuItem.Click += KeepOneMenuItem_Click;
        //
        // keepOneContextMenuItem
        //
        keepOneContextMenuItem.Name = "keepOneContextMenuItem";
        keepOneContextMenuItem.ShortcutKeyDisplayString = "F11";
        keepOneContextMenuItem.Text = "Keep this &one, leave the rest in the group";
        keepOneContextMenuItem.Click += KeepOneMenuItem_Click;
        //
        // keepGroupMenuItem
        //
        keepGroupMenuItem.Name = "keepGroupMenuItem";
        keepGroupMenuItem.ShortcutKeys = Keys.F12;
        keepGroupMenuItem.Text = "Keep &All in Group";
        keepGroupMenuItem.Click += KeepGroupMenuItem_Click;
        //
        // keepGroupContextMenuItem
        //
        keepGroupContextMenuItem.Name = "keepGroupContextMenuItem";
        keepGroupContextMenuItem.ShortcutKeyDisplayString = "F12";
        keepGroupContextMenuItem.Text = "Keep &all in group";
        keepGroupContextMenuItem.Click += KeepGroupMenuItem_Click;
        //
        // deleteGroupMenuItem
        //
        deleteGroupMenuItem.Name = "deleteGroupMenuItem";
        deleteGroupMenuItem.ShortcutKeys = Keys.Shift | Keys.Delete;
        deleteGroupMenuItem.Text = "Move Whole &Group to Recycle Bin";
        deleteGroupMenuItem.Click += DeleteGroupMenuItem_Click;
        //
        // deleteLivePhotoClipsMenuItem
        //
        deleteLivePhotoClipsMenuItem.Name = "deleteLivePhotoClipsMenuItem";
        deleteLivePhotoClipsMenuItem.Text = "Move &Live Photo Clips to Recycle Bin...";
        deleteLivePhotoClipsMenuItem.Click += DeleteLivePhotoClipsMenuItem_Click;
        //
        // deleteOrphanClipsMenuItem
        //
        deleteOrphanClipsMenuItem.Name = "deleteOrphanClipsMenuItem";
        deleteOrphanClipsMenuItem.Text = "Move Or&phaned Live Photo Clips to Recycle Bin...";
        deleteOrphanClipsMenuItem.Click += DeleteOrphanClipsMenuItem_Click;
        //
        // deleteDuplicateCopiesMenuItem
        //
        deleteDuplicateCopiesMenuItem.Name = "deleteDuplicateCopiesMenuItem";
        deleteDuplicateCopiesMenuItem.Text = "Move &Duplicate Copies to Recycle Bin...";
        deleteDuplicateCopiesMenuItem.Click += DeleteDuplicateCopiesMenuItem_Click;
        //
        // deletePairCopiesMenuItem
        //
        deletePairCopiesMenuItem.Name = "deletePairCopiesMenuItem";
        deletePairCopiesMenuItem.Text = "Move Lesser Copy of Each Matching Pa&ir to Recycle Bin...";
        deletePairCopiesMenuItem.Click += DeletePairCopiesMenuItem_Click;
        //
        // deleteHeicMenuItem
        //
        deleteHeicMenuItem.Name = "deleteHeicMenuItem";
        deleteHeicMenuItem.Text = "Move All HEIC Files to Recycle Bin...";
        deleteHeicMenuItem.Click += DeleteHeicMenuItem_Click;
        //
        // deleteHeicWithJpegMenuItem
        //
        deleteHeicWithJpegMenuItem.Name = "deleteHeicWithJpegMenuItem";
        deleteHeicWithJpegMenuItem.Text = "Move &HEIC Files That Have a JPEG to Recycle Bin...";
        deleteHeicWithJpegMenuItem.Click += DeleteHeicWithJpegMenuItem_Click;
        //
        // moveSeparator
        //
        moveSeparator.Name = "moveSeparator";
        //
        // moveSelectedToUploadMenuItem
        //
        moveSelectedToUploadMenuItem.Name = "moveSelectedToUploadMenuItem";
        moveSelectedToUploadMenuItem.ShortcutKeys = Keys.F8;
        moveSelectedToUploadMenuItem.Text = "Move Selected Files to &Upload Folder...";
        moveSelectedToUploadMenuItem.Click += MoveSelectedToUploadMenuItem_Click;
        //
        // keepMatchingShotsMenuItem
        //
        keepMatchingShotsMenuItem.Name = "keepMatchingShotsMenuItem";
        keepMatchingShotsMenuItem.Text = "Move Sharpest of Each Matchin&g Group to Upload Folder, Rest to Recycle Bin...";
        keepMatchingShotsMenuItem.Click += KeepMatchingShotsMenuItem_Click;
        //
        // moveSelectedContextMenuItem
        //
        moveSelectedContextMenuItem.Name = "moveSelectedContextMenuItem";
        moveSelectedContextMenuItem.ShortcutKeyDisplayString = "F8";
        moveSelectedContextMenuItem.Text = "Move to &upload folder...";
        moveSelectedContextMenuItem.Click += MoveSelectedToUploadMenuItem_Click;
        //
        // moveToUploadMenuItem
        //
        moveToUploadMenuItem.Name = "moveToUploadMenuItem";
        // Not Ctrl+M: that key combination also delivers a carriage-return character to the
        // dialog's focused text box, which would press its default button straight away.
        moveToUploadMenuItem.ShortcutKeys = Keys.Control | Keys.Shift | Keys.U;
        moveToUploadMenuItem.Text = "&Move Remaining Files to Upload Folder...";
        moveToUploadMenuItem.Click += MoveToUploadMenuItem_Click;
        //
        // listContextMenu
        //
        listContextMenu.Items.AddRange(new ToolStripItem[] { keepThisMenuItem, keepOneContextMenuItem, keepGroupContextMenuItem, deleteContextMenuItem, deleteGroupContextMenuItem, moveSelectedContextMenuItem });
        listContextMenu.Name = "listContextMenu";
        listContextMenu.Opening += ListContextMenu_Opening;
        //
        // keepThisMenuItem
        //
        keepThisMenuItem.Name = "keepThisMenuItem";
        keepThisMenuItem.ShortcutKeyDisplayString = "F10";
        keepThisMenuItem.Text = "&Keep this, move other copies to Recycle Bin";
        keepThisMenuItem.Click += KeepThisMenuItem_Click;
        //
        // deleteContextMenuItem
        //
        deleteContextMenuItem.Name = "deleteContextMenuItem";
        deleteContextMenuItem.ShortcutKeyDisplayString = "Del";
        deleteContextMenuItem.Text = "Move to &Recycle Bin";
        deleteContextMenuItem.Click += DeleteMenuItem_Click;
        //
        // deleteGroupContextMenuItem
        //
        deleteGroupContextMenuItem.Name = "deleteGroupContextMenuItem";
        deleteGroupContextMenuItem.ShortcutKeyDisplayString = "Shift+Del";
        deleteGroupContextMenuItem.Text = "Move whole &group to Recycle Bin";
        deleteGroupContextMenuItem.Click += DeleteGroupMenuItem_Click;
        //
        // fileSeparator
        //
        fileSeparator.Name = "fileSeparator";
        //
        // exitMenuItem
        //
        exitMenuItem.Name = "exitMenuItem";
        exitMenuItem.Text = "E&xit";
        exitMenuItem.Click += ExitMenuItem_Click;
        //
        // analyseMenuItem
        //
        analyseMenuItem.DropDownItems.AddRange(new ToolStripItem[] { runAllMenuItem, runAllSeparator, findDuplicatesMenuItem, findSimilarShotsMenuItem, findCroppedCopiesMenuItem, findBlurryMenuItem, findScreenshotsMenuItem, findUnreadableMenuItem, findHiddenDamageMenuItem, findLivePhotosMenuItem, findDateProblemsMenuItem, analyseSeparator, blurThresholdMenuItem, clearCacheMenuItem });
        analyseMenuItem.Name = "analyseMenuItem";
        analyseMenuItem.Text = "&Analyse";
        //
        // runAllMenuItem
        //
        runAllMenuItem.Name = "runAllMenuItem";
        runAllMenuItem.ShortcutKeys = Keys.F5;
        runAllMenuItem.Text = "&Run All Analyses";
        runAllMenuItem.Click += RunAllMenuItem_Click;
        //
        // runAllSeparator
        //
        runAllSeparator.Name = "runAllSeparator";
        //
        // findDuplicatesMenuItem
        //
        findDuplicatesMenuItem.Name = "findDuplicatesMenuItem";
        findDuplicatesMenuItem.ShortcutKeys = Keys.Control | Keys.D;
        findDuplicatesMenuItem.Text = "Find &Duplicates";
        findDuplicatesMenuItem.Click += FindDuplicatesMenuItem_Click;
        //
        // findSimilarShotsMenuItem
        //
        findSimilarShotsMenuItem.Name = "findSimilarShotsMenuItem";
        findSimilarShotsMenuItem.ShortcutKeys = Keys.Control | Keys.Shift | Keys.D;
        findSimilarShotsMenuItem.Text = "Find Similar S&hots";
        findSimilarShotsMenuItem.Click += FindSimilarShotsMenuItem_Click;
        //
        // findCroppedCopiesMenuItem
        //
        findCroppedCopiesMenuItem.Name = "findCroppedCopiesMenuItem";
        findCroppedCopiesMenuItem.ShortcutKeys = Keys.Control | Keys.Shift | Keys.C;
        findCroppedCopiesMenuItem.Text = "Find &Cropped Copies";
        findCroppedCopiesMenuItem.Click += FindCroppedCopiesMenuItem_Click;
        //
        // findBlurryMenuItem
        //
        findBlurryMenuItem.Name = "findBlurryMenuItem";
        findBlurryMenuItem.ShortcutKeys = Keys.Control | Keys.B;
        findBlurryMenuItem.Text = "Find &Blurry Images";
        findBlurryMenuItem.Click += FindBlurryMenuItem_Click;
        //
        // findScreenshotsMenuItem
        //
        findScreenshotsMenuItem.Name = "findScreenshotsMenuItem";
        findScreenshotsMenuItem.ShortcutKeys = Keys.Control | Keys.Shift | Keys.S;
        findScreenshotsMenuItem.Text = "Find &Screenshots";
        findScreenshotsMenuItem.Click += FindScreenshotsMenuItem_Click;
        //
        // findUnreadableMenuItem
        //
        findUnreadableMenuItem.Name = "findUnreadableMenuItem";
        findUnreadableMenuItem.ShortcutKeys = Keys.Control | Keys.U;
        findUnreadableMenuItem.Text = "Find &Unreadable Images";
        findUnreadableMenuItem.Click += FindUnreadableMenuItem_Click;
        //
        // findHiddenDamageMenuItem
        //
        findHiddenDamageMenuItem.Name = "findHiddenDamageMenuItem";
        findHiddenDamageMenuItem.ShortcutKeys = Keys.Control | Keys.Shift | Keys.H;
        findHiddenDamageMenuItem.Text = "Find &Hidden Damage (Thorough)";
        findHiddenDamageMenuItem.Click += FindHiddenDamageMenuItem_Click;
        //
        // restoreDamagedMenuItem
        //
        restoreDamagedMenuItem.Name = "restoreDamagedMenuItem";
        restoreDamagedMenuItem.ShortcutKeys = Keys.Control | Keys.R;
        restoreDamagedMenuItem.Text = "Restore Dama&ged Pictures...";
        restoreDamagedMenuItem.Click += RestoreDamagedMenuItem_Click;
        //
        // findLivePhotosMenuItem
        //
        findLivePhotosMenuItem.Name = "findLivePhotosMenuItem";
        findLivePhotosMenuItem.ShortcutKeys = Keys.Control | Keys.L;
        findLivePhotosMenuItem.Text = "Find &Live Photo Clips";
        findLivePhotosMenuItem.Click += FindLivePhotosMenuItem_Click;
        //
        // findDateProblemsMenuItem
        //
        findDateProblemsMenuItem.Name = "findDateProblemsMenuItem";
        findDateProblemsMenuItem.Text = "Find Date &Problems";
        findDateProblemsMenuItem.Click += FindDateProblemsMenuItem_Click;
        //
        // analyseSeparator
        //
        analyseSeparator.Name = "analyseSeparator";
        //
        // blurThresholdMenuItem
        //
        blurThresholdMenuItem.Name = "blurThresholdMenuItem";
        blurThresholdMenuItem.Text = "Blur &Threshold...";
        blurThresholdMenuItem.Click += BlurThresholdMenuItem_Click;
        //
        // clearCacheMenuItem
        //
        clearCacheMenuItem.Name = "clearCacheMenuItem";
        clearCacheMenuItem.Text = "&Clear Stored Analysis Results";
        clearCacheMenuItem.Click += ClearCacheMenuItem_Click;
        //
        // topPanel
        //
        topPanel.AutoSize = true;
        topPanel.ColumnCount = 5;
        topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        topPanel.Controls.Add(folderLabel, 0, 0);
        topPanel.Controls.Add(folderTextBox, 1, 0);
        topPanel.Controls.Add(browseButton, 2, 0);
        topPanel.Controls.Add(cancelButton, 3, 0);
        topPanel.Controls.Add(onlyFlaggedCheckBox, 4, 0);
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
        // cancelButton
        //
        cancelButton.AutoSize = true;
        cancelButton.Name = "cancelButton";
        cancelButton.Text = "Cancel";
        cancelButton.UseVisualStyleBackColor = true;
        cancelButton.Visible = false;
        cancelButton.Click += CancelButton_Click;
        //
        // onlyFlaggedCheckBox
        //
        onlyFlaggedCheckBox.Anchor = AnchorStyles.Left;
        onlyFlaggedCheckBox.AutoSize = true;
        onlyFlaggedCheckBox.Margin = new Padding(8, 3, 3, 3);
        onlyFlaggedCheckBox.Name = "onlyFlaggedCheckBox";
        onlyFlaggedCheckBox.Text = "Show only flagged";
        onlyFlaggedCheckBox.UseVisualStyleBackColor = true;
        onlyFlaggedCheckBox.Visible = false;
        onlyFlaggedCheckBox.CheckedChanged += OnlyFlaggedCheckBox_CheckedChanged;
        //
        // splitContainer
        //
        splitContainer.Dock = DockStyle.Fill;
        splitContainer.Name = "splitContainer";
        splitContainer.Panel1.Controls.Add(imageListView);
        splitContainer.Panel2.Controls.Add(previewPictureBox);
        splitContainer.SplitterDistance = 560;
        //
        // imageListView
        //
        imageListView.Columns.AddRange(new ColumnHeader[] { nameColumn, sizeColumn, modifiedColumn, issueColumn, qualityColumn });
        imageListView.Dock = DockStyle.Fill;
        imageListView.FullRowSelect = true;
        imageListView.Name = "imageListView";
        imageListView.UseCompatibleStateImageBehavior = false;
        imageListView.View = View.Details;
        imageListView.ContextMenuStrip = listContextMenu;
        imageListView.ColumnClick += ImageListView_ColumnClick;
        imageListView.KeyDown += ImageListView_KeyDown;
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
        issueColumn.Text = "Issue";
        issueColumn.Width = 260;
        qualityColumn.Text = "Quality";
        qualityColumn.Width = 320;
        //
        // previewPictureBox
        //
        previewPictureBox.BackColor = SystemColors.ControlDark;
        previewPictureBox.Dock = DockStyle.Fill;
        previewPictureBox.Name = "previewPictureBox";
        previewPictureBox.SizeMode = PictureBoxSizeMode.Zoom;
        previewPictureBox.TabStop = false;
        //
        // viewTabControl
        //
        viewTabControl.Controls.Add(filesTabPage);
        viewTabControl.Controls.Add(screenshotsTabPage);
        viewTabControl.Controls.Add(blurryTabPage);
        viewTabControl.Controls.Add(duplicatesTabPage);
        viewTabControl.Controls.Add(pairsTabPage);
        viewTabControl.Controls.Add(similarShotsTabPage);
        viewTabControl.Controls.Add(matchingShotsTabPage);
        viewTabControl.Controls.Add(croppedTabPage);
        viewTabControl.Controls.Add(livePhotosTabPage);
        viewTabControl.Controls.Add(orphanClipsTabPage);
        viewTabControl.Controls.Add(unreadableTabPage);
        viewTabControl.Controls.Add(dateProblemsTabPage);
        viewTabControl.Controls.Add(largestTabPage);
        viewTabControl.Dock = DockStyle.Fill;
        viewTabControl.Name = "viewTabControl";
        viewTabControl.SelectedIndexChanged += ViewTabControl_SelectedIndexChanged;
        //
        // filesTabPage
        //
        filesTabPage.Controls.Add(splitContainer);
        filesTabPage.Name = "filesTabPage";
        filesTabPage.Text = "Files";
        filesTabPage.UseVisualStyleBackColor = true;
        //
        // screenshotsTabPage
        //
        // The thumbnail galleries are added to these pages in MainForm.CreateGalleryTabs.
        screenshotsTabPage.Name = "screenshotsTabPage";
        screenshotsTabPage.Text = "Screenshots";
        screenshotsTabPage.UseVisualStyleBackColor = true;
        //
        // livePhotosTabPage
        //
        livePhotosTabPage.Name = "livePhotosTabPage";
        livePhotosTabPage.Text = "Live Photo Clips";
        livePhotosTabPage.UseVisualStyleBackColor = true;
        //
        // orphanClipsTabPage
        //
        orphanClipsTabPage.Name = "orphanClipsTabPage";
        orphanClipsTabPage.Text = "Orphaned Clips";
        orphanClipsTabPage.UseVisualStyleBackColor = true;
        //
        // largestTabPage
        //
        largestTabPage.Name = "largestTabPage";
        largestTabPage.Text = "Largest Files";
        largestTabPage.UseVisualStyleBackColor = true;
        //
        // dateProblemsTabPage
        //
        dateProblemsTabPage.Name = "dateProblemsTabPage";
        dateProblemsTabPage.Text = "Date Problems";
        dateProblemsTabPage.UseVisualStyleBackColor = true;
        //
        // unreadableTabPage
        //
        unreadableTabPage.Name = "unreadableTabPage";
        unreadableTabPage.Text = "Unreadable";
        unreadableTabPage.UseVisualStyleBackColor = true;
        //
        // duplicatesTabPage
        //
        duplicatesTabPage.Name = "duplicatesTabPage";
        duplicatesTabPage.Text = "Duplicates";
        duplicatesTabPage.UseVisualStyleBackColor = true;
        //
        // pairsTabPage
        //
        pairsTabPage.Name = "pairsTabPage";
        pairsTabPage.Text = "Matching Pairs";
        pairsTabPage.UseVisualStyleBackColor = true;
        //
        // croppedTabPage
        //
        croppedTabPage.Name = "croppedTabPage";
        croppedTabPage.Text = "Cropped Copies";
        croppedTabPage.UseVisualStyleBackColor = true;
        //
        // similarShotsTabPage
        //
        similarShotsTabPage.Name = "similarShotsTabPage";
        similarShotsTabPage.Text = "Similar Shots";
        similarShotsTabPage.UseVisualStyleBackColor = true;
        //
        // matchingShotsTabPage
        //
        matchingShotsTabPage.Name = "matchingShotsTabPage";
        matchingShotsTabPage.Text = "Matching Shots";
        matchingShotsTabPage.UseVisualStyleBackColor = true;
        //
        // blurryTabPage
        //
        blurryTabPage.Name = "blurryTabPage";
        blurryTabPage.Text = "Blurry";
        blurryTabPage.UseVisualStyleBackColor = true;
        //
        // statusStrip
        //
        statusStrip.Items.AddRange(new ToolStripItem[] { statusLabel, progressBar });
        statusStrip.Name = "statusStrip";
        //
        // statusLabel
        //
        statusLabel.Name = "statusLabel";
        statusLabel.Spring = true;
        statusLabel.Text = "Select a folder to begin.";
        statusLabel.TextAlign = ContentAlignment.MiddleLeft;
        //
        // progressBar
        //
        progressBar.Name = "progressBar";
        progressBar.Size = new Size(150, 16);
        progressBar.Style = ProgressBarStyle.Marquee;
        progressBar.Visible = false;
        //
        // MainForm
        //
        AutoScaleDimensions = new SizeF(7F, 15F);
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(1000, 650);
        Controls.Add(viewTabControl);
        Controls.Add(topPanel);
        Controls.Add(statusStrip);
        Controls.Add(menuStrip);
        MainMenuStrip = menuStrip;
        MinimumSize = new Size(700, 450);
        Name = "MainForm";
        StartPosition = FormStartPosition.CenterScreen;
        Text = "Image Processor";
        WindowState = FormWindowState.Maximized;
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

    private TabControl viewTabControl;
    private TabPage filesTabPage;
    private TabPage screenshotsTabPage;
    private TabPage blurryTabPage;
    private TabPage similarShotsTabPage;
    private TabPage matchingShotsTabPage;
    private TabPage croppedTabPage;
    private TabPage duplicatesTabPage;
    private TabPage pairsTabPage;
    private TabPage livePhotosTabPage;
    private TabPage orphanClipsTabPage;
    private TabPage unreadableTabPage;
    private MenuStrip menuStrip;
    private ToolStripMenuItem fileMenuItem;
    private ToolStripMenuItem openFolderMenuItem;
    private ToolStripMenuItem deleteMenuItem;
    private ToolStripMenuItem deleteGroupMenuItem;
    private ToolStripMenuItem keepThisFileMenuItem;
    private ToolStripMenuItem keepGroupMenuItem;
    private ToolStripMenuItem keepOneMenuItem;
    private ToolStripMenuItem keepOneContextMenuItem;
    private ToolStripMenuItem compareGroupMenuItem;
    private ToolStripMenuItem selectAllButBestMenuItem;
    private ToolStripMenuItem keepGroupContextMenuItem;
    private ToolStripMenuItem deleteGroupContextMenuItem;
    private ToolStripMenuItem deleteLivePhotoClipsMenuItem;
    private ToolStripMenuItem deleteOrphanClipsMenuItem;
    private ToolStripMenuItem deleteDuplicateCopiesMenuItem;
    private ToolStripMenuItem deletePairCopiesMenuItem;
    private ToolStripMenuItem deleteHeicMenuItem;
    private ToolStripMenuItem deleteHeicWithJpegMenuItem;
    private ToolStripSeparator moveSeparator;
    private ToolStripMenuItem moveSelectedToUploadMenuItem;
    private ToolStripMenuItem keepMatchingShotsMenuItem;
    private ToolStripMenuItem moveSelectedContextMenuItem;
    private ToolStripMenuItem moveToUploadMenuItem;
    private ToolStripSeparator fileSeparator;
    private ContextMenuStrip listContextMenu;
    private ToolStripMenuItem keepThisMenuItem;
    private ToolStripMenuItem deleteContextMenuItem;
    private ToolStripMenuItem exitMenuItem;
    private ToolStripMenuItem analyseMenuItem;
    private ToolStripMenuItem runAllMenuItem;
    private ToolStripSeparator runAllSeparator;
    private ToolStripMenuItem findDuplicatesMenuItem;
    private ToolStripMenuItem findSimilarShotsMenuItem;
    private ToolStripMenuItem findCroppedCopiesMenuItem;
    private ToolStripMenuItem findBlurryMenuItem;
    private ToolStripMenuItem findScreenshotsMenuItem;
    private ToolStripMenuItem findUnreadableMenuItem;
    private ToolStripMenuItem findHiddenDamageMenuItem;
    private ToolStripMenuItem restoreDamagedMenuItem;
    private ToolStripMenuItem findLivePhotosMenuItem;
    private ToolStripMenuItem findDateProblemsMenuItem;
    private TabPage dateProblemsTabPage;
    private TabPage largestTabPage;
    private ToolStripSeparator analyseSeparator;
    private ToolStripMenuItem blurThresholdMenuItem;
    private ToolStripMenuItem clearCacheMenuItem;
    private TableLayoutPanel topPanel;
    private Label folderLabel;
    private TextBox folderTextBox;
    private Button browseButton;
    private Button cancelButton;
    private CheckBox onlyFlaggedCheckBox;
    private SplitContainer splitContainer;
    private ListView imageListView;
    private ColumnHeader nameColumn;
    private ColumnHeader sizeColumn;
    private ColumnHeader modifiedColumn;
    private ColumnHeader issueColumn;
    private ColumnHeader qualityColumn;
    private PictureBox previewPictureBox;
    private StatusStrip statusStrip;
    private ToolStripStatusLabel statusLabel;
    private ToolStripProgressBar progressBar;
}
