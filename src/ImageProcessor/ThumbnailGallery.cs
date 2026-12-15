using ImageProcessor.Imaging;
using ImageProcessor.Scanning;

namespace ImageProcessor;

/// <summary>
/// A multi-select grid of large thumbnails for a set of files. It is a tile-view list drawn
/// by this class, because a tile has no size limit where an ImageList stops at 256 px.
/// Thumbnails are decoded in the background and held at display size.
/// </summary>
public sealed class ThumbnailGallery : ListView
{
    private const int TilePadding = 8;
    private const int LabelHeight = 22;
    private const int Workers = 4;
    private static readonly Color HighlightColor = Color.FromArgb(60, 170, 60);
    private static readonly Color HighlightTextColor = Color.FromArgb(0, 90, 0);
    private Font? _boldFont;

    private readonly Size _box;
    private readonly Dictionary<ImageFile, ListViewItem> _items = [];
    /// <summary>Thumbnails by file path. Null marks a file that could not be decoded.</summary>
    private readonly Dictionary<string, Bitmap?> _thumbnails = [];
    private readonly Dictionary<string, ListViewGroup> _groups = [];
    private readonly HashSet<ImageFile> _highlighted = [];
    private readonly Queue<(ImageFile File, ListViewItem Item)> _queue = new();
    private CancellationTokenSource _cts = new();
    private int _workers;

    /// <param name="box">The box each thumbnail is fitted into, in pixels.</param>
    public ThumbnailGallery(Size box)
    {
        _box = box;
        Dock = DockStyle.Fill;
        HideSelection = false;
        MultiSelect = true;
        OwnerDraw = true;
        ShowItemToolTips = true;
        View = View.Tile;
        TileSize = new Size(box.Width + 2 * TilePadding, box.Height + 2 * TilePadding + LabelHeight);
        // Owner-drawn tiles flicker as the mouse moves unless the list is double-buffered.
        DoubleBuffered = true;
    }

    public IReadOnlyList<ImageFile> SelectedFiles =>
        SelectedItems.Cast<ListViewItem>().Select(i => (ImageFile)i.Tag!).ToList();

    /// <summary>Forgets every file and thumbnail; used when a different folder is loaded.</summary>
    public void Reset()
    {
        _cts.Cancel();
        _cts = new CancellationTokenSource();
        _queue.Clear();
        _items.Clear();
        _highlighted.Clear();
        _groups.Clear();
        Items.Clear();
        Groups.Clear();
        foreach (var thumbnail in _thumbnails.Values)
        {
            thumbnail?.Dispose();
        }
        _thumbnails.Clear();
    }

    /// <summary>
    /// Brings the grid in line with <paramref name="wanted"/>, in that order: drops files no
    /// longer in it, adds new ones and queues their thumbnails, and refreshes every label.
    /// With <paramref name="group"/> the tiles are shown in sections, one per distinct key.
    /// <paramref name="highlight"/> marks the tiles to frame as the pick of their group.
    /// </summary>
    public void Sync(
        IReadOnlyList<ImageFile> wanted,
        Func<ImageFile, string> label,
        Func<ImageFile, string> toolTip,
        Func<ImageFile, (string Key, string Header)>? group = null,
        Func<ImageFile, bool>? highlight = null)
    {
        var wantedSet = wanted.ToHashSet();
        _highlighted.Clear();

        BeginUpdate();
        foreach (var (file, item) in _items.Where(kv => !wantedSet.Contains(kv.Key)).ToList())
        {
            item.Remove();
            _items.Remove(file);
            if (_thumbnails.Remove(file.Path, out var thumbnail))
            {
                thumbnail?.Dispose();
            }
        }

        var ordered = new List<ListViewItem>(wanted.Count);
        foreach (var file in wanted)
        {
            if (!_items.TryGetValue(file, out var item))
            {
                item = new ListViewItem { Tag = file, ToolTipText = toolTip(file) };
                if (!_thumbnails.ContainsKey(file.Path))
                {
                    _queue.Enqueue((file, item));
                }
                _items.Add(file, item);
            }
            ordered.Add(item);
        }

        // Re-add everything only when the order or membership changed, so a plain refresh
        // keeps the selection and scroll position.
        if (!Items.Cast<ListViewItem>().SequenceEqual(ordered))
        {
            Items.Clear();
            Groups.Clear();
            _groups.Clear();
            Items.AddRange(ordered.ToArray());
        }

        ShowGroups = group is not null;
        foreach (var item in ordered)
        {
            var file = (ImageFile)item.Tag!;
            string text = label(file);
            if (item.Text != text)
            {
                item.Text = text;
            }
            if (highlight?.Invoke(file) == true)
            {
                _highlighted.Add(file);
            }
            if (group is not null)
            {
                var (key, header) = group(file);
                if (!_groups.TryGetValue(key, out var listGroup))
                {
                    listGroup = new ListViewGroup(header);
                    _groups.Add(key, listGroup);
                    Groups.Add(listGroup);
                }
                if (listGroup.Header != header)
                {
                    listGroup.Header = header;
                }
                if (item.Group != listGroup)
                {
                    item.Group = listGroup;
                }
            }
        }

        foreach (var (key, listGroup) in _groups.Where(kv => kv.Value.Items.Count == 0).ToList())
        {
            Groups.Remove(listGroup);
            _groups.Remove(key);
        }
        EndUpdate();
        Invalidate();

        for (int i = _workers; i < Workers && i < _queue.Count; i++)
        {
            RunWorker();
        }
    }

