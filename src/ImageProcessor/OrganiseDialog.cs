using ImageProcessor.Organising;

namespace ImageProcessor;

/// <summary>Confirms moving the listed files into Year\Month folders under a chosen root.</summary>
public sealed class OrganiseDialog : Form
{
    private readonly TextBox _folderInput;

    public string DestinationFolder => _folderInput.Text.Trim();

    public OrganiseDialog(OrganisePlan plan, string defaultFolder, int flaggedCount, Func<long, string> formatSize)
    {
        Text = "Move Remaining Files to Upload Folder";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Font;
        AutoScaleDimensions = new SizeF(7F, 15F);
        ClientSize = new Size(520, 330);

        var intro = new Label
        {
            Text = $"Move {plan.Moves.Count:N0} file(s) ({formatSize(plan.TotalBytes)}) into folders named by year and then month, " +
                   $"for example 2018\\03. Files whose date cannot be read go into \"{OrganisePlan.UndatedFolder}\"" +
                   (plan.Inferred > 0 ? $"; {plan.Inferred:N0} without a date of their own were placed by neighbouring camera numbers" : "") +
                   ". Files are moved, not copied, so the current folder is emptied of them.",
            Location = new Point(12, 12),
            Size = new Size(496, 60),
        };

        var folderLabel = new Label { Text = "Destination folder:", AutoSize = true, Location = new Point(12, 80) };
        _folderInput = new TextBox { Text = defaultFolder, Location = new Point(12, 100), Width = 410 };
        var browse = new Button { Text = "Browse...", Location = new Point(430, 98), Size = new Size(78, 25) };
        browse.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { Description = "Choose the upload folder", UseDescriptionForTitle = true, ShowNewFolderButton = true };
            if (Directory.Exists(_folderInput.Text)) dialog.InitialDirectory = _folderInput.Text;
            if (dialog.ShowDialog(this) == DialogResult.OK) _folderInput.Text = dialog.SelectedPath;
        };

        var breakdown = new ListView
        {
            View = View.Details,
            FullRowSelect = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            Location = new Point(12, 134),
            Size = new Size(496, 120),
            MultiSelect = false,
        };
        breakdown.Columns.Add("Year", 120);
        breakdown.Columns.Add("Files", 80, HorizontalAlignment.Right);
        breakdown.Columns.Add("Months", 270);
        foreach (var (year, count) in plan.ByYear())
        {
            var months = year == OrganisePlan.UndatedFolder
                ? "-"
                : string.Join(", ", plan.Moves.Where(m => m.Taken?.Year.ToString() == year)
                    .Select(m => m.Taken!.Value.Month).Distinct().OrderBy(m => m).Select(m => m.ToString("00")));
            var item = new ListViewItem(year);
            item.SubItems.Add(count.ToString("N0"));
            item.SubItems.Add(months);
            breakdown.Items.Add(item);
        }

        var warning = new Label
        {
            Location = new Point(12, 262),
            Size = new Size(496, 36),
            ForeColor = flaggedCount > 0 ? Color.FromArgb(150, 60, 0) : SystemColors.ControlText,
            Text = flaggedCount > 0
                ? $"Note: {flaggedCount:N0} file(s) are still flagged (duplicate, blurry, screenshot, unreadable, Live Photo clip or date problem) and will be moved too. Cancel to deal with them first."
                : "Nothing in the list is flagged.",
        };

        var ok = new Button { Text = "Move", DialogResult = DialogResult.OK, Location = new Point(352, 298), Size = new Size(75, 24) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(433, 298), Size = new Size(75, 24) };
        ok.Click += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(_folderInput.Text) || !Path.IsPathRooted(_folderInput.Text))
            {
                MessageBox.Show(this, "Enter a full destination path, such as C:\\Photos_Ready_To_Upload.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                DialogResult = DialogResult.None;
            }
        };

        Controls.AddRange([intro, folderLabel, _folderInput, browse, breakdown, warning, ok, cancel]);
        AcceptButton = ok;
        CancelButton = cancel;
    }
}
