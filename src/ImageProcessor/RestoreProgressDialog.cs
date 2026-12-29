using ImageProcessor.Analysis;
using ImageProcessor.Imaging;
using SkiaSharp;

namespace ImageProcessor;

/// <summary>
/// Restores the chosen pictures one at a time and shows each as it is done: the damaged file
/// as a viewer draws it on the left, the restored copy on the right. When all are done, the
/// pairs (the latest hundred) can be gone back through.
/// </summary>
public sealed class RestoreProgressDialog : Form
{
    private const int ShownMaxDimension = 1100;
    /// <summary>How many of the latest pairs are kept to go back through; each is a few hundred KB.</summary>
    private const int Kept = 100;

    /// <summary>One picture's before and after, kept small (as JPEG) so hundreds can be gone back through.</summary>
    private sealed record Pair(string Title, byte[]? Before, byte[]? After, byte[]? AfterTinted, string? Error);

    private readonly IReadOnlyList<(DamageFinding Finding, RestoreOption Option)> _chosen;
    private readonly Func<DamageFinding, RestoreOption, Task<string>> _restore;
    private readonly List<Pair> _pairs = [];
    private readonly Label _title;
    private readonly Label _beforeCaption;
    private readonly Label _afterCaption;
    private readonly PictureBox _before;
    private readonly PictureBox _after;
    private readonly ProgressBar _progress;
    private readonly Label _status;
    private readonly CheckBox _tint;
    private readonly Button _previous;
    private readonly Button _next;
    private readonly Button _close;
    private int _showing = -1;
    private bool _running;
    private bool _stop;

    /// <summary>Copies written.</summary>
    public int Written { get; private set; }
    public int Failed { get; private set; }
    /// <summary>The first failure, as "file: why".</summary>
    public string? FirstError { get; private set; }
    /// <summary>Stopped by the user before every picture was done.</summary>
    public bool Stopped => _stop;

