using ImageProcessor.Analysis;
using ImageProcessor.Imaging;
using ImageProcessor.Organising;
using ImageProcessor.Scanning;

namespace ImageProcessor;

public partial class MainForm : Form
{
    /// <summary>Longest side of the decoded preview. Keeps large photos cheap to show.</summary>
    private const int PreviewMaxDimension = 2048;

    private static readonly Color BestBackColor = Color.FromArgb(220, 245, 220);
    private static readonly Color BestForeColor = Color.FromArgb(0, 90, 0);
    private static readonly Color BlurryBackColor = Color.FromArgb(255, 228, 220);
    private static readonly Color BlurryForeColor = Color.FromArgb(140, 40, 0);
    private static readonly Color ScreenshotBackColor = Color.FromArgb(226, 232, 255);
    private static readonly Color ScreenshotForeColor = Color.FromArgb(30, 50, 140);
    private static readonly Color UnreadableBackColor = Color.FromArgb(232, 232, 232);
    private static readonly Color UnreadableForeColor = Color.FromArgb(90, 90, 90);
    private static readonly Color LivePhotoBackColor = Color.FromArgb(255, 243, 205);
    private static readonly Color LivePhotoForeColor = Color.FromArgb(120, 80, 0);
    private static readonly Color SimilarShotBackColor = Color.FromArgb(240, 230, 250);
    private static readonly Color SimilarShotForeColor = Color.FromArgb(90, 40, 140);

    private readonly AppSettings _settings = AppSettings.Load();
    private readonly List<ImageFile> _files = [];
    private readonly string? _initialFolder;

    private DuplicateReport? _duplicates;
    private SimilarShotReport? _similarShots;
    private BlurReport? _blur;
    private ScreenshotReport? _screenshots;
    private ReadabilityReport? _readability;
    private LivePhotoReport? _livePhotos;
    private Font? _bestFont;

    private string? _currentFolder;
    private bool _runningAll;
    private CancellationTokenSource? _operationCts;
    private CancellationTokenSource? _previewCts;

    public MainForm(string? initialFolder = null)
    {
        _initialFolder = initialFolder;
        InitializeComponent();
        screenshotListView.TileSize = new Size(
            ThumbnailWidth + 2 * ThumbnailPadding,
            ThumbnailHeight + 2 * ThumbnailPadding + ThumbnailLabelHeight);
        // Owner-drawn tiles flicker as the mouse moves unless the list is double-buffered.
        typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?.SetValue(screenshotListView, true);
        UpdateCommandState();
    }

