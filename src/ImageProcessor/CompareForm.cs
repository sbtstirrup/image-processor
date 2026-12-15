using System.Drawing.Drawing2D;
using ImageProcessor.Imaging;
using ImageProcessor.Scanning;

namespace ImageProcessor;

/// <summary>One file to show in the compare view, with the caption to put under it.</summary>
public sealed record CompareItem(ImageFile File, string Caption, bool IsBest);

public enum CompareOutcome
{
    /// <summary>Closed without deciding anything.</summary>
    None,
    /// <summary>The files in <see cref="CompareForm.FilesToRemove"/> are to go to the Recycle Bin.</summary>
    Remove,
    /// <summary>Every file is wanted: the group should stop being flagged.</summary>
    KeepAll,
}

/// <summary>
/// Shows the members of a duplicate or similar-shot group side by side at full resolution.
/// Zooming or panning one picture moves them all to the same part of the frame, so the
/// same detail can be judged across every shot. Files are only marked here; the caller
/// acts on <see cref="Outcome"/> after the view closes.
/// </summary>
public sealed class CompareForm : Form
{
    /// <summary>More panes than this are too small to judge anything in.</summary>
    public const int MaxPanes = 8;
    private const int PanesPerRow = 4;
    private const double MaxZoom = 64;
    private const int VideoFrameSize = 1920;

    private readonly List<Pane> _panes = [];
    private readonly CancellationTokenSource _cts = new();
    private readonly Label _hint;
    private readonly Func<long, string> _formatSize;
    private int _focused;
    private bool _panning;
    private readonly int _columns;

    // The view every pane shares: zoom relative to "fit the pane" and the point of the
    // picture at the pane's centre, as a fraction of its width and height. Fractions, not
    // pixels, so copies of different resolutions still line up.
    private double _zoom = 1;
    private double _centreX = 0.5, _centreY = 0.5;

    public CompareOutcome Outcome { get; private set; }

    public IReadOnlyList<ImageFile> FilesToRemove { get; private set; } = [];