    /// <summary>
    /// Selects every tile except the highlighted ones (the pick of each group) and takes the
    /// focus. Returns how many were selected.
    /// </summary>
    public int SelectAllButHighlighted()
    {
        int count = 0;
        BeginUpdate();
        foreach (ListViewItem item in Items)
        {
            bool select = !_highlighted.Contains((ImageFile)item.Tag!);
            item.Selected = select;
            if (select)
            {
                count++;
            }
        }
        EndUpdate();
        Focus();
        return count;
    }

    /// <summary>Selects the tile at <paramref name="index"/> (or the last one) and takes the focus.</summary>
    public void SelectAt(int index)
    {
        if (Items.Count == 0)
        {
            return;
        }
        var item = Items[Math.Min(index, Items.Count - 1)];
        item.Selected = true;
        item.Focused = true;
        item.EnsureVisible();
        Focus();
    }

    /// <summary>Decodes queued thumbnails off the UI thread, one at a time per worker, until the queue is empty.</summary>
    private async void RunWorker()
    {
        var token = _cts.Token;
        var box = _box;
        _workers++;
        try
        {
            while (!token.IsCancellationRequested && _queue.TryDequeue(out var entry))
            {
                if (entry.Item.ListView is null)
                {
                    continue; // removed before its turn came
                }

                string path = entry.File.Path;
                int longest = Math.Max(box.Width, box.Height);
                Bitmap? thumbnail;
                if (entry.File.IsVideo)
                {
                    // Videos show their middle frame, as the preview does.
                    try
                    {
                        using var video = await VideoDecoder.GetFrameAsync(path, 0.5, longest, token);
                        thumbnail = video is null ? null : Fit(ImageDecoder.ToBitmap(video.Frame), box);
                    }
                    catch (Exception)
                    {
                        thumbnail = null;
                    }
                }
                else
                {
                    thumbnail = await Task.Run(() =>
                    {
                        try
                        {
                            var decoded = ImageDecoder.DecodeToBitmap(path, longest, token);
                            return decoded is null ? null : Fit(decoded, box);
                        }
                        catch (Exception)
                        {
                            return null;
                        }
                    });
                }

                // Dropped if the folder changed, the file went, or another worker got there first.
                if (token.IsCancellationRequested || entry.Item.ListView is null || _thumbnails.ContainsKey(path))
                {
                    thumbnail?.Dispose();
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }
                    continue;
                }

                _thumbnails[path] = thumbnail;
                Invalidate(entry.Item.Bounds);
            }
        }
        catch (Exception)
        {
            // A thumbnail that cannot be made just stays blank.
        }
        finally
        {
            _workers--;
        }
    }

    /// <summary>
    /// Shrinks <paramref name="source"/> to fit <paramref name="box"/>, keeping its shape, so
    /// drawing a tile is a plain copy. Takes ownership of <paramref name="source"/>.
    /// </summary>
    private static Bitmap Fit(Bitmap source, Size box)
    {
        double scale = Math.Min((double)box.Width / source.Width, (double)box.Height / source.Height);
        if (scale >= 1.0)
        {
            return source;
        }

        int width = Math.Max(1, (int)Math.Round(source.Width * scale));
        int height = Math.Max(1, (int)Math.Round(source.Height * scale));
        var fitted = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using (var graphics = Graphics.FromImage(fitted))
        {
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            graphics.DrawImage(source, 0, 0, width, height);
        }
        source.Dispose();
        return fitted;
    }

    protected override void OnDrawItem(DrawListViewItemEventArgs e)
    {
        var file = (ImageFile)e.Item.Tag!;
        var bounds = e.Bounds;
        bool selected = e.Item.Selected;

        using (var back = new SolidBrush(selected ? SystemColors.Highlight : BackColor))
        {
            e.Graphics.FillRectangle(back, bounds);
        }

        var imageArea = new Rectangle(bounds.X + TilePadding, bounds.Y + TilePadding, _box.Width, _box.Height);
        const TextFormatFlags centred = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
            | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        if (_thumbnails.TryGetValue(file.Path, out var thumbnail) && thumbnail is not null)
        {
            e.Graphics.DrawImageUnscaled(thumbnail,
                imageArea.X + (_box.Width - thumbnail.Width) / 2,
                imageArea.Y + (_box.Height - thumbnail.Height) / 2);
        }
        else
        {
            string placeholder = _thumbnails.ContainsKey(file.Path) ? "No preview" : "Loading...";
            TextRenderer.DrawText(e.Graphics, placeholder, Font, imageArea,
                selected ? SystemColors.HighlightText : SystemColors.GrayText, centred);
        }

        bool highlighted = _highlighted.Contains(file);
        if (highlighted)
        {
            // A green frame just inside the tile, clear of the selection colour.
            using var pen = new Pen(HighlightColor, 3);
            e.Graphics.DrawRectangle(pen, Rectangle.Inflate(bounds, -3, -3));
        }

        var labelArea = new Rectangle(imageArea.X, imageArea.Bottom + 2, _box.Width, LabelHeight);
        TextRenderer.DrawText(e.Graphics, e.Item.Text, highlighted ? (_boldFont ??= new Font(Font, FontStyle.Bold)) : Font, labelArea,
            selected ? SystemColors.HighlightText : highlighted ? HighlightTextColor : ForeColor, centred);

        if (e.Item.Focused && Focused)
        {
            ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(bounds, -2, -2));
        }

        base.OnDrawItem(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyData == (Keys.Control | Keys.A))
        {
            BeginUpdate();
            foreach (ListViewItem item in Items)
            {
                item.Selected = true;
            }
            EndUpdate();
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cts.Cancel();
            _boldFont?.Dispose();
            foreach (var thumbnail in _thumbnails.Values)
            {
                thumbnail?.Dispose();
            }
            _thumbnails.Clear();
        }
        base.Dispose(disposing);
    }
}