    private bool IsBusy => _operationCts is not null;

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);

        // Give the preview a third of the window; the split then scales with the window.
        splitContainer.SplitterDistance = splitContainer.Width * 2 / 3;

        if (_initialFolder is not null)
        {
            await LoadFolderAsync(_initialFolder);
        }
    }

    private async void BrowseButton_Click(object? sender, EventArgs e)
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Select the folder containing your photos",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false
        };

        if (!string.IsNullOrEmpty(_currentFolder))
        {
            dialog.InitialDirectory = _currentFolder;
        }

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            await LoadFolderAsync(dialog.SelectedPath);
        }
    }

    private void CancelButton_Click(object? sender, EventArgs e) => _operationCts?.Cancel();

    private async void DeleteMenuItem_Click(object? sender, EventArgs e)
    {
        if (OnScreenshotsTab)
        {
            await DeleteSelectedScreenshotsAsync();
        }
        else
        {
            DeleteSelected();
        }
    }

    // ---- Screenshots tab: every flagged screenshot as a large thumbnail, multi-selectable ----

    /// <summary>The box a thumbnail is fitted into. Portrait, because most screenshots come from a phone.</summary>
    private const int ThumbnailWidth = 300;
    private const int ThumbnailHeight = 500;
    private const int ThumbnailPadding = 8;
    private const int ThumbnailLabelHeight = 22;
    private const int ThumbnailWorkers = 4;

    private readonly Dictionary<ImageFile, ListViewItem> _screenshotItems = [];
    /// <summary>Thumbnails by file path, already at display size. Null marks a file that could not be decoded.</summary>
    private readonly Dictionary<string, Bitmap?> _thumbnails = [];
    private readonly Queue<(ImageFile File, ListViewItem Item)> _thumbnailQueue = new();
    private CancellationTokenSource _thumbnailCts = new();
    private int _thumbnailWorkers;
    private bool _screenshotTabStale;

    private bool OnScreenshotsTab => viewTabControl.SelectedTab == screenshotsTabPage;

    private void ViewTabControl_SelectedIndexChanged(object? sender, EventArgs e)
    {
        if (OnScreenshotsTab)
        {
            if (_screenshotTabStale)
            {
                SyncScreenshotTab();
            }
            DescribeScreenshotSelection();
        }
        UpdateCommandState();
    }

    /// <summary>Forgets every thumbnail; used when a different folder is loaded.</summary>
    private void ResetScreenshotTab()
    {
        _thumbnailCts.Cancel();
        _thumbnailCts = new CancellationTokenSource();
        _thumbnailQueue.Clear();
        _screenshotItems.Clear();
        screenshotListView.Items.Clear();
        foreach (var thumbnail in _thumbnails.Values)
        {
            thumbnail?.Dispose();
        }
        _thumbnails.Clear();
    }

    /// <summary>Updates the tab caption, and its thumbnails too when the tab is showing (otherwise on next visit).</summary>
    private void UpdateScreenshotTab()
    {
        var screenshots = _screenshots;
        screenshotsTabPage.Text = screenshots is null
            ? "Screenshots"
            : $"Screenshots ({_files.Count(f => screenshots.IsScreenshot(f)):N0})";

        if (OnScreenshotsTab)
        {
            SyncScreenshotTab();
        }
        else
        {
            _screenshotTabStale = true;
        }
    }

    /// <summary>
    /// Brings the thumbnail list in line with the current screenshot results: drops files that
    /// are gone or no longer flagged, appends new ones and queues their thumbnails.
    /// </summary>
    private void SyncScreenshotTab()
    {
        _screenshotTabStale = false;
        var screenshots = _screenshots;
        var wanted = screenshots is null ? [] : _files.Where(f => screenshots.IsScreenshot(f)).ToList();
        var wantedSet = wanted.ToHashSet();

        screenshotListView.BeginUpdate();
        foreach (var (file, item) in _screenshotItems.Where(kv => !wantedSet.Contains(kv.Key)).ToList())
        {
            item.Remove();
            _screenshotItems.Remove(file);
            if (_thumbnails.Remove(file.Path, out var thumbnail))
            {
                thumbnail?.Dispose();
            }
        }

        foreach (var file in wanted)
        {
            if (_screenshotItems.ContainsKey(file))
            {
                continue;
            }

            var item = new ListViewItem(Path.GetFileName(file.Path))
            {
                Tag = file,
                ToolTipText = $"{file.RelativePath} ({FormatSize(file.Length)})",
            };
            if (!_thumbnails.ContainsKey(file.Path))
            {
                _thumbnailQueue.Enqueue((file, item));
            }
            _screenshotItems.Add(file, item);
            screenshotListView.Items.Add(item);
        }
        screenshotListView.EndUpdate();

        for (int i = _thumbnailWorkers; i < ThumbnailWorkers && i < _thumbnailQueue.Count; i++)
        {
            RunThumbnailWorker();
        }
    }

    /// <summary>Decodes queued thumbnails off the UI thread, one at a time per worker, until the queue is empty.</summary>
    private async void RunThumbnailWorker()
    {
        var token = _thumbnailCts.Token;
        _thumbnailWorkers++;
        try
        {
            while (!token.IsCancellationRequested && _thumbnailQueue.TryDequeue(out var entry))
            {
                if (entry.Item.ListView is null)
                {
                    continue; // removed before its turn came
                }

                string path = entry.File.Path;
                var thumbnail = await Task.Run(() =>
                {
                    try
                    {
                        var decoded = ImageDecoder.DecodeToBitmap(path, Math.Max(ThumbnailWidth, ThumbnailHeight), token);
                        return decoded is null ? null : FitThumbnail(decoded);
                    }
                    catch (Exception)
                    {
                        return null;
                    }
                });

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
                screenshotListView.Invalidate(entry.Item.Bounds);
            }
        }
        catch (Exception)
        {
            // A thumbnail that cannot be made just stays blank.
        }
        finally
        {
            _thumbnailWorkers--;
        }
    }

    /// <summary>
    /// Shrinks <paramref name="source"/> to fit the thumbnail box, keeping its shape, so drawing
    /// a tile is a plain copy. Takes ownership of <paramref name="source"/>.
    /// </summary>
    private static Bitmap FitThumbnail(Bitmap source)
    {
        double scale = Math.Min((double)ThumbnailWidth / source.Width, (double)ThumbnailHeight / source.Height);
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

    private void ScreenshotListView_DrawItem(object? sender, DrawListViewItemEventArgs e)
    {
        var file = (ImageFile)e.Item.Tag!;
        var bounds = e.Bounds;
        bool selected = e.Item.Selected;

        using (var back = new SolidBrush(selected ? SystemColors.Highlight : screenshotListView.BackColor))
        {
            e.Graphics.FillRectangle(back, bounds);
        }

        var imageArea = new Rectangle(bounds.X + ThumbnailPadding, bounds.Y + ThumbnailPadding, ThumbnailWidth, ThumbnailHeight);
        const TextFormatFlags centred = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
            | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        if (_thumbnails.TryGetValue(file.Path, out var thumbnail) && thumbnail is not null)
        {
            e.Graphics.DrawImageUnscaled(thumbnail,
                imageArea.X + (ThumbnailWidth - thumbnail.Width) / 2,
                imageArea.Y + (ThumbnailHeight - thumbnail.Height) / 2);
        }
        else
        {
            string placeholder = _thumbnails.ContainsKey(file.Path) ? "No preview" : "Loading...";
            TextRenderer.DrawText(e.Graphics, placeholder, screenshotListView.Font, imageArea,
                selected ? SystemColors.HighlightText : SystemColors.GrayText, centred);
        }

        var labelArea = new Rectangle(imageArea.X, imageArea.Bottom + 2, ThumbnailWidth, ThumbnailLabelHeight);
        TextRenderer.DrawText(e.Graphics, e.Item.Text, screenshotListView.Font, labelArea,
            selected ? SystemColors.HighlightText : screenshotListView.ForeColor, centred);

        if (e.Item.Focused && screenshotListView.Focused)
        {
            ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(bounds, -2, -2));
        }
    }

    private void ScreenshotListView_SelectedIndexChanged(object? sender, EventArgs e)
    {
        UpdateCommandState();
        DescribeScreenshotSelection();
    }

    private void DescribeScreenshotSelection()
    {
        if (IsBusy || _runningAll)
        {
            return; // the status line is showing progress
        }

        int selected = screenshotListView.SelectedItems.Count;
        if (selected > 0)
        {
            long bytes = screenshotListView.SelectedItems.Cast<ListViewItem>().Sum(i => ((ImageFile)i.Tag!).Length);
            statusLabel.Text = $"{selected:N0} screenshot(s) selected ({FormatSize(bytes)}). Press Delete to move them to the Recycle Bin.";
        }
        else if (_screenshots is null)
        {
            statusLabel.Text = "Screenshots appear here once the screenshot analysis has run.";
        }
        else
        {
            statusLabel.Text = $"{screenshotListView.Items.Count:N0} screenshot(s). Select with Ctrl or Shift click (Ctrl+A for all) and press Delete; double-click one to open it in the Files tab.";
        }
    }

    private void ScreenshotListView_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyData == (Keys.Control | Keys.A))
        {
            screenshotListView.BeginUpdate();
            foreach (ListViewItem item in screenshotListView.Items)
            {
                item.Selected = true;
            }
            screenshotListView.EndUpdate();
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
    }

    /// <summary>Opens the double-clicked screenshot in the Files tab, where it is previewed at full size.</summary>
    private void ScreenshotListView_ItemActivate(object? sender, EventArgs e)
    {
        if (screenshotListView.SelectedItems.Count == 0)
        {
            return;
        }

        var file = (ImageFile)screenshotListView.SelectedItems[0].Tag!;
        var target = imageListView.Items.Cast<ListViewItem>().FirstOrDefault(i => ReferenceEquals(i.Tag, file));
        if (target is null)
        {
            return;
        }

        viewTabControl.SelectedTab = filesTabPage;
        target.Selected = true;
        target.Focused = true;
        target.EnsureVisible();
        imageListView.Focus();
    }

    /// <summary>
    /// Moves the selected thumbnails' files to the Recycle Bin. One file goes straight away,
    /// like Delete in the Files tab; several ask first.
    /// </summary>
    private async Task DeleteSelectedScreenshotsAsync()
    {
        if (IsBusy || _runningAll || screenshotListView.SelectedItems.Count == 0)
        {
            return;
        }

        var files = screenshotListView.SelectedItems.Cast<ListViewItem>().Select(i => (ImageFile)i.Tag!).ToList();
        int index = screenshotListView.SelectedIndices.Cast<int>().Min();

        if (files.Count == 1)
        {
            var file = files[0];
            try
            {
                RecycleFile(file.Path);
            }
            catch (Exception ex)
            {
                statusLabel.Text = $"Could not delete {file.RelativePath}: {ex.Message}";
                return;
            }

            _files.Remove(file);
            RemoveFromReports(file);
            RefreshList();
            statusLabel.Text = $"Moved {file.RelativePath} to the Recycle Bin. {screenshotListView.Items.Count:N0} screenshot(s) remaining.";
        }
        else if (!await RemoveFilesAsync(files, "selected screenshots",
            "Only the screenshots you selected are moved.", defaultOk: true))
        {
            return;
        }

        if (screenshotListView.Items.Count > 0)
        {
            // Selecting the next thumbnail rewrites the status line; keep the result message instead.
            string result = statusLabel.Text ?? "";
            var next = screenshotListView.Items[Math.Min(index, screenshotListView.Items.Count - 1)];
            next.Selected = true;
            next.Focused = true;
            next.EnsureVisible();
            screenshotListView.Focus();
            statusLabel.Text = result;
        }
        UpdateCommandState();
    }

    /// <summary>Sends the selected image to the Recycle Bin and selects the next one.</summary>
    private void DeleteSelected()
    {
        if (IsBusy || _runningAll || imageListView.SelectedItems.Count == 0)
        {
            return;
        }

        var item = imageListView.SelectedItems[0];
        var file = (ImageFile)item.Tag!;
        int index = item.Index;

        _previewCts?.Cancel();
        ClearPreview();

        try
        {
            RecycleFile(file.Path);
        }
        catch (Exception ex)
        {
            statusLabel.Text = $"Could not delete {file.RelativePath}: {ex.Message}";
            return;
        }

        _files.Remove(file);
        RemoveFromReports(file);
        RefreshList();

        if (imageListView.Items.Count > 0)
        {
            var next = imageListView.Items[Math.Min(index, imageListView.Items.Count - 1)];
            next.Selected = true;
            next.Focused = true;
            next.EnsureVisible();
        }

        statusLabel.Text = $"Moved {file.RelativePath} to the Recycle Bin. {_files.Count:N0} image(s) remaining.";
        UpdateCommandState();
    }

    private void OnlyFlaggedCheckBox_CheckedChanged(object? sender, EventArgs e) => RefreshList();

    private async Task LoadFolderAsync(string folder)
    {
        _operationCts?.Cancel();
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        _operationCts = cts;

        _currentFolder = folder;
        folderTextBox.Text = folder;
        _files.Clear();
        _duplicates = null;
        _similarShots = null;
        ResetScreenshotTab();
        _blur = null;
        _screenshots = null;
        _readability = null;
        _livePhotos = null;
        onlyFlaggedCheckBox.Checked = false;
        RefreshList();
        ClearPreview();
        BeginOperation(determinate: false);

        var progress = new Progress<IReadOnlyList<ImageFile>>(batch =>
        {
            // A batch from a superseded scan may still arrive after it was cancelled.
            if (token.IsCancellationRequested)
            {
                return;
            }

            _files.AddRange(batch);
            AddItems(batch);
            statusLabel.Text = $"Scanning... {_files.Count:N0} file(s) found";
        });

        bool scanned = false;
        try
        {
            int total = await FolderScanner.ScanAsync(folder, progress, token);
            int videos = _files.Count(f => f.IsVideo);
            statusLabel.Text = $"{total - videos:N0} image(s) and {videos:N0} video(s) found in {folder}";
            scanned = true;
        }
        catch (OperationCanceledException)
        {
            if (_operationCts == cts)
            {
                statusLabel.Text = $"Scan cancelled. {_files.Count:N0} file(s) listed.";
            }
        }
        catch (Exception ex)
        {
            statusLabel.Text = $"Scan failed: {ex.Message}";
        }
        finally
        {
            EndOperation(cts);
        }

        if (scanned && _operationCts is null && _files.Count > 0)
        {
            await RunAllAnalysesAsync();
        }
    }

    private async void RunAllMenuItem_Click(object? sender, EventArgs e) => await RunAllAnalysesAsync();

    private async void FindDuplicatesMenuItem_Click(object? sender, EventArgs e) => await FindDuplicatesAsync();

    private async void FindSimilarShotsMenuItem_Click(object? sender, EventArgs e) => await FindSimilarShotsAsync();

    private async void FindBlurryMenuItem_Click(object? sender, EventArgs e) => await FindBlurryAsync();

    private async void FindScreenshotsMenuItem_Click(object? sender, EventArgs e) => await FindScreenshotsAsync();

    private async void FindUnreadableMenuItem_Click(object? sender, EventArgs e) => await FindUnreadableAsync();

    private async void FindLivePhotosMenuItem_Click(object? sender, EventArgs e)
    {
        if (!IsBusy && !_files.Any(f => f.IsVideo))
        {
            statusLabel.Text = "No videos in this folder.";
            return;
        }
        await FindLivePhotosAsync();
    }

    /// <summary>
    /// Runs every analysis in turn, cheapest first, so results appear progressively.
    /// Cancelling the current step stops the sequence.
    /// </summary>
    private async Task RunAllAnalysesAsync()
    {
        if (_runningAll || IsBusy || _files.Count == 0)
        {
            return;
        }

        _runningAll = true;
        UpdateCommandState();
        try
        {
            var steps = new List<Func<string, Task<bool>>>();
            if (_files.Any(f => f.IsVideo))
            {
                steps.Add(FindLivePhotosAsync);
            }
            steps.Add(FindDuplicatesAsync);
            steps.Add(FindSimilarShotsAsync);
            steps.Add(FindBlurryAsync);
            steps.Add(FindScreenshotsAsync);
            steps.Add(FindUnreadableAsync);

            for (int i = 0; i < steps.Count; i++)
            {
                bool completed = await steps[i]($"Step {i + 1} of {steps.Count}: ");
                if (!completed)
                {
                    statusLabel.Text = $"Analysis cancelled after step {i} of {steps.Count}. {SummariseResults()}";
                    return;
                }
            }

            statusLabel.Text = $"Analysis complete. {SummariseResults()}";
        }
        finally
        {
            _runningAll = false;
            UpdateCommandState();
        }
    }

    /// <summary>One line with what the analyses found, led by how much space could be reclaimed.</summary>
    private string SummariseResults()
    {
        var savings = DescribeSavings(prefix: "Potential savings");
        return savings.EndsWith("nothing flagged.") ? savings : savings + " Remove with the File menu, right-click, or Delete.";
    }

    /// <summary>
    /// Sizes every file the analyses flagged, counting each file once under the first
    /// category that claims it (duplicate copy, Live Photo clip, orphaned clip, unreadable,
    /// blurry, screenshot). Blurry and screenshot files are candidates for review rather
    /// than automatic removal, but they count towards the figure.
    /// </summary>
    private string DescribeSavings(string prefix)
    {
        var seen = new HashSet<ImageFile>();
        var parts = new List<string>();
        long total = 0;

        void Add(string label, IEnumerable<ImageFile> candidates)
        {
            var fresh = candidates.Where(seen.Add).ToList();
            if (fresh.Count == 0)
            {
                return;
            }
            long bytes = fresh.Sum(f => f.Length);
            total += bytes;
            parts.Add($"{fresh.Count:N0} {label} ({FormatSize(bytes)})");
        }

        if (_duplicates is not null)
        {
            Add("duplicate copies", _duplicates.Matches.Where(kv => !kv.Value.IsBest).Select(kv => kv.Key));
        }
        if (_livePhotos is not null)
        {
            Add("Live Photo clips", _livePhotos.ClipsWithPhoto);
            Add("orphaned clips", _livePhotos.Clips.Where(kv => !kv.Value.PhotoPresent).Select(kv => kv.Key));
        }
        if (_readability is not null)
        {
            Add("unreadable", _readability.Problems.Keys);
        }
        if (_blur is not null)
        {
            double threshold = _settings.BlurThreshold;
            Add("blurry", _blur.Sharpness.Where(kv => kv.Value < threshold).Select(kv => kv.Key));
        }
        if (_screenshots is not null)
        {
            Add("screenshots", _screenshots.Features.Where(kv => kv.Value.IsScreenshot).Select(kv => kv.Key));
        }
        if (_similarShots is not null)
        {
            Add("similar shots (your call)", _similarShots.Alternates);
        }

        return parts.Count == 0
            ? $"{prefix}: nothing flagged."
            : $"{prefix} {FormatSize(total)} in {seen.Count:N0} file(s): {string.Join(", ", parts)}.";
    }

    private int _sortColumn = -1;
    private SortOrder _sortOrder = SortOrder.None;

    private void ImageListView_ColumnClick(object? sender, ColumnClickEventArgs e)
    {
        if (e.Column == _sortColumn)
        {
            _sortOrder = _sortOrder == SortOrder.Ascending ? SortOrder.Descending : SortOrder.Ascending;
        }
        else
        {
            _sortColumn = e.Column;
            // Size and dates are more useful largest or newest first.
            _sortOrder = e.Column is 1 or 2 ? SortOrder.Descending : SortOrder.Ascending;
        }

        imageListView.ListViewItemSorter = new ColumnComparer(_sortColumn, _sortOrder);
        imageListView.Sort();
    }

    /// <summary>Sorts list rows by one column. Size and date compare the underlying values, the rest compare text.</summary>
    private sealed class ColumnComparer(int column, SortOrder order) : System.Collections.IComparer
    {
        public int Compare(object? x, object? y)
        {
            var a = (ListViewItem)x!;
            var b = (ListViewItem)y!;
            var fa = (ImageFile)a.Tag!;
            var fb = (ImageFile)b.Tag!;
            int result = column switch
            {
                1 => fa.Length.CompareTo(fb.Length),
                2 => fa.LastWriteTime.CompareTo(fb.LastWriteTime),
                _ => string.Compare(Text(a, column), Text(b, column), StringComparison.OrdinalIgnoreCase),
            };
            if (result == 0)
            {
                result = string.Compare(fa.RelativePath, fb.RelativePath, StringComparison.OrdinalIgnoreCase);
            }
            return order == SortOrder.Descending ? -result : result;
        }

        private static string Text(ListViewItem item, int column) =>
            column < item.SubItems.Count ? item.SubItems[column].Text : "";
    }

    private void ListContextMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        bool busy = IsBusy || _runningAll;
        bool hasSelection = imageListView.SelectedItems.Count > 0;
        ImageFile? selected = hasSelection ? (ImageFile)imageListView.SelectedItems[0].Tag! : null;
        var others = selected is null ? null : OthersInGroup(selected);

        deleteContextMenuItem.Enabled = !busy && hasSelection;
        var group = selected is null ? null : GroupOf(selected);
        deleteGroupContextMenuItem.Enabled = !busy && group is not null;
        keepGroupContextMenuItem.Enabled = !busy && group is not null;
        deleteGroupContextMenuItem.Text = group is null
            ? "Move whole &group to Recycle Bin..."
            : $"Move whole &group ({group.Value.Files.Count:N0} files) to Recycle Bin...";
        keepThisMenuItem.Enabled = !busy && others is not null;
        keepThisMenuItem.Text = others is null
            ? "&Keep this, move other copies to Recycle Bin..."
            : $"&Keep this, move the other {others.Value.Files.Count:N0} {others.Value.What} to Recycle Bin...";
        e.Cancel = !hasSelection;
    }

    private Task<bool> FindDuplicatesAsync(string prefix = "") => RunAnalysisAsync(
        prefix + "Finding duplicates",
        (progress, token) => new DuplicateFinder().FindAsync(_files.ToArray(), progress, token),
        report =>
        {
            _duplicates = report;
            RefreshList();
            statusLabel.Text = DescribeDuplicates(report)
                + (_files.Any(f => f.IsVideo) ? " Videos were compared for exact copies only." : "");
        },
        imagesOnly: false);

    private Task<bool> FindSimilarShotsAsync(string prefix = "") => RunAnalysisAsync(
        prefix + "Finding similar shots",
        (progress, token) => new SimilarShotFinder().FindAsync(ImageFiles, _duplicates, progress, token),
        report =>
        {
            _similarShots = report;
            RefreshList();
            statusLabel.Text = DescribeSimilarShots(report);
        });

    private static string DescribeSimilarShots(SimilarShotReport report)
    {
        var text = report.Groups.Count == 0
            ? $"No similar shots among {report.FilesAnalysed:N0} image(s)."
            : $"{report.Groups.Count:N0} group(s) of similar shots covering {report.Matches.Count:N0} file(s); the sharpest of each is highlighted, the other {report.Alternates.Count():N0} are yours to judge.";
        if (report.FilesUndated > 0)
        {
            text += $" {report.FilesUndated:N0} image(s) have no capture time and were not considered.";
        }
        return text;
    }

    private Task<bool> FindBlurryAsync(string prefix = "") => RunAnalysisAsync(
        prefix + "Measuring sharpness",
        (progress, token) => new BlurDetector().AnalyseAsync(ImageFiles, progress, token),
        report =>
        {
            _blur = report;
            RefreshList();
            statusLabel.Text = DescribeBlur(report);
        });

    private Task<bool> FindScreenshotsAsync(string prefix = "") => RunAnalysisAsync(
        prefix + "Finding screenshots",
        (progress, token) => new ScreenshotDetector().AnalyseAsync(ImageFiles, progress, token),
        report =>
        {
            _screenshots = report;
            RefreshList();
            statusLabel.Text = DescribeScreenshots(report);
        });

    private Task<bool> FindUnreadableAsync(string prefix = "") => RunAnalysisAsync(
        prefix + "Checking readability",
        (progress, token) => new ReadabilityChecker().AnalyseAsync(_files.ToArray(), progress, token),
        report =>
        {
            _readability = report;
            RefreshList();
            statusLabel.Text = report.Problems.Count == 0
                ? $"All {report.FilesAnalysed:N0} file(s) can be decoded."
                : $"{report.Problems.Count:N0} of {report.FilesAnalysed:N0} file(s) cannot be shown. See the Issue column for the reason.";
        },
        imagesOnly: false);

    private Task<bool> FindLivePhotosAsync(string prefix = "") => RunAnalysisAsync(
        prefix + "Finding Live Photo clips",
        (progress, token) => new LivePhotoDetector().AnalyseAsync(_files.ToArray(), progress, token),
        report =>
        {
            _livePhotos = report;
            RefreshList();
            statusLabel.Text = DescribeLivePhotos(report);
        },
        imagesOnly: false);

    private static string DescribeLivePhotos(LivePhotoReport report)
    {
        if (report.Clips.Count == 0)
        {
            return $"No Live Photo clips among {report.VideosAnalysed:N0} video(s).";
        }

        var withPhoto = report.ClipsWithPhoto.ToList();
        int orphans = report.Clips.Count - withPhoto.Count;
        var text = $"{report.Clips.Count:N0} Live Photo clip(s) found: {withPhoto.Count:N0} still have their photo ({FormatSize(withPhoto.Sum(f => f.Length))}, removable via File menu)";
        text += orphans > 0 ? $", {orphans:N0} no longer do." : ".";
        if (report.VideosUnreadable > 0)
        {
            text += $" {report.VideosUnreadable:N0} video(s) could not be read.";
        }
        return text;
    }

    private async void DeleteLivePhotoClipsMenuItem_Click(object? sender, EventArgs e)
    {
        var clips = _livePhotos?.ClipsWithPhoto.ToList() ?? [];
        await RemoveFilesAsync(clips, "Live Photo clips",
            "Only clips whose photo is still present are included. The photos themselves are not touched.");
    }

    private async void DeleteOrphanClipsMenuItem_Click(object? sender, EventArgs e)
    {
        var clips = _livePhotos?.Clips.Where(kv => !kv.Value.PhotoPresent).Select(kv => kv.Key).ToList() ?? [];
        await RemoveFilesAsync(clips, "orphaned Live Photo clips",
            "These short clips have no matching photo any more, so there is nothing for them to accompany.");
    }

    private async void DeleteDuplicateCopiesMenuItem_Click(object? sender, EventArgs e)
    {
        var copies = _duplicates?.Matches.Where(kv => !kv.Value.IsBest).Select(kv => kv.Key).ToList() ?? [];
        await RemoveFilesAsync(copies, "duplicate copies",
            "The best copy of every group (highlighted in green) is kept. Every other member of every group is moved.");
    }

    private static bool IsHeic(ImageFile file) =>
        Path.GetExtension(file.Path).Equals(".heic", StringComparison.OrdinalIgnoreCase);

    private async void DeleteHeicMenuItem_Click(object? sender, EventArgs e)
    {
        await RemoveFilesAsync(_files.Where(IsHeic).ToList(), "HEIC files",
            "Every .heic file in the scanned folder and its subfolders is moved, whether or not it has a JPEG counterpart.");
    }

    private async void KeepThisMenuItem_Click(object? sender, EventArgs e)
    {
        if (IsBusy || _runningAll || imageListView.SelectedItems.Count == 0)
        {
            return;
        }

        var keeper = (ImageFile)imageListView.SelectedItems[0].Tag!;
        if (OthersInGroup(keeper) is not { } others)
        {
            statusLabel.Text = $"{keeper.RelativePath} is not in a duplicate or similar-shot group.";
            return;
        }

        // The group dissolves once only the keeper is left, so whatever takes its place is next.
        int index = FirstIndexOf(others.Files.Append(keeper));

        // OK is the default here: this is reachable by F10, so Enter should finish it.
        bool removed = await RemoveFilesAsync(others.Files, $"other {others.What} of {keeper.RelativePath}",
            $"{keeper.RelativePath} is kept. The other {others.Files.Count:N0} member(s) of {others.GroupName} are moved.",
            defaultOk: true);
        if (removed)
        {
            SelectAt(index);
        }
    }

    /// <summary>The lowest list position occupied by any of <paramref name="files"/>.</summary>
    private int FirstIndexOf(IEnumerable<ImageFile> files)
    {
        var members = files.ToHashSet();
        return imageListView.Items.Cast<ListViewItem>()
            .Where(i => members.Contains((ImageFile)i.Tag!))
            .Min(i => i.Index);
    }

    /// <summary>Selects the row at <paramref name="index"/> (or the last row) and gives the list the focus.</summary>
    private void SelectAt(int index)
    {
        if (imageListView.Items.Count == 0)
        {
            return;
        }
        var next = imageListView.Items[Math.Min(index, imageListView.Items.Count - 1)];
        next.Selected = true;
        next.Focused = true;
        next.EnsureVisible();
        imageListView.Focus();
    }

    /// <summary>
    /// Moves every member of the selected file's duplicate or similar-shot group to the
    /// Recycle Bin, for when none of them is worth keeping, then selects whatever follows.
    /// </summary>
    private async void DeleteGroupMenuItem_Click(object? sender, EventArgs e)
    {
        if (IsBusy || _runningAll || imageListView.SelectedItems.Count == 0)
        {
            return;
        }

        var selected = (ImageFile)imageListView.SelectedItems[0].Tag!;
        if (GroupOf(selected) is not { } group)
        {
            statusLabel.Text = $"{selected.RelativePath} is not in a duplicate or similar-shot group.";
            return;
        }

        int index = FirstIndexOf(group.Files);

        // OK is the default here: Shift+Delete is a deliberate chord, so Enter should finish it.
        bool removed = await RemoveFilesAsync(group.Files, $"files in {group.GroupName}",
            "Every member of the group is moved, including the one highlighted as best. Nothing from this group is kept.",
            defaultOk: true);

        if (removed)
        {
            SelectAt(index);
        }
    }

    /// <summary>
    /// Keeps every member of the selected file's duplicate or similar-shot group: the group is
    /// dissolved so its files stop being flagged, nothing is moved, and whatever follows is selected.
    /// </summary>
    private void KeepGroupMenuItem_Click(object? sender, EventArgs e)
    {
        if (IsBusy || _runningAll || imageListView.SelectedItems.Count == 0)
        {
            return;
        }

        var selected = (ImageFile)imageListView.SelectedItems[0].Tag!;
        if (GroupOf(selected) is not { } group)
        {
            statusLabel.Text = $"{selected.RelativePath} is not in a duplicate or similar-shot group.";
            return;
        }

        int index = FirstIndexOf(group.Files);
        bool isDuplicateGroup = _duplicates?.Matches.ContainsKey(selected) == true;
        foreach (var file in group.Files)
        {
            if (isDuplicateGroup)
            {
                _duplicates = _duplicates?.Without(file);
            }
            else
            {
                _similarShots = _similarShots?.Without(file);
            }
        }

        _previewCts?.Cancel();
        RefreshList();
        SelectAt(index);
        UpdateCommandState();
        statusLabel.Text = $"Kept all {group.Files.Count:N0} files in {group.GroupName}. {DescribeSavings(prefix: "Remaining potential savings")}";
    }

    /// <summary>The duplicate or similar-shot group <paramref name="file"/> belongs to, if any.</summary>
    private (IReadOnlyList<ImageFile> Files, string What, string GroupName)? GroupOf(ImageFile file)
    {
        if (_duplicates?.Matches.TryGetValue(file, out var duplicate) == true)
        {
            return (duplicate.Group.Files.ToList(), "copies", $"duplicate group {duplicate.Group.Id}");
        }
        if (_similarShots?.Matches.TryGetValue(file, out var similar) == true)
        {
            return (similar.Group.Files.ToList(), "similar shots", $"similar-shot group {similar.Group.Id}");
        }
        return null;
    }

    /// <summary>The other members of the duplicate or similar-shot group <paramref name="file"/> belongs to, if any.</summary>
    private (IReadOnlyList<ImageFile> Files, string What, string GroupName)? OthersInGroup(ImageFile file) =>
        GroupOf(file) is { } group
            ? (group.Files.Where(f => f != file).ToList(), group.What, group.GroupName)
            : null;

    /// <summary>
    /// Moves a set of files to the Recycle Bin after confirmation, with progress and cancel,
    /// keeping the file list and every analysis result in step. Returns false when nothing
    /// was attempted (busy, nothing to remove, or the confirmation was declined).
    /// </summary>
    private async Task<bool> RemoveFilesAsync(IReadOnlyList<ImageFile> files, string what, string explanation, bool defaultOk = false)
    {
        if (IsBusy || _runningAll)
        {
            return false;
        }
        if (files.Count == 0)
        {
            statusLabel.Text = $"No {what} to remove.";
            return false;
        }

        long total = files.Sum(f => f.Length);
        var answer = MessageBox.Show(this,
            $"Move {files.Count:N0} {what} ({FormatSize(total)}) to the Recycle Bin?\n\n{explanation}",
            $"Move {what} to Recycle Bin", MessageBoxButtons.OKCancel, MessageBoxIcon.Question,
            defaultOk ? MessageBoxDefaultButton.Button1 : MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.OK)
        {
            return false;
        }

        var cts = new CancellationTokenSource();
        var token = cts.Token;
        _operationCts = cts;
        BeginOperation(determinate: true);
        progressBar.Maximum = files.Count;
        progressBar.Value = 0;
        _previewCts?.Cancel();
        ClearPreview();

        int moved = 0, failed = 0;
        long bytes = 0;
        foreach (var file in files)
        {
            if (token.IsCancellationRequested)
            {
                break;
            }

            try
            {
                await Task.Run(() => RecycleFile(file.Path), CancellationToken.None);
                _files.Remove(file);
                RemoveFromReports(file);
                moved++;
                bytes += file.Length;
            }
            catch (Exception)
            {
                failed++;
            }

            progressBar.Value = moved + failed;
            statusLabel.Text = $"Moving {what} to the Recycle Bin... {moved + failed:N0} of {files.Count:N0}";
        }

        EndOperation(cts);
        RefreshList();
        statusLabel.Text = $"Moved {moved:N0} {what} ({FormatSize(bytes)}) to the Recycle Bin."
            + (failed > 0 ? $" {failed:N0} could not be moved." : "")
            + (token.IsCancellationRequested ? " Cancelled before finishing." : "")
            + $" {DescribeSavings(prefix: "Remaining potential savings")}";
        return true;
    }

    private async void MoveToUploadMenuItem_Click(object? sender, EventArgs e)
    {
        if (IsBusy || _runningAll || _files.Count == 0)
        {
            return;
        }

        // Phase 1: read capture dates (cancellable, with progress).
        var planCts = new CancellationTokenSource();
        _operationCts = planCts;
        BeginOperation(determinate: true);
        progressBar.Maximum = _files.Count;
        progressBar.Value = 0;
        statusLabel.Text = "Reading capture dates...";
        var planProgress = new Progress<AnalysisProgress>(p =>
        {
            if (planCts.IsCancellationRequested) return;
            progressBar.Maximum = p.Total;
            progressBar.Value = Math.Min(p.Completed, p.Total);
            statusLabel.Text = $"Reading capture dates... {p.Completed:N0} of {p.Total:N0}";
        });

        OrganisePlan plan;
        try
        {
            plan = await PhotoOrganiser.PlanAsync(_files.ToArray(), _livePhotos, planProgress, planCts.Token);
        }
        catch (OperationCanceledException)
        {
            statusLabel.Text = "Move cancelled.";
            return;
        }
        catch (Exception ex)
        {
            statusLabel.Text = $"Could not read capture dates: {ex.Message}";
            return;
        }
        finally
        {
            EndOperation(planCts);
        }

        // Phase 2: confirm destination.
        int flagged = _files.Count(IsFlagged);
        using var dialog = new OrganiseDialog(plan, _settings.UploadFolder, flagged, FormatSize);
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            statusLabel.Text = "Move cancelled.";
            return;
        }

        string root = dialog.DestinationFolder;
        if (root != _settings.UploadFolder)
        {
            _settings.UploadFolder = root;
            try { _settings.Save(); } catch (Exception) { /* keep going; the move matters more than remembering the path */ }
        }

        // Phase 3: move.
        var cts = new CancellationTokenSource();
        _operationCts = cts;
        BeginOperation(determinate: true);
        progressBar.Maximum = plan.Moves.Count;
        progressBar.Value = 0;
        _previewCts?.Cancel();
        ClearPreview();
        var moveProgress = new Progress<AnalysisProgress>(p =>
        {
            progressBar.Maximum = p.Total;
            progressBar.Value = Math.Min(p.Completed, p.Total);
            statusLabel.Text = $"Moving files to {root}... {p.Completed:N0} of {p.Total:N0}";
        });

        OrganiseResult result;
        try
        {
            result = await PhotoOrganiser.ExecuteAsync(plan, root, moved => { _files.Remove(moved); RemoveFromReports(moved); }, moveProgress, cts.Token);
        }
        catch (Exception ex)
        {
            statusLabel.Text = $"Move failed: {ex.Message}";
            RefreshList();
            return;
        }
        finally
        {
            EndOperation(cts);
        }

        RefreshList();
        var text = $"Moved {result.Moved:N0} file(s) ({FormatSize(result.Bytes)}) into {root} across {plan.FolderCount:N0} folder(s).";
        if (plan.Inferred > 0) text += $" {plan.Inferred:N0} were dated from neighbouring camera numbers.";
        if (plan.Undated > 0) text += $" {plan.Undated:N0} had no readable date and went to \"{OrganisePlan.UndatedFolder}\".";
        if (result.AlreadyInPlace > 0) text += $" {result.AlreadyInPlace:N0} were already in place.";
        if (result.Failures.Count > 0) text += $" {result.Failures.Count:N0} could not be moved (first: {result.Failures[0].File.RelativePath}: {result.Failures[0].Error}).";
        if (result.Cancelled) text += " Cancelled before finishing.";
        statusLabel.Text = text;
    }

    /// <summary>True when any analysis has flagged the file.</summary>
    private bool IsFlagged(ImageFile file) =>
        (_duplicates?.Matches.TryGetValue(file, out var m) == true && !m.IsBest)
        || (_similarShots?.Matches.TryGetValue(file, out var s) == true && !s.IsSharpest)
        || _blur?.IsBlurry(file, _settings.BlurThreshold) == true
        || _screenshots?.IsScreenshot(file) == true
        || _readability?.IsUnreadable(file) == true
        || _livePhotos?.IsClip(file) == true;

    private static void RecycleFile(string path) =>
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
            path,
            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);

    private void RemoveFromReports(ImageFile file)
    {
        _duplicates = _duplicates?.Without(file);
        _similarShots = _similarShots?.Without(file);
        _blur = _blur?.Without(file);
        _screenshots = _screenshots?.Without(file);
        _readability = _readability?.Without(file);
        _livePhotos = _livePhotos?.Without(file);
    }

    private static string DescribeScreenshots(ScreenshotReport report)
    {
        var text = $"{report.CountScreenshots():N0} of {report.FilesAnalysed:N0} image(s) look like screenshots.";
        if (report.FilesUndecodable > 0)
        {
            text += $" {report.FilesUndecodable:N0} file(s) could not be decoded.";
        }
        return text;
    }

    private void BlurThresholdMenuItem_Click(object? sender, EventArgs e)
    {
        using var dialog = new BlurThresholdDialog(_settings.BlurThreshold);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Threshold == _settings.BlurThreshold)
        {
            return;
        }

        _settings.BlurThreshold = dialog.Threshold;
        try
        {
            _settings.Save();
        }
        catch (Exception ex)
        {
            statusLabel.Text = $"Threshold applied but could not be saved: {ex.Message}";
            RefreshList();
            return;
        }

        RefreshList();
        if (_blur is not null)
        {
            statusLabel.Text = DescribeBlur(_blur);
        }
    }

    /// <summary>The scanned files the image analyses operate on. Videos are listed and previewed but not analysed yet.</summary>
    private ImageFile[] ImageFiles => _files.Where(f => !f.IsVideo).ToArray();

    private string VideosSkippedNote()
    {
        int videos = _files.Count(f => f.IsVideo);
        return videos == 0 ? "" : $" {videos:N0} video(s) were not analysed.";
    }

    /// <summary>
    /// Runs one cancellable analysis over the scanned files with a determinate progress bar.
    /// Returns false only when the user cancelled it; a failure or nothing-to-do returns true.
    /// </summary>
    private async Task<bool> RunAnalysisAsync<TReport>(
        string verb,
        Func<IProgress<AnalysisProgress>, CancellationToken, Task<TReport>> run,
        Action<TReport> apply,
        bool imagesOnly = true)
    {
        if (IsBusy)
        {
            return true;
        }
        if (imagesOnly && ImageFiles.Length == 0)
        {
            statusLabel.Text = "No images to analyse.";
            return true;
        }

        var cts = new CancellationTokenSource();
        var token = cts.Token;
        _operationCts = cts;
        BeginOperation(determinate: true);
        progressBar.Maximum = imagesOnly ? ImageFiles.Length : _files.Count;
        progressBar.Value = 0;
        statusLabel.Text = $"{verb}...";

        var progress = new Progress<AnalysisProgress>(p =>
        {
            if (token.IsCancellationRequested)
            {
                return;
            }

            progressBar.Maximum = p.Total;
            progressBar.Value = Math.Min(p.Completed, p.Total);
            statusLabel.Text = $"{verb}... {p.Completed:N0} of {p.Total:N0}";
        });

        try
        {
            var report = await run(progress, token);
            apply(report);
            if (imagesOnly)
            {
                statusLabel.Text += VideosSkippedNote();
            }
            return true;
        }
        catch (OperationCanceledException)
        {
            if (_operationCts == cts)
            {
                statusLabel.Text = $"{verb} cancelled.";
            }
            return false;
        }
        catch (Exception ex)
        {
            statusLabel.Text = $"{verb} failed: {ex.Message}";
            return true;
        }
        finally
        {
            EndOperation(cts);
        }
    }

    private static string DescribeDuplicates(DuplicateReport report)
    {
        if (report.Groups.Count == 0)
        {
            return $"No duplicates found among {report.FilesAnalysed:N0} image(s).";
        }

        int exact = report.Matches.Values.Count(m => m.IsExact);
        int similar = report.Matches.Count - exact;
        int removable = report.Matches.Count - report.Groups.Count;
        var text = $"{report.Groups.Count:N0} duplicate group(s) covering {report.Matches.Count:N0} file(s): {exact:N0} exact copies, {similar:N0} similar. Best copy highlighted in each group; {removable:N0} file(s) could be removed.";
        if (report.FilesUndecodable > 0)
        {
            text += $" {report.FilesUndecodable:N0} file(s) could not be decoded.";
        }
        return text;
    }

    private string DescribeBlur(BlurReport report)
    {
        int blurry = report.CountBlurry(_settings.BlurThreshold);
        var text = $"{blurry:N0} of {report.FilesAnalysed:N0} image(s) look blurry (sharpness below {_settings.BlurThreshold:0}).";
        if (report.FilesUndecodable > 0)
        {
            text += $" {report.FilesUndecodable:N0} file(s) could not be decoded.";
        }
        return text;
    }

    /// <summary>Appends newly scanned files to the plain (ungrouped) list.</summary>
    private void AddItems(IReadOnlyList<ImageFile> files)
    {
        var items = new ListViewItem[files.Count];
        for (int i = 0; i < files.Count; i++)
        {
            items[i] = CreateItem(files[i], [], null);
        }

        imageListView.BeginUpdate();
        imageListView.Items.AddRange(items);
        imageListView.EndUpdate();
    }

    /// <summary>Rebuilds the list from <see cref="_files"/>, applying whichever analysis reports exist.</summary>
    private void RefreshList()
    {
        var duplicates = _duplicates;
        var similarShots = _similarShots;
        var blur = _blur;
        var screenshots = _screenshots;
        var readability = _readability;
        var livePhotos = _livePhotos;
        double threshold = _settings.BlurThreshold;
        bool hasResults = duplicates is not null || similarShots is not null || blur is not null || screenshots is not null || readability is not null || livePhotos is not null;
        bool onlyFlagged = onlyFlaggedCheckBox.Checked && hasResults;

        imageListView.BeginUpdate();
        imageListView.Items.Clear();
        imageListView.Groups.Clear();
        imageListView.ShowGroups = duplicates is not null || similarShots is not null;

        var items = new List<ListViewItem>(_files.Count);
        var grouped = new HashSet<ImageFile>();

        // Per-file issues that apply whether or not the file sits in a group.
        List<string> CommonIssues(ImageFile file, out bool blurry, out bool screenshot, out bool unreadable)
        {
            blurry = blur?.IsBlurry(file, threshold) == true;
            screenshot = screenshots?.IsScreenshot(file) == true;
            string? reason = null;
            unreadable = readability?.Problems.TryGetValue(file, out reason) == true;
            var issues = new List<string>(4);
            if (blurry) issues.Add("Blurry");
            if (screenshot) issues.Add("Screenshot");
            if (unreadable) issues.Add($"Unreadable: {reason}");
            return issues;
        }

        if (duplicates is not null)
        {
            // Grouped files first, in rank order (best first), so the ranking is visible.
            foreach (var group in duplicates.Groups)
            {
                string kind = group.Kind == DuplicateKind.Exact ? "exact copies" : "similar images";
                var listGroup = new ListViewGroup($"Duplicate group {group.Id}: {group.Files.Count} {kind}");
                imageListView.Groups.Add(listGroup);

                foreach (var file in group.Files)
                {
                    grouped.Add(file);
                    var match = duplicates.Matches[file];
                    var issues = CommonIssues(file, out bool blurry, out bool screenshot, out bool unreadable);
                    issues.Insert(0, match.Describe());

                    var item = CreateItem(file, issues, match.Quality?.Sharpness ?? SharpnessOf(blur, file), DescribeDuplicate(match));
                    item.Group = listGroup;
                    Style(item, best: match.IsBest, blurry, screenshot, unreadable, livePhoto: false, similarShot: false);
                    items.Add(item);
                }
            }
        }

        if (similarShots is not null)
        {
            foreach (var group in similarShots.Groups)
            {
                var listGroup = new ListViewGroup($"Similar shots {group.Id}: {group.Files.Count} taken within {group.Span.TotalSeconds:0.#} s");
                imageListView.Groups.Add(listGroup);

                foreach (var file in group.Files)
                {
                    grouped.Add(file);
                    var match = similarShots.Matches[file];
                    var issues = CommonIssues(file, out bool blurry, out bool screenshot, out bool unreadable);
                    issues.Insert(0, match.Describe());

                    var item = CreateItem(file, issues, match.Sharpness, match.IsSharpest ? null : $"differs by {match.Distance} of 64 bits");
                    item.Group = listGroup;
                    Style(item, best: match.IsSharpest, blurry, screenshot, unreadable, livePhoto: false, similarShot: !match.IsSharpest);
                    items.Add(item);
                }
            }
        }

        ListViewGroup? restGroup = null;
        if (imageListView.ShowGroups)
        {
            restGroup = new ListViewGroup(duplicates is not null && similarShots is not null ? "Not duplicated or similar" : duplicates is not null ? "Not duplicated" : "Not similar");
            imageListView.Groups.Add(restGroup);
        }

        foreach (var file in _files)
        {
            if (grouped.Contains(file))
            {
                continue;
            }

            var issues = CommonIssues(file, out bool blurry, out bool screenshot, out bool unreadable);
            LivePhotoClip? clip = null;
            bool livePhoto = livePhotos?.Clips.TryGetValue(file, out clip) == true;
            if (onlyFlagged && !blurry && !screenshot && !unreadable && !livePhoto)
            {
                continue;
            }
            if (livePhoto) issues.Add(clip!.Describe());

            var item = CreateItem(file, issues, SharpnessOf(blur, file), livePhoto ? $"clip {VideoDecoder.FormatDuration(clip!.Duration)}" : null);
            item.Group = restGroup;
            Style(item, best: false, blurry, screenshot, unreadable, livePhoto, similarShot: false);
            items.Add(item);
        }

        if (restGroup is not null && items.All(i => i.Group != restGroup))
        {
            imageListView.Groups.Remove(restGroup);
        }

        imageListView.Items.AddRange(items.ToArray());
        if (imageListView.ListViewItemSorter is not null)
        {
            imageListView.Sort();
        }
        imageListView.EndUpdate();

        onlyFlaggedCheckBox.Visible = hasResults;
        ClearPreview();
        UpdateScreenshotTab();
    }

    private static double? SharpnessOf(BlurReport? blur, ImageFile file) =>
        blur is not null && blur.Sharpness.TryGetValue(file, out var s) ? s : null;

    private void Style(ListViewItem item, bool best, bool blurry, bool screenshot, bool unreadable, bool livePhoto, bool similarShot)
    {
        if (unreadable)
        {
            item.BackColor = UnreadableBackColor;
            item.ForeColor = UnreadableForeColor;
        }
        else if (livePhoto)
        {
            item.BackColor = LivePhotoBackColor;
            item.ForeColor = LivePhotoForeColor;
        }
        else if (best)
        {
            item.Font = _bestFont ??= new Font(imageListView.Font, FontStyle.Bold);
            item.BackColor = BestBackColor;
            item.ForeColor = BestForeColor;
        }
        else if (blurry)
        {
            item.BackColor = BlurryBackColor;
            item.ForeColor = BlurryForeColor;
        }
        else if (screenshot)
        {
            item.BackColor = ScreenshotBackColor;
            item.ForeColor = ScreenshotForeColor;
        }
        else if (similarShot)
        {
            item.BackColor = SimilarShotBackColor;
            item.ForeColor = SimilarShotForeColor;
        }
    }

    /// <summary>Quality-column detail for a duplicate: size, sharpness, why it lost, and how it differs from the best copy.</summary>
    private static string? DescribeDuplicate(DuplicateMatch match)
    {
        var parts = new List<string>(3);
        if (match.Quality is { } quality)
        {
            parts.Add($"{quality.Width}x{quality.Height}, sharpness {quality.Sharpness:0}");
            if (!match.IsBest && quality.DescribeWeaknesses() is { Length: > 0 } weaknesses)
            {
                parts.Add(weaknesses);
            }
        }
        if (match.Match is { } m && !match.IsExact)
        {
            parts.Add($"differs by {m.Distance} of 64 bits");
        }
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    private ListViewItem CreateItem(ImageFile file, IReadOnlyList<string> issues, double? sharpness, string? extraDetail = null)
    {
        var item = new ListViewItem(file.RelativePath) { Tag = file };
        item.SubItems.Add(FormatSize(file.Length));
        item.SubItems.Add(file.LastWriteTime.ToString("yyyy-MM-dd HH:mm"));
        item.SubItems.Add(string.Join(", ", issues));

        var details = new List<string>(3);
        if (extraDetail is not null)
        {
            details.Add(extraDetail);
        }
        bool sharpnessShown = extraDetail?.Contains("sharpness", StringComparison.Ordinal) == true;
        if (sharpness is { } s && !sharpnessShown)
        {
            details.Add($"sharpness {s:0}");
        }
        if (_screenshots?.Features.TryGetValue(file, out var features) == true)
        {
            details.Add(features.Describe());
        }
        item.SubItems.Add(string.Join("; ", details));
        return item;
    }

    private void BeginOperation(bool determinate)
    {
        progressBar.Style = determinate ? ProgressBarStyle.Blocks : ProgressBarStyle.Marquee;
        progressBar.Visible = true;
        cancelButton.Visible = true;
        UseWaitCursor = true;
        UpdateCommandState();
    }

    private void EndOperation(CancellationTokenSource cts)
    {
        if (_operationCts != cts)
        {
            return; // superseded by a newer operation, which owns the UI state now
        }

        _operationCts = null;
        progressBar.Visible = false;
        cancelButton.Visible = false;
        UseWaitCursor = false;
        UpdateCommandState();
    }

    private void UpdateCommandState()
    {
        bool busy = IsBusy || _runningAll;
        bool canAnalyse = !busy && _files.Count > 0;
        browseButton.Enabled = !busy;
        openFolderMenuItem.Enabled = !busy;
        runAllMenuItem.Enabled = canAnalyse;
        findDuplicatesMenuItem.Enabled = canAnalyse;
        findSimilarShotsMenuItem.Enabled = canAnalyse;
        findBlurryMenuItem.Enabled = canAnalyse;
        findScreenshotsMenuItem.Enabled = canAnalyse;
        findUnreadableMenuItem.Enabled = canAnalyse;
        findLivePhotosMenuItem.Enabled = !busy && _files.Any(f => f.IsVideo);
        deleteLivePhotoClipsMenuItem.Enabled = !busy && _livePhotos?.ClipsWithPhoto.Any() == true;
        deleteOrphanClipsMenuItem.Enabled = !busy && _livePhotos?.Clips.Any(kv => !kv.Value.PhotoPresent) == true;
        deleteDuplicateCopiesMenuItem.Enabled = !busy && _duplicates?.Groups.Count > 0;
        deleteHeicMenuItem.Enabled = !busy && _files.Any(IsHeic);
        moveToUploadMenuItem.Enabled = !busy && _files.Count > 0;
        // Delete follows the visible tab; the group commands only make sense in the Files tab.
        bool screenshotsTab = OnScreenshotsTab;
        deleteMenuItem.Enabled = !busy
            && (screenshotsTab ? screenshotListView.SelectedItems.Count > 0 : imageListView.SelectedItems.Count > 0);
        bool inGroup = !screenshotsTab && imageListView.SelectedItems.Count > 0
            && GroupOf((ImageFile)imageListView.SelectedItems[0].Tag!) is not null;
        deleteGroupMenuItem.Enabled = !busy && inGroup;
        keepThisFileMenuItem.Enabled = !busy && inGroup;
        keepGroupMenuItem.Enabled = !busy && inGroup;
    }

    private async void ImageListView_SelectedIndexChanged(object? sender, EventArgs e)
    {
        _previewCts?.Cancel();
        ClearPreview();
        UpdateCommandState();

        if (imageListView.SelectedItems.Count == 0)
        {
            return;
        }

        var file = (ImageFile)imageListView.SelectedItems[0].Tag!;
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        _previewCts = cts;

        Bitmap? bitmap = null;
        try
        {
            if (file.IsVideo)
            {
                using var video = await VideoDecoder.GetFrameAsync(file.Path, 0.5, PreviewMaxDimension, token);
                if (token.IsCancellationRequested)
                {
                    return;
                }

                if (video is null)
                {
                    string reason = _readability?.Problems.GetValueOrDefault(file)
                        ?? await ReadabilityChecker.ProbeVideoAsync(file.Path, token)
                        ?? "unknown error";
                    statusLabel.Text = $"Cannot show {file.RelativePath}: {reason}";
                    return;
                }

                VideoDecoder.DrawCaption(video);
                previewPictureBox.Image = ImageDecoder.ToBitmap(video.Frame);
                statusLabel.Text = $"{file.RelativePath}: video, {VideoDecoder.FormatDuration(video.Duration)}, {video.Width}x{video.Height}" +
                    (video.FramesPerSecond > 0 ? $" at {video.FramesPerSecond:0.#} fps" : "") + ". Showing the middle frame.";
                return;
            }

            // Cancellation is caught inside the worker: left to escape the delegate it is an
            // exception the debugger reports as unhandled, stopping on every fast selection change.
            bitmap = await Task.Run(() =>
            {
                try
                {
                    return ImageDecoder.DecodeToBitmap(file.Path, PreviewMaxDimension, token);
                }
                catch (OperationCanceledException)
                {
                    return null;
                }
            }, token);

            if (token.IsCancellationRequested)
            {
                return;
            }

            if (bitmap is null)
            {
                string reason = _readability?.Problems.GetValueOrDefault(file)
                    ?? await Task.Run(() =>
                    {
                        try
                        {
                            return ReadabilityChecker.ProbeImage(file.Path, token);
                        }
                        catch (OperationCanceledException)
                        {
                            return null;
                        }
                    }, token)
                    ?? "unknown error";
                statusLabel.Text = $"Cannot show {file.RelativePath}: {reason}";
                return;
            }

            previewPictureBox.Image = bitmap;
            bitmap = null; // now owned by the picture box
        }
        catch (OperationCanceledException)
        {
            // Selection moved on; nothing to show.
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                statusLabel.Text = $"Could not load preview: {ex.Message}";
            }
        }
        finally
        {
            bitmap?.Dispose();
            if (_previewCts == cts)
            {
                _previewCts = null;
            }
        }
    }

    private void ClearPreview()
    {
        var old = previewPictureBox.Image;
        previewPictureBox.Image = null;
        old?.Dispose();
    }

    private void ExitMenuItem_Click(object? sender, EventArgs e) => Close();

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _operationCts?.Cancel();
        _previewCts?.Cancel();
        _thumbnailCts.Cancel();
        base.OnFormClosing(e);
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double size = bytes;
        int unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return $"{size:0.#} {units[unit]}";
    }
}
