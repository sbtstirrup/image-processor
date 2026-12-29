using ImageProcessor.Analysis;
using ImageProcessor.Imaging;

namespace ImageProcessor;

/// <summary>
/// Shows what is wrong with each damaged picture and what can be got back from it, with a
/// preview of the restored copy, and lets the user choose which to restore and how.
/// </summary>
public sealed class RestoreDialog : Form
{
    private const int PreviewMaxDimension = 1400;

    private readonly IReadOnlyList<DamageFinding> _findings;
    private readonly RestoreOption?[] _chosen;
    private readonly ListView _list;
    private readonly ComboBox _method;
    private readonly PictureBox _preview;
    private readonly Label _caption;
    private readonly CheckBox _tint;
    private readonly Label _detail;
    private readonly CheckBox _recycle;
    private readonly Button _restore;
    private bool _filling;
    private int _previewRequest;

    /// <summary>The pictures ticked, each with the way chosen for it.</summary>
    public IReadOnlyList<(DamageFinding Finding, RestoreOption Option)> Chosen { get; private set; } = [];

    public bool RecycleOriginals => _recycle.Checked;

    public RestoreDialog(IReadOnlyList<DamageFinding> findings)
    {
        // Restorable first.
        _findings = findings
            .OrderByDescending(f => f.CanRestore)
            .ThenBy(f => f.File.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
        _chosen = _findings.Select(f => f.Options.FirstOrDefault()).ToArray();
        int restorable = _findings.Count(f => f.CanRestore);

        Text = "Restore Damaged Pictures";
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Font;
        AutoScaleDimensions = new SizeF(7F, 15F);
        ClientSize = new Size(1180, 680);
        MinimumSize = new Size(820, 480);

        var intro = new Label
        {
            Dock = DockStyle.Top,
            Height = 74,
            Padding = new Padding(10, 10, 10, 0),
            Text = $"{restorable:N0} of {_findings.Count:N0} damaged picture(s) can be restored. A restored copy is written beside the damaged file " +
                   "as name_restored.jpg, name_rebuilt.jpg or name_preview.jpg. The real picture data is copied, not re-compressed: the sound part alone, or the whole frame with " +
                   "any picture found after a gap put back in its place. Only the whole frame fills what is missing, and only from the small preview the camera stored. " +
                   "The damaged file itself is not changed.",
        };

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 134 };
        _detail = new Label
        {
            Location = new Point(10, 8),
            Size = new Size(bottom.Width - 20, 18),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            AutoEllipsis = true,
        };
        var methodLabel = new Label { Text = "Restore the selected picture as:", AutoSize = true, Location = new Point(10, 38) };
        _method = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Location = new Point(200, 34),
            Width = 560,
            Enabled = false,
        };
        _recycle = new CheckBox
        {
            Text = "Move each damaged file to the Recycle Bin once its restored copy is written",
            AutoSize = true,
            Location = new Point(12, 104),
        };
        var selectAll = new Button { Text = "Select &all", Location = new Point(10, 66), Size = new Size(96, 26) };
        var selectNone = new Button { Text = "Select &none", Location = new Point(112, 66), Size = new Size(96, 26) };
        _restore = new Button { DialogResult = DialogResult.OK, Size = new Size(170, 26), Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Size = new Size(80, 26), Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
        bottom.Controls.AddRange([_detail, methodLabel, _method, selectAll, selectNone, _recycle, _restore, cancel]);
        _method.Width = bottom.Width - _method.Left - 10;
        _method.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        cancel.Location = new Point(bottom.Width - 10 - cancel.Width, bottom.Height - 10 - cancel.Height);
        _restore.Location = new Point(cancel.Left - 8 - _restore.Width, cancel.Top);

        var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.None };

