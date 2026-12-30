using ImageProcessor.Organising;
using ImageProcessor.Scanning;

namespace ImageProcessor;

/// <summary>
/// Confirms moving files into Year\Month folders under a chosen root: everything still
/// listed, or only the selected files. For a selection, the Live Photo clips of the selected
/// photos can be taken along with them.
/// </summary>
public sealed class OrganiseDialog : Form
{
    private readonly OrganisePlan _whole;
    private readonly IReadOnlySet<ImageFile> _clips;
    private readonly bool _selection;
    private readonly Func<ImageFile, bool> _isFlagged;
    private readonly Func<long, string> _formatSize;
    private readonly TextBox _folderInput;
    private readonly Label _intro;
    private readonly ListView _breakdown;
    private readonly Label _warning;
    private readonly CheckBox? _withClips;
    private readonly string? _subject;

    public string DestinationFolder => _folderInput.Text.Trim();

    /// <summary>The moves to carry out: the plan given, less the clips when they are not being taken along.</summary>
    public OrganisePlan Plan { get; private set; }

    /// <param name="plan">The moves, including those of <paramref name="clips"/>.</param>
    /// <param name="selection">True when the plan covers only the selected files, not everything listed.</param>
    /// <param name="clips">Live Photo clips of the selected photos, not selected themselves: moved only if the box is ticked.</param>
    /// <param name="title">The dialog's title, where the move is part of another command.</param>
    /// <param name="subject">What the selection is, in place of "the N selected file(s)".</param>
    /// <param name="afterwards">What the command goes on to do once the files have moved, shown above the buttons.</param>
    public OrganiseDialog(OrganisePlan plan, string defaultFolder, Func<ImageFile, bool> isFlagged, Func<long, string> formatSize,
        bool selection = false, IReadOnlySet<ImageFile>? clips = null, string? title = null, string? subject = null, string? afterwards = null)
    {
        _whole = plan;
        _clips = clips ?? new HashSet<ImageFile>();
        _selection = selection;
        _isFlagged = isFlagged;
        _formatSize = formatSize;
        _subject = subject;
        Plan = plan;

        Text = title ?? (selection ? "Move Selected Files to Upload Folder" : "Move Remaining Files to Upload Folder");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Font;
        AutoScaleDimensions = new SizeF(7F, 15F);

        _intro = new Label { Location = new Point(12, 12), Size = new Size(496, 60) };

        var folderLabel = new Label { Text = "Destination folder:", AutoSize = true, Location = new Point(12, 80) };
        _folderInput = new TextBox { Text = defaultFolder, Location = new Point(12, 100), Width = 410 };
        var browse = new Button { Text = "Browse...", Location = new Point(430, 98), Size = new Size(78, 25) };
        browse.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { Description = "Choose the upload folder", UseDescriptionForTitle = true, ShowNewFolderButton = true };
            if (Directory.Exists(_folderInput.Text)) dialog.InitialDirectory = _folderInput.Text;
            if (dialog.ShowDialog(this) == DialogResult.OK) _folderInput.Text = dialog.SelectedPath;
        };

        _breakdown = new ListView
        {
            View = View.Details,
            FullRowSelect = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            Location = new Point(12, 134),
            Size = new Size(496, 120),
            MultiSelect = false,
        };
        _breakdown.Columns.Add("Year", 120);
        _breakdown.Columns.Add("Files", 80, HorizontalAlignment.Right);
        _breakdown.Columns.Add("Months", 270);

        int y = 262;
        if (_clips.Count > 0)
        {
            // Off to begin with: the command moves what was selected unless told otherwise.
            _withClips = new CheckBox
            {
                Text = _clips.Count == 1
                    ? "&Also move the Live Photo clip that belongs to one of these photos"
                    : $"&Also move the {_clips.Count:N0} Live Photo clips that belong to these photos",
                Location = new Point(12, y),
                Size = new Size(496, 22),
            };
            _withClips.CheckedChanged += (_, _) => ShowPlan();
            y += 28;
        }

