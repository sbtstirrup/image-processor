using ImageProcessor.Analysis;
using ImageProcessor.Imaging;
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

    private readonly AppSettings _settings = AppSettings.Load();
    private readonly List<ImageFile> _files = [];
    private readonly string? _initialFolder;

    private DuplicateReport? _duplicates;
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

    private void DeleteMenuItem_Click(object? sender, EventArgs e) => DeleteSelected();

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

    /// <summary>One line with the headline count from every analysis that has run.</summary>
    private string SummariseResults()
    {
        var parts = new List<string>();
        if (_duplicates is not null)
        {
            parts.Add($"{_duplicates.Groups.Count:N0} duplicate group(s)");
        }
        if (_blur is not null)
        {
            parts.Add($"{_blur.CountBlurry(_settings.BlurThreshold):N0} blurry");
        }
        if (_screenshots is not null)
        {
            parts.Add($"{_screenshots.CountScreenshots():N0} screenshot(s)");
        }
        if (_readability is not null)
        {
            parts.Add($"{_readability.Problems.Count:N0} unreadable");
        }
        if (_livePhotos is not null)
        {
            var removable = _livePhotos.ClipsWithPhoto.ToList();
            parts.Add($"{_livePhotos.Clips.Count:N0} Live Photo clip(s) of which {removable.Count:N0} removable ({FormatSize(removable.Sum(f => f.Length))})");
        }
        return parts.Count == 0 ? "" : string.Join(", ", parts) + ". Flagged rows are tinted; tick \"Show only flagged\" to focus on them.";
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
        if (IsBusy || _runningAll || _livePhotos is null)
        {
            return;
        }

        var clips = _livePhotos.ClipsWithPhoto.ToList();
        if (clips.Count == 0)
        {
            statusLabel.Text = "No Live Photo clips with a surviving photo to remove.";
            return;
        }

        var answer = MessageBox.Show(this,
            $"Move {clips.Count:N0} Live Photo clip(s) ({FormatSize(clips.Sum(f => f.Length))}) to the Recycle Bin?\n\n" +
            "Only clips whose photo is still present are included. The photos themselves are not touched.",
            "Move Live Photo clips to Recycle Bin", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.OK)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        var token = cts.Token;
        _operationCts = cts;
        BeginOperation(determinate: true);
        progressBar.Maximum = clips.Count;
        progressBar.Value = 0;
        _previewCts?.Cancel();
        ClearPreview();

        int moved = 0, failed = 0;
        long bytes = 0;
        foreach (var clip in clips)
        {
            if (token.IsCancellationRequested)
            {
                break;
            }

            try
            {
                await Task.Run(() => RecycleFile(clip.Path), CancellationToken.None);
                _files.Remove(clip);
                RemoveFromReports(clip);
                moved++;
                bytes += clip.Length;
            }
            catch (Exception)
            {
                failed++;
            }

            progressBar.Value = moved + failed;
            statusLabel.Text = $"Moving Live Photo clips to the Recycle Bin... {moved + failed:N0} of {clips.Count:N0}";
        }

        EndOperation(cts);
        RefreshList();
        statusLabel.Text = $"Moved {moved:N0} Live Photo clip(s) ({FormatSize(bytes)}) to the Recycle Bin."
            + (failed > 0 ? $" {failed:N0} could not be moved." : "")
            + (token.IsCancellationRequested ? " Cancelled before finishing." : "");
    }

    private static void RecycleFile(string path) =>
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
            path,
            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);

    private void RemoveFromReports(ImageFile file)
    {
        _duplicates = _duplicates?.Without(file);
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
        var blur = _blur;
        var screenshots = _screenshots;
        var readability = _readability;
        var livePhotos = _livePhotos;
        double threshold = _settings.BlurThreshold;
        bool hasResults = duplicates is not null || blur is not null || screenshots is not null || readability is not null || livePhotos is not null;
        bool onlyFlagged = onlyFlaggedCheckBox.Checked && hasResults;

        imageListView.BeginUpdate();
        imageListView.Items.Clear();
        imageListView.Groups.Clear();
        imageListView.ShowGroups = duplicates is not null;

        var items = new List<ListViewItem>(_files.Count);
        ListViewGroup? restGroup = null;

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
                    var match = duplicates.Matches[file];
                    var issues = new List<string>
                    {
                        match.IsBest ? "Best quality - keep" : match.IsExact ? "Exact duplicate" : "Similar"
                    };
                    bool blurry = blur?.IsBlurry(file, threshold) == true;
                    bool screenshot = screenshots?.IsScreenshot(file) == true;
                    if (blurry)
                    {
                        issues.Add("Blurry");
                    }
                    if (screenshot)
                    {
                        issues.Add("Screenshot");
                    }
                    string? reason = null;
                    bool unreadable = readability?.Problems.TryGetValue(file, out reason) == true;
                    if (unreadable)
                    {
                        issues.Add($"Unreadable: {reason}");
                    }

                    var item = CreateItem(file, issues, match.Quality?.Sharpness ?? SharpnessOf(blur, file));
                    item.Group = listGroup;
                    Style(item, best: match.IsBest, blurry, screenshot, unreadable, livePhoto: false);
                    items.Add(item);
                }
            }

            if (!onlyFlagged || blur is not null || screenshots is not null || readability is not null || livePhotos is not null)
            {
                restGroup = new ListViewGroup("Not duplicated");
                imageListView.Groups.Add(restGroup);
            }
        }

        foreach (var file in _files)
        {
            if (duplicates?.Matches.ContainsKey(file) == true)
            {
                continue;
            }

            bool blurry = blur?.IsBlurry(file, threshold) == true;
            bool screenshot = screenshots?.IsScreenshot(file) == true;
            string? reason = null;
            bool unreadable = readability?.Problems.TryGetValue(file, out reason) == true;
            LivePhotoClip? clip = null;
            bool livePhoto = livePhotos?.Clips.TryGetValue(file, out clip) == true;
            if (onlyFlagged && !blurry && !screenshot && !unreadable && !livePhoto)
            {
                continue;
            }

            var issues = new List<string>(3);
            if (blurry) issues.Add("Blurry");
            if (screenshot) issues.Add("Screenshot");
            if (unreadable) issues.Add($"Unreadable: {reason}");
            if (livePhoto) issues.Add(clip!.Describe());

            var item = CreateItem(file, issues, SharpnessOf(blur, file), livePhoto ? $"clip {VideoDecoder.FormatDuration(clip!.Duration)}" : null);
            item.Group = restGroup;
            Style(item, best: false, blurry, screenshot, unreadable, livePhoto);
            items.Add(item);
        }

        imageListView.Items.AddRange(items.ToArray());
        imageListView.EndUpdate();

        onlyFlaggedCheckBox.Visible = hasResults;
        ClearPreview();
    }

    private static double? SharpnessOf(BlurReport? blur, ImageFile file) =>
        blur is not null && blur.Sharpness.TryGetValue(file, out var s) ? s : null;

    private void Style(ListViewItem item, bool best, bool blurry, bool screenshot, bool unreadable, bool livePhoto)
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
    }

    private ListViewItem CreateItem(ImageFile file, IReadOnlyList<string> issues, double? sharpness, string? extraDetail = null)
    {
        var item = new ListViewItem(file.RelativePath) { Tag = file };
        item.SubItems.Add(FormatSize(file.Length));
        item.SubItems.Add(file.LastWriteTime.ToString("yyyy-MM-dd HH:mm"));
        item.SubItems.Add(string.Join(", ", issues));

        var quality = _duplicates?.Matches.GetValueOrDefault(file)?.Quality;
        var details = new List<string>(3);
        if (extraDetail is not null)
        {
            details.Add(extraDetail);
        }
        if (quality is not null)
        {
            details.Add($"{quality.Width}x{quality.Height}, sharpness {quality.Sharpness:0}");
        }
        else if (sharpness is { } s)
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
        findBlurryMenuItem.Enabled = canAnalyse;
        findScreenshotsMenuItem.Enabled = canAnalyse;
        findUnreadableMenuItem.Enabled = canAnalyse;
        findLivePhotosMenuItem.Enabled = !busy && _files.Any(f => f.IsVideo);
        deleteLivePhotoClipsMenuItem.Enabled = !busy && _livePhotos?.ClipsWithPhoto.Any() == true;
        deleteMenuItem.Enabled = !busy && imageListView.SelectedItems.Count > 0;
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

            bitmap = await Task.Run(() => ImageDecoder.DecodeToBitmap(file.Path, PreviewMaxDimension, token), token);

            if (token.IsCancellationRequested)
            {
                return;
            }

            if (bitmap is null)
            {
                string reason = _readability?.Problems.GetValueOrDefault(file)
                    ?? await Task.Run(() => ReadabilityChecker.ProbeImage(file.Path, token), token)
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