    public CompareForm(string groupName, IReadOnlyList<CompareItem> items, Func<long, string> formatSize, ImageFile? startWith = null)
    {
        _formatSize = formatSize;
        var shown = items.Take(MaxPanes).ToList();
        Text = $"Compare {groupName}" + (items.Count > shown.Count ? $" (first {shown.Count} of {items.Count})" : "");
        StartPosition = FormStartPosition.CenterParent;
        WindowState = FormWindowState.Maximized;
        MinimumSize = new Size(640, 400);
        ShowInTaskbar = false;
        MinimizeBox = false;
        KeyPreview = true;
        BackColor = Color.FromArgb(32, 32, 32);

        int rows = (shown.Count + PanesPerRow - 1) / PanesPerRow;
        int columns = (shown.Count + rows - 1) / rows;
        _columns = columns;
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = rows, ColumnCount = columns, Padding = new Padding(2) };
        for (int c = 0; c < columns; c++) table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
        for (int r = 0; r < rows; r++) table.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / rows));

        for (int i = 0; i < shown.Count; i++)
        {
            var pane = new Pane(this, shown[i], i) { Dock = DockStyle.Fill, Margin = new Padding(2) };
            _panes.Add(pane);
            table.Controls.Add(pane, i % columns, i / columns);
        }

        _hint = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 26,
            ForeColor = Color.Gainsboro,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(6, 0, 0, 0),
        };
        Controls.Add(table);
        Controls.Add(_hint);

        _focused = Math.Max(0, shown.FindIndex(i => i.File == startWith));
        UpdateHint();
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // One at a time, in order: the first pictures appear soonest and memory use stays flat.
        foreach (var pane in _panes)
        {
            Bitmap? bitmap = null;
            try
            {
                bitmap = await LoadAsync(pane.Item.File, _cts.Token);
            }
            catch (Exception)
            {
                // Cancelled or undecodable: the pane says so.
            }
            if (_cts.IsCancellationRequested || IsDisposed)
            {
                bitmap?.Dispose();
                return;
            }
            pane.SetImage(bitmap);
        }
    }

    private static async Task<Bitmap?> LoadAsync(ImageFile file, CancellationToken token)
    {
        if (file.IsVideo)
        {
            using var video = await VideoDecoder.GetFrameAsync(file.Path, 0.5, VideoFrameSize, token);
            return video is null ? null : ImageDecoder.ToBitmap(video.Frame);
        }
        return await Task.Run(() => ImageDecoder.DecodeToBitmap(file.Path, 0, token), token);
    }

    private Pane Picked => _panes[_focused];

    private void SetFocused(int index)
    {
        _focused = Math.Clamp(index, 0, _panes.Count - 1);
        UpdateHint();
        InvalidatePanes();
    }

    private void InvalidatePanes()
    {
        foreach (var pane in _panes)
        {
            pane.Invalidate();
        }
    }

    private void UpdateHint()
    {
        int marked = _panes.Count(p => p.Marked);
        _hint.Text = "Wheel or +/- zooms all, drag pans, double-click or 1 for actual pixels, 0 to fit.   "
            + "Left/Right picks a picture.   Delete marks it for the Recycle Bin, Enter "
            + (marked > 0 ? $"moves the {marked} marked" : "closes")
            + ".   F10 keeps only the picked one, F12 keeps all, Shift+Delete removes all, Esc cancels.";
    }

    // ---- Shared view ----

    private void SetView(double zoom, double centreX, double centreY)
    {
        _zoom = Math.Clamp(zoom, 1, MaxZoom);
        // At "fit" the whole picture is in view, so there is nowhere to pan to.
        _centreX = _zoom <= 1 ? 0.5 : Math.Clamp(centreX, 0, 1);
        _centreY = _zoom <= 1 ? 0.5 : Math.Clamp(centreY, 0, 1);
        InvalidatePanes();
    }

    /// <summary>Zooms by <paramref name="factor"/>, keeping the point of the picture under <paramref name="anchor"/> (in pane coordinates) where it is.</summary>
    private void ZoomAt(Pane pane, Point anchor, double factor)
    {
        if (!pane.TryGetScale(_zoom, out double scale, out Size image))
        {
            return;
        }
        double newZoom = Math.Clamp(_zoom * factor, 1, MaxZoom);
        double newScale = scale * newZoom / _zoom;
        double dx = anchor.X - pane.ClientSize.Width / 2.0;
        double dy = anchor.Y - pane.ClientSize.Height / 2.0;
        double pointX = _centreX + dx / (image.Width * scale);
        double pointY = _centreY + dy / (image.Height * scale);
        SetView(newZoom, pointX - dx / (image.Width * newScale), pointY - dy / (image.Height * newScale));
    }

    private void ZoomAtCentre(double factor)
    {
        var pane = Picked;
        ZoomAt(pane, new Point(pane.ClientSize.Width / 2, pane.ClientSize.Height / 2), factor);
    }

    /// <summary>Zooms so one pixel of the picked picture is one pixel on screen.</summary>
    private void ZoomToActualPixels(Pane pane, Point anchor)
    {
        if (pane.TryGetScale(_zoom, out double scale, out _))
        {
            ZoomAt(pane, anchor, 1 / scale);
        }
    }

    private void PanBy(Pane pane, int dx, int dy)
    {
        if (pane.TryGetScale(_zoom, out double scale, out Size image))
        {
            SetView(_zoom, _centreX - dx / (image.Width * scale), _centreY - dy / (image.Height * scale));
        }
    }

    // ---- Decisions ----

    private void ToggleMark()
    {
        Picked.Marked = !Picked.Marked;
        UpdateHint();
        Picked.Invalidate();
    }

    private void Finish(CompareOutcome outcome, IEnumerable<Pane> remove)
    {
        FilesToRemove = remove.Select(p => p.Item.File).ToList();
        Outcome = outcome == CompareOutcome.Remove && FilesToRemove.Count == 0 ? CompareOutcome.None : outcome;
        Close();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape:
                Finish(CompareOutcome.None, []);
                return true;
            case Keys.Enter:
                Finish(CompareOutcome.Remove, _panes.Where(p => p.Marked));
                return true;
            case Keys.F10:
                Finish(CompareOutcome.Remove, _panes.Where(p => p != Picked));
                return true;
            case Keys.F12:
                Finish(CompareOutcome.KeepAll, []);
                return true;
            case Keys.Shift | Keys.Delete:
                Finish(CompareOutcome.Remove, _panes);
                return true;
            case Keys.Delete:
                ToggleMark();
                return true;
            case Keys.Left:
                SetFocused(_focused - 1);
                return true;
            case Keys.Right:
                SetFocused(_focused + 1);
                return true;
            case Keys.Up:
                SetFocused(_focused >= _columns ? _focused - _columns : _focused);
                return true;
            case Keys.Down:
                SetFocused(_focused + _columns < _panes.Count ? _focused + _columns : _focused);
                return true;
            case Keys.Add or Keys.Oemplus:
                ZoomAtCentre(1.5);
                return true;
            case Keys.Subtract or Keys.OemMinus:
                ZoomAtCentre(1 / 1.5);
                return true;
            case Keys.D0 or Keys.NumPad0:
                SetView(1, 0.5, 0.5);
                return true;
            case Keys.D1 or Keys.NumPad1:
                ZoomToActualPixels(Picked, new Point(Picked.ClientSize.Width / 2, Picked.ClientSize.Height / 2));
                return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _cts.Cancel();
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cts.Cancel();
            foreach (var pane in _panes)
            {
                pane.SetImage(null);
            }
        }
        base.Dispose(disposing);
    }

    /// <summary>One picture: draws the shared view of its own bitmap and turns the mouse into view changes.</summary>
    private sealed class Pane : Control
    {
        private const int CaptionHeight = 40;
        private static readonly Color BestColor = Color.FromArgb(110, 220, 110);
        private static readonly Color MarkColor = Color.FromArgb(230, 70, 70);

        private readonly CompareForm _owner;
        private readonly int _index;
        private Bitmap? _image;
        private bool _loaded;
        private Point _dragFrom;
        private bool _dragging;

        public CompareItem Item { get; }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Marked { get; set; }

        public Pane(CompareForm owner, CompareItem item, int index)
        {
            _owner = owner;
            _index = index;
            Item = item;
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Color.FromArgb(20, 20, 20);
            Cursor = Cursors.SizeAll;
        }

        /// <summary>Takes ownership of <paramref name="image"/>; null means it could not be decoded (or is being let go).</summary>
        public void SetImage(Bitmap? image)
        {
            _image?.Dispose();
            _image = image;
            _loaded = true;
            if (!IsDisposed)
            {
                Invalidate();
            }
        }

        private Rectangle ImageArea => new(0, 0, ClientSize.Width, Math.Max(1, ClientSize.Height - CaptionHeight));

        /// <summary>Screen pixels per picture pixel at <paramref name="zoom"/>, and the picture's size. False until the picture has loaded.</summary>
        public bool TryGetScale(double zoom, out double scale, out Size image)
        {
            if (_image is null)
            {
                scale = 0;
                image = Size.Empty;
                return false;
            }
            var area = ImageArea;
            image = _image.Size;
            scale = Math.Min((double)area.Width / image.Width, (double)area.Height / image.Height) * zoom;
            return scale > 0;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var area = ImageArea;
            bool focused = _owner._focused == _index;

            if (_image is not null && TryGetScale(_owner._zoom, out double scale, out Size image))
            {
                // Where the whole picture would land, then only the part of it inside the pane is drawn.
                double left = area.Width / 2.0 - _owner._centreX * image.Width * scale;
                double top = area.Height / 2.0 - _owner._centreY * image.Height * scale;
                var whole = new RectangleF((float)left, (float)top, (float)(image.Width * scale), (float)(image.Height * scale));
                var visible = RectangleF.Intersect(whole, area);
                if (visible.Width > 0 && visible.Height > 0)
                {
                    var source = new RectangleF(
                        (float)((visible.X - left) / scale), (float)((visible.Y - top) / scale),
                        (float)(visible.Width / scale), (float)(visible.Height / scale));
                    // Enlarged, each picture pixel is shown as it is, with no smoothing to flatter a soft shot.
                    g.InterpolationMode = scale >= 1 ? InterpolationMode.NearestNeighbor
                        : _owner._panning ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBilinear;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(_image, visible, source, GraphicsUnit.Pixel);
                }
            }
            else
            {
                TextRenderer.DrawText(g, _loaded ? "No preview" : "Loading...", Font, area, Color.Gray,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }

            if (Marked)
            {
                using var veil = new SolidBrush(Color.FromArgb(110, MarkColor));
                g.FillRectangle(veil, area);
                using var big = new Font(Font.FontFamily, 16, FontStyle.Bold);
                TextRenderer.DrawText(g, "To Recycle Bin", big, area, Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }

            var caption = new Rectangle(0, area.Bottom, ClientSize.Width, CaptionHeight);
            using (var back = new SolidBrush(focused ? Color.FromArgb(0, 84, 153) : Color.FromArgb(45, 45, 45)))
            {
                g.FillRectangle(back, caption);
            }
            string details = _image is null ? "" : $"{_image.Width} x {_image.Height}, ";
            details += _owner._formatSize(Item.File.Length);
            if (_image is not null && TryGetScale(_owner._zoom, out double shownScale, out _))
            {
                details += $", shown at {shownScale:P0}";
            }
            const TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            using var bold = new Font(Font, FontStyle.Bold);
            var top2 = new Rectangle(caption.X, caption.Y + 2, caption.Width, CaptionHeight / 2 - 2);
            var bottom2 = new Rectangle(caption.X, caption.Y + CaptionHeight / 2, caption.Width, CaptionHeight / 2 - 2);
            TextRenderer.DrawText(g, Item.Caption, Item.IsBest ? bold : Font, top2, Marked ? Color.FromArgb(255, 160, 160) : Item.IsBest ? BestColor : Color.White, flags);
            TextRenderer.DrawText(g, details, Font, bottom2, Color.Gainsboro, flags);

            if (focused)
            {
                using var pen = new Pen(Color.FromArgb(0, 120, 215), 3);
                g.DrawRectangle(pen, 1, 1, ClientSize.Width - 3, ClientSize.Height - 3);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            _owner.SetFocused(_index);
            if (e.Button == MouseButtons.Left)
            {
                _dragging = true;
                _owner._panning = true; // every pane draws quickly, not finely, until the drag ends
                _dragFrom = e.Location;
                Capture = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging)
            {
                _owner.PanBy(this, e.X - _dragFrom.X, e.Y - _dragFrom.Y);
                _dragFrom = e.Location;
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragging)
            {
                _dragging = false;
                _owner._panning = false;
                Capture = false;
                _owner.InvalidatePanes(); // redraw at full quality now the drag is over
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left)
            {
                return;
            }
            if (_owner._zoom > 1)
            {
                _owner.SetView(1, 0.5, 0.5);
            }
            else
            {
                _owner.ZoomToActualPixels(this, e.Location);
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            _owner.ZoomAt(this, e.Location, Math.Pow(1.25, e.Delta / 120.0));
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            Focus(); // the wheel goes to the control with the focus
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _image?.Dispose();
                _image = null;
            }
            base.Dispose(disposing);
        }
    }
}