        Label? then = null;
        if (afterwards is not null)
        {
            then = new Label { Text = afterwards, Location = new Point(12, y), Size = new Size(496, 50) };
            y += 56;
        }

        _warning = new Label { Location = new Point(12, y), Size = new Size(496, 36) };
        y += 36;

        var ok = new Button { Text = "Move", DialogResult = DialogResult.OK, Location = new Point(352, y), Size = new Size(75, 24) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(433, y), Size = new Size(75, 24) };
        ok.Click += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(_folderInput.Text) || !Path.IsPathRooted(_folderInput.Text))
            {
                MessageBox.Show(this, "Enter a full destination path, such as C:\\Photos_Ready_To_Upload.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                DialogResult = DialogResult.None;
            }
        };
        ClientSize = new Size(520, y + 32);

        Controls.AddRange([_intro, folderLabel, _folderInput, browse, _breakdown]);
        if (_withClips is not null) Controls.Add(_withClips);
        if (then is not null) Controls.Add(then);
        Controls.AddRange([_warning, ok, cancel]);
        AcceptButton = ok;
        CancelButton = cancel;
        ShowPlan();
    }

    /// <summary>Works out what will be moved, and describes it.</summary>
    private void ShowPlan()
    {
        Plan = _clips.Count == 0 || _withClips?.Checked == true
            ? _whole
            : new OrganisePlan(_whole.Moves.Where(m => !_clips.Contains(m.File)).ToList());
        var plan = Plan;

        int clips = plan.Moves.Count(m => _clips.Contains(m.File));
        _intro.Text = (_selection
                ? (_subject is null ? $"Move the {plan.Moves.Count - clips:N0} selected file(s)" : $"Move {_subject}: {plan.Moves.Count - clips:N0} file(s)")
                    + (clips > 0 ? $" and their {clips:N0} Live Photo clip(s)" : "")
                    + $" ({_formatSize(plan.TotalBytes)})"
                : $"Move {plan.Moves.Count:N0} file(s) ({_formatSize(plan.TotalBytes)})")
            + " into folders named by year and then month, for example 2018\\03. " +
            $"Files whose date cannot be read go into \"{OrganisePlan.UndatedFolder}\"" +
            (plan.Inferred > 0 ? $"; {plan.Inferred:N0} without a date of their own were placed by neighbouring camera numbers" : "") +
            (_selection
                ? _subject is null ? ". Files are moved, not copied; everything not selected stays where it is." : ". Files are moved, not copied."
                : ". Files are moved, not copied, so the current folder is emptied of them.");

        _breakdown.BeginUpdate();
        _breakdown.Items.Clear();
        foreach (var (year, count) in plan.ByYear())
        {
            var months = year == OrganisePlan.UndatedFolder
                ? "-"
                : string.Join(", ", plan.Moves.Where(m => m.Taken?.Year.ToString() == year)
                    .Select(m => m.Taken!.Value.Month).Distinct().OrderBy(m => m).Select(m => m.ToString("00")));
            var item = new ListViewItem(year);
            item.SubItems.Add(count.ToString("N0"));
            item.SubItems.Add(months);
            _breakdown.Items.Add(item);
        }
        _breakdown.EndUpdate();

        int flagged = plan.Moves.Count(m => _isFlagged(m.File));
        _warning.ForeColor = flagged > 0 ? Color.FromArgb(150, 60, 0) : SystemColors.ControlText;
        _warning.Text = flagged > 0
            ? $"Note: {flagged:N0} {(_selection ? $"of these {(flagged == 1 ? "is" : "are")}" : "file(s) are")} still flagged (duplicate, blurry, screenshot, unreadable, Live Photo clip or date problem) and will be moved too. Cancel to deal with them first."
            : _selection ? "None of these is flagged." : "Nothing in the list is flagged.";
    }
}