        _list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            CheckBoxes = true,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
            ShowItemToolTips = true,
        };
        _list.Columns.Add("File", 190);
        _list.Columns.Add("What is wrong", 330);
        _list.Columns.Add("Restored copy", 250);

        _filling = true;
        for (int i = 0; i < _findings.Count; i++)
        {
            var finding = _findings[i];
            var item = new ListViewItem(finding.File.RelativePath) { Tag = i, Checked = finding.CanRestore, ToolTipText = finding.Diagnosis };
            item.SubItems.Add(finding.Diagnosis);
            item.SubItems.Add(_chosen[i]?.Description ?? "Nothing can be restored");
            if (!finding.CanRestore)
            {
                item.ForeColor = SystemColors.GrayText;
            }
            _list.Items.Add(item);
        }
        _filling = false;

        _caption = new Label { Dock = DockStyle.Bottom, Height = 40, TextAlign = ContentAlignment.MiddleCenter, Padding = new Padding(6, 0, 6, 0) };
        _preview = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.FromArgb(40, 40, 40) };
        split.Panel1.Controls.Add(_list);
        split.Panel2.Controls.Add(_preview);
        split.Panel2.Controls.Add(_caption);
        _tint = new CheckBox
        {
            Dock = DockStyle.Bottom,
            Height = 26,
            Padding = new Padding(8, 0, 0, 0),
            Text = "Tint what was filled in (orange) and what was put back after a gap (blue)",
            Enabled = false,
        };
        split.Panel2.Controls.Add(_tint);

        Controls.Add(split);
        Controls.Add(bottom);
        Controls.Add(intro);
        AcceptButton = _restore;
        CancelButton = cancel;

        _list.ItemCheck += (_, e) =>
        {
            // A picture with nothing to restore cannot be ticked.
            if (!_filling && !_findings[e.Index].CanRestore)
            {
                e.NewValue = CheckState.Unchecked;
            }
        };
        _list.ItemChecked += (_, _) => UpdateRestoreButton();
        selectAll.Click += (_, _) => CheckAll(true);
        selectNone.Click += (_, _) => CheckAll(false);
        _list.KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.A)
            {
                CheckAll(true);
                e.Handled = e.SuppressKeyPress = true;
            }
        };
        _list.SelectedIndexChanged += (_, _) => ShowSelected();
        _method.SelectedIndexChanged += (_, _) => MethodChosen();
        _tint.CheckedChanged += (_, _) => LoadPreview();
        _restore.Click += (_, _) => Chosen = _list.CheckedItems.Cast<ListViewItem>()
            .Select(item => (int)item.Tag!)
            .Where(i => _chosen[i] is not null)
            .Select(i => (_findings[i], _chosen[i]!))
            .ToList();
        Shown += (_, _) =>
        {
            split.SplitterDistance = split.Width * 2 / 3;
            if (_list.Items.Count > 0)
            {
                _list.Items[0].Selected = true;
            }
            _list.Focus();
        };

        UpdateRestoreButton();
    }

    /// <summary>Ticks every picture that can be restored, or unticks them all.</summary>
    private void CheckAll(bool ticked)
    {
        _filling = true;
        _list.BeginUpdate();
        for (int i = 0; i < _list.Items.Count; i++)
        {
            _list.Items[i].Checked = ticked && _findings[(int)_list.Items[i].Tag!].CanRestore;
        }
        _list.EndUpdate();
        _filling = false;
        UpdateRestoreButton();
    }

    private void UpdateRestoreButton()
    {
        if (_filling)
        {
            return;
        }
        int count = _list.CheckedItems.Count;
        _restore.Text = count == 1 ? "Restore 1 picture" : $"Restore {count:N0} pictures";
        _restore.Enabled = count > 0;
    }

    private int SelectedIndex => _list.SelectedItems.Count == 1 ? (int)_list.SelectedItems[0].Tag! : -1;

    private void ShowSelected()
    {
        int index = SelectedIndex;
        _filling = true;
        _detail.Text = index >= 0 ? _findings[index].Diagnosis : "";
        _method.Items.Clear();
        if (index >= 0)
        {
            foreach (var option in _findings[index].Options)
            {
                _method.Items.Add(option.Description);
            }
            _method.SelectedIndex = _chosen[index] is { } chosen ? _findings[index].Options.ToList().IndexOf(chosen) : -1;
        }
        _method.Enabled = _method.Items.Count > 1;
        _filling = false;
        LoadPreview();
    }

    private void MethodChosen()
    {
        int index = SelectedIndex;
        if (_filling || index < 0 || _method.SelectedIndex < 0)
        {
            return;
        }
        _chosen[index] = _findings[index].Options[_method.SelectedIndex];
        _list.SelectedItems[0].SubItems[2].Text = _chosen[index]!.Description;
        LoadPreview();
    }

    /// <summary>Builds the restored copy of the selected picture in memory and shows it.</summary>
    private async void LoadPreview()
    {
        int request = ++_previewRequest;
        int index = SelectedIndex;
        SetPreview(null);
        if (index < 0)
        {
            _caption.Text = "";
            return;
        }

        var finding = _findings[index];
        if (_chosen[index] is not { } option)
        {
            _caption.Text = "Nothing in this file can be restored.";
            return;
        }

        _caption.Text = "Building the restored copy...";
        _tint.Enabled = option.Plan is not null;
        var tinted = _tint.Checked ? option.Plan : null;
        Bitmap? bitmap = null;
        string? error = null;
        try
        {
            bitmap = await Task.Run(() =>
            {
                var restored = DamageAnalyser.Build(File.ReadAllBytes(finding.File.Path), option);
                if (restored is null)
                {
                    return null;
                }
                using var decoded = ImageDecoder.Decode(restored, PreviewMaxDimension, out _, mark: tinted is null ? null : picture => DamageAnalyser.Tint(picture, tinted));
                return decoded is null ? null : ImageDecoder.ToBitmap(decoded);
            });
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        if (request != _previewRequest || IsDisposed)
        {
            bitmap?.Dispose();
            return;
        }
        SetPreview(bitmap);
        _caption.Text = bitmap is not null
            ? $"The restored copy: {option.Width:N0} x {option.Height:N0}"
            : error is not null ? $"Could not read the file: {error}" : "This copy would not open as a complete picture, so it will not be written.";
    }

    private void SetPreview(Bitmap? bitmap)
    {
        var old = _preview.Image;
        _preview.Image = bitmap;
        old?.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _previewRequest++;
            SetPreview(null);
        }
        base.Dispose(disposing);
    }
}