    /// <param name="chosen">The pictures to restore, each with the way chosen for it.</param>
    /// <param name="restore">Writes one restored copy and returns its path, or throws.</param>
    public RestoreProgressDialog(IReadOnlyList<(DamageFinding Finding, RestoreOption Option)> chosen, Func<DamageFinding, RestoreOption, Task<string>> restore)
    {
        _chosen = chosen;
        _restore = restore;

        Text = "Restoring Pictures";
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Font;
        AutoScaleDimensions = new SizeF(7F, 15F);
        ClientSize = new Size(1240, 700);
        MinimumSize = new Size(760, 460);

        _title = new Label { Dock = DockStyle.Top, Height = 44, Padding = new Padding(10, 8, 10, 0), AutoEllipsis = true };

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 76 };
        _progress = new ProgressBar { Location = new Point(10, 8), Height = 14, Maximum = Math.Max(1, chosen.Count), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
        _status = new Label { Location = new Point(10, 28), AutoSize = true };
        _tint = new CheckBox { Text = "Tint what was filled in (orange) and what was put back after a gap (blue)", AutoSize = true, Location = new Point(12, 48) };
        _previous = new Button { Text = "< &Previous", Size = new Size(96, 26), Enabled = false, Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
        _next = new Button { Text = "&Next >", Size = new Size(96, 26), Enabled = false, Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
        _close = new Button { Text = "Stop", Size = new Size(96, 26), Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
        bottom.Controls.AddRange([_progress, _status, _tint, _previous, _next, _close]);
        _progress.Width = bottom.Width - 20;
        _close.Location = new Point(bottom.Width - 10 - _close.Width, bottom.Height - 10 - _close.Height);
        _next.Location = new Point(_close.Left - 20 - _next.Width, _close.Top);
        _previous.Location = new Point(_next.Left - 6 - _previous.Width, _close.Top);

        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Padding = new Padding(6, 0, 6, 0) };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _beforeCaption = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Text = "Before: the damaged file" };
        _afterCaption = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Text = "After: the restored copy" };
        _before = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.FromArgb(40, 40, 40), Margin = new Padding(3) };
        _after = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.FromArgb(40, 40, 40), Margin = new Padding(3) };
        table.Controls.Add(_beforeCaption, 0, 0);
        table.Controls.Add(_afterCaption, 1, 0);
        table.Controls.Add(_before, 0, 1);
        table.Controls.Add(_after, 1, 1);

        Controls.Add(table);
        Controls.Add(bottom);
        Controls.Add(_title);

        _previous.Click += (_, _) => Show(_showing - 1);
        _next.Click += (_, _) => Show(_showing + 1);
        _tint.CheckedChanged += (_, _) => Show(_showing);
        _close.Click += (_, _) =>
        {
            if (_running)
            {
                RequestStop();
            }
            else
            {
                Close();
            }
        };
        Shown += async (_, _) => await RunAsync();
    }

    private void RequestStop()
    {
        _stop = true;
        _close.Enabled = false;
        _status.Text = "Stopping after this picture...";
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_running)
        {
            // Not in the middle of a file: finish the one in hand, then stop.
            e.Cancel = true;
            RequestStop();
        }
        base.OnFormClosing(e);
    }

    private async Task RunAsync()
    {
        _running = true;
        for (int i = 0; i < _chosen.Count && !_stop; i++)
        {
            var (finding, option) = _chosen[i];
            string title = $"{i + 1:N0} of {_chosen.Count:N0}: {finding.File.RelativePath}\n{option.Description}";
            _title.Text = title;
            _status.Text = $"Restoring {Path.GetFileName(finding.File.Path)}...";

            // The damaged file first, while it is still there to read.
            byte[]? before = await Task.Run(() => Shrunk(() => File.ReadAllBytes(finding.File.Path), null));
            SetPictures(before, null);
            _beforeCaption.Text = before is null ? "Before: the damaged file does not open at all" : "Before: the damaged file";
            _afterCaption.Text = "After: working...";

            byte[]? after = null, tinted = null;
            string? error = null;
            try
            {
                string path = await _restore(finding, option);
                Written++;
                (after, tinted) = await Task.Run(() =>
                {
                    byte[] written = File.ReadAllBytes(path);
                    return (Shrunk(() => written, null), option.Plan is null ? null : Shrunk(() => written, option.Plan));
                });
            }
            catch (Exception ex)
            {
                Failed++;
                error = ex.Message;
                FirstError ??= $"{finding.File.RelativePath}: {ex.Message}";
            }

            _pairs.Add(new Pair(title, before, after, tinted, error));
            if (_pairs.Count > Kept)
            {
                _pairs.RemoveAt(0);
            }
            _progress.Value = Math.Min(_progress.Maximum, i + 1);
            if (IsDisposed)
            {
                return;
            }
            Show(_pairs.Count - 1);
        }

        _running = false;
        _close.Text = "Close";
        _close.Enabled = true;
        AcceptButton = _close;
        CancelButton = _close;
        _status.Text = $"Restored {Written:N0} of {_chosen.Count:N0} picture(s)."
            + (Failed > 0 ? $" {Failed:N0} failed." : "")
            + (_stop ? " Stopped before finishing." : "")
            + (_pairs.Count > 1 ? (Written + Failed > _pairs.Count ? $" Previous and Next go back through the last {_pairs.Count:N0}." : " Previous and Next go back through them.") : "");
        Show(_showing);
    }

    /// <summary>The picture in <paramref name="read"/>, small, as JPEG; null if it does not open.</summary>
    private static byte[]? Shrunk(Func<byte[]> read, JpegRebuildPlan? tint)
    {
        try
        {
            using var bitmap = ImageDecoder.Decode(read(), ShownMaxDimension, out _, mark: tint is null ? null : picture => DamageAnalyser.Tint(picture, tint));
            if (bitmap is null)
            {
                return null;
            }
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 88);
            return encoded?.ToArray();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void Show(int index)
    {
        if (index < 0 || index >= _pairs.Count)
        {
            return;
        }
        _showing = index;
        var pair = _pairs[index];
        _title.Text = pair.Title;
        SetPictures(pair.Before, _tint.Checked && pair.AfterTinted is not null ? pair.AfterTinted : pair.After);
        _beforeCaption.Text = pair.Before is null ? "Before: the damaged file does not open at all" : "Before: the damaged file";
        _afterCaption.Text = pair.Error is not null ? $"After: failed ({pair.Error})"
            : pair.After is null ? "After: written, but could not be shown"
            : "After: the restored copy";
        _previous.Enabled = !_running && index > 0;
        _next.Enabled = !_running && index < _pairs.Count - 1;
    }

    private void SetPictures(byte[]? before, byte[]? after)
    {
        Set(_before, before);
        Set(_after, after);
    }

    private static void Set(PictureBox box, byte[]? jpeg)
    {
        var old = box.Image;
        Image? image = null;
        if (jpeg is not null)
        {
            try
            {
                using var stream = new MemoryStream(jpeg);
                using var loaded = Image.FromStream(stream);
                image = new Bitmap(loaded); // a copy, so the stream can go
            }
            catch (Exception)
            {
                image = null;
            }
        }
        box.Image = image;
        old?.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SetPictures(null, null);
        }
        base.Dispose(disposing);
    }
}
