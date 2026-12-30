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
    private CroppedCopyReport? _crops;
    private BlurReport? _blur;
    private ScreenshotReport? _screenshots;
    private ReadabilityReport? _readability;
    /// <summary>What the thorough check found, kept so that re-running the quick check does not lose it.</summary>
    private IReadOnlyDictionary<ImageFile, string>? _hiddenDamage;
    private LivePhotoReport? _livePhotos;
    private DateReport? _dates;
    private Font? _bestFont;

    private string? _currentFolder;
    private bool _runningAll;
    private CancellationTokenSource? _operationCts;
    private CancellationTokenSource? _previewCts;
    /// <summary>True while a change of selection in the Files tab is waiting to be acted on.</summary>
    private bool _selectionChanging;

    public MainForm(string? initialFolder = null)
    {
        _initialFolder = initialFolder;
        InitializeComponent();
        CreateGalleryTabs();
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
        if (ActiveGalleryTab is { } tab)
        {
            await DeleteSelectedThumbnailsAsync(tab);
        }
        else if (imageListView.SelectedItems.Count > 1)
        {
            await DeleteSelectedRowsAsync();
        }
        else
        {
            DeleteSelected();
        }
    }

    /// <summary>The files selected in whichever view is showing: rows in the Files tab, thumbnails in the others.</summary>
    private IReadOnlyList<ImageFile> SelectedFiles =>
        ActiveGalleryTab is { } tab
            ? tab.Gallery.SelectedFiles
            : imageListView.SelectedItems.Cast<ListViewItem>().Select(i => (ImageFile)i.Tag!).ToList();

    // ---- Thumbnail tabs: one flagged category each, as large multi-selectable thumbnails ----

    /// <summary>A tab showing the files of one flagged category in a <see cref="ThumbnailGallery"/>.</summary>
    private sealed class GalleryTab
    {
        public required TabPage Page { get; init; }
        public required ThumbnailGallery Gallery { get; init; }
        public required string Title { get; init; }
        /// <summary>Singular, lower case, e.g. "screenshot".</summary>
        public required string Noun { get; init; }
        /// <summary>The files to show, in display order, or null while the analysis has not run.</summary>
        public required Func<List<ImageFile>?> Wanted { get; init; }
        public required Func<ImageFile, string> Label { get; init; }
        /// <summary>Optional: the group a file is shown under, as a stable key and a header.</summary>
        public Func<ImageFile, (string Key, string Header)>? Group { get; init; }
        /// <summary>Optional: files to mark as the pick of their group.</summary>
        public Func<ImageFile, bool>? Highlight { get; init; }
        /// <summary>True when the results changed while the tab was hidden.</summary>
        public bool Stale { get; set; }
    }

    /// <summary>How many files the Largest Files tab shows.</summary>
    private const int LargestFilesShown = 100;

    private readonly List<GalleryTab> _galleryTabs = [];

    private GalleryTab? ActiveGalleryTab => _galleryTabs.FirstOrDefault(t => t.Page == viewTabControl.SelectedTab);

    private void CreateGalleryTabs()
    {
        // Portrait box: most screenshots come from a phone.
        AddGalleryTab(screenshotsTabPage, "Screenshots", "screenshot", new Size(300, 500),
            () => _screenshots is { } screenshots ? _files.Where(f => screenshots.IsScreenshot(f)).ToList() : null,
            file => Path.GetFileName(file.Path));

        // Square box, blurriest first, with the blur under each so the threshold can be judged.
        AddGalleryTab(blurryTabPage, "Blurry", "blurry image", new Size(400, 400),
            () => _blur?.Blurry(_settings.BlurLimit),
            file => _blur?.Focus.TryGetValue(file, out var focus) == true && focus.Known
                ? $"{Path.GetFileName(file.Path)}  (blur {focus.Spread:0.0})"
                : Path.GetFileName(file.Path));

        // One section per duplicate group, best copy first and marked. The label leads with how
        // the file relates to the best copy and gives the relative path, since copies often
        // share a file name across folders.
        AddGalleryTab(duplicatesTabPage, "Duplicates", "duplicate", new Size(400, 400),
            () => _duplicates?.Groups.SelectMany(g => g.Files).ToList(),
            file => _duplicates?.Matches.TryGetValue(file, out var match) == true
                ? $"{(match.IsBest ? "Best" : match.Describe())}: {file.RelativePath}"
                : file.RelativePath,
            group: file =>
            {
                var g = _duplicates!.Matches[file].Group;
                string kind = g.Kind == DuplicateKind.Exact ? "exact copies" : g.Files.All(f => f.IsVideo) ? "similar videos" : "similar images";
                return ($"{g.Id}", $"Duplicate group {g.Id}: {g.Files.Count} {kind}{(g.Pair != PairKind.None ? " (matching pair)" : "")}");
            },
            highlight: file => _duplicates?.Matches.TryGetValue(file, out var match) == true && match.IsBest);

        // The duplicate pairs that need no judging: the lesser file of each, second and not
        // marked, can go unseen. Those worth a glance come first, the exact copies last.
        AddGalleryTab(pairsTabPage, "Matching Pairs", "matching-pair file", new Size(400, 400),
            () => _duplicates?.Groups.Where(g => g.Pair != PairKind.None).OrderBy(g => g.Pair).SelectMany(g => g.Files).ToList(),
            file => _duplicates?.Matches.TryGetValue(file, out var match) == true
                ? $"{(match.IsBest ? "Keep" : "Lesser")}: {file.RelativePath}{(match.Quality is { } q ? $"  ({q.Width}x{q.Height}, {FormatSize(file.Length)})" : "")}"
                : file.RelativePath,
            group: file =>
            {
                var g = _duplicates!.Matches[file].Group;
                return ($"{g.Id}", $"Pair {g.Id}: {DescribePair(g)}");
            },
            highlight: file => _duplicates?.Matches.TryGetValue(file, out var match) == true && match.IsBest);

        // One section per group, sharpest first and marked, so a burst can be compared side by side.
        AddGalleryTab(similarShotsTabPage, "Similar Shots", "similar shot", new Size(400, 400),
            () => _similarShots?.Groups.SelectMany(g => g.Files).ToList(),
            file => _similarShots?.Matches.TryGetValue(file, out var match) == true
                ? $"{Path.GetFileName(file.Path)}  ({(match.IsSharpest ? "sharpest, " : "sharpness ")}{match.Sharpness:0}{(match.Look is { } look ? $"; {look.Describe()}" : "")})"
                : Path.GetFileName(file.Path),
            group: file =>
            {
                var g = _similarShots!.Matches[file].Group;
                return ($"{g.Id}", $"Similar shots {g.Id}: {g.Files.Count} {g.DescribeSpan()}{(g.Matching ? " (matching)" : "")}");
            },
            highlight: file => _similarShots?.Matches.TryGetValue(file, out var match) == true && match.IsSharpest);

        // The groups that need no judging: every other shot shows the same as the sharpest,
        // which is marked and is the one that stays. The label says what the closer look measured.
        AddGalleryTab(matchingShotsTabPage, "Matching Shots", "matching shot", new Size(400, 400),
            () => _similarShots?.Groups.Where(g => g.Matching).SelectMany(g => g.Files).ToList(),
            file => _similarShots?.Matches.TryGetValue(file, out var match) == true
                ? match.IsSharpest
                    ? $"Keep: {Path.GetFileName(file.Path)}  (sharpness {match.Sharpness:0})"
                    : $"Same shot: {Path.GetFileName(file.Path)}  (sharpness {match.Sharpness:0}{(match.Look?.Detail() is { Length: > 0 } detail ? $"; {detail}" : "")})"
                : Path.GetFileName(file.Path),
            group: file =>
            {
                var g = _similarShots!.Matches[file].Group;
                return ($"{g.Id}", $"Matching shots {g.Id}: {g.Files.Count} {g.DescribeSpan()}");
            },
            highlight: file => _similarShots?.Matches.TryGetValue(file, out var match) == true && match.IsSharpest);

        // One section per original, which is marked, followed by its crops from the widest to the tightest.
        AddGalleryTab(croppedTabPage, "Cropped Copies", "cropped-copy file", new Size(400, 400),
            () => _crops?.Groups.SelectMany(g => g.Files).ToList(),
            file => _crops?.Matches.TryGetValue(file, out var match) == true
                ? (match.IsOriginal ? $"Original: {file.RelativePath}" : $"Crop, {match.AreaKept:P0} of the original: {file.RelativePath}")
                : file.RelativePath,
            group: file =>
            {
                var g = _crops!.Matches[file].Group;
                return ($"{g.Id}", $"Cropped copies {g.Id}: an original and {(g.Crops.Count == 1 ? "a crop" : $"{g.Crops.Count} crops")} of it");
            },
            highlight: file => _crops?.Matches.TryGetValue(file, out var match) == true && match.IsOriginal);

        // Each clip whose photo survives, as its middle frame.
        AddGalleryTab(livePhotosTabPage, "Live Photo Clips", "Live Photo clip", new Size(400, 400),
            () => _livePhotos is { } livePhotos
                ? _files.Where(f => livePhotos.Clips.TryGetValue(f, out var clip) && clip.PhotoPresent).ToList()
                : null,
            ClipLabel);

        // Clips with no photo, split by how sure the check is: those carrying Apple's Live Photo
        // metadata, and those only inferred from length, name and folder, which may be videos.
        AddGalleryTab(orphanClipsTabPage, "Orphaned Clips", "orphaned clip", new Size(400, 400),
            () => _livePhotos is { } livePhotos
                ? _files.Where(f => livePhotos.Clips.TryGetValue(f, out var clip) && !clip.PhotoPresent)
                    .OrderByDescending(f => livePhotos.Clips[f].HasLivePhotoMarker).ToList()
                : null,
            ClipLabel,
            group: file => _livePhotos!.Clips[file].HasLivePhotoMarker
                ? ("confirmed", "Live Photo clips (confirmed by their metadata; photo no longer present)")
                : ("unconfirmed", "May be ordinary videos (short, with no photo, but no Live Photo metadata)"));

        // One section per kind of date problem, each file labelled with the date it has or would get.
        AddGalleryTab(dateProblemsTabPage, "Date Problems", "date-problem file", new Size(300, 300),
            () => _dates is { } dates
                ? _files.Where(dates.HasProblem).OrderBy(f => dates.Problems[f].Kind).ThenBy(f => dates.Problems[f].Date).ToList()
                : null,
            file => _dates?.Problems.TryGetValue(file, out var problem) == true && problem.Date is { } date
                ? $"{Path.GetFileName(file.Path)}  ({date:yyyy-MM-dd})"
                : Path.GetFileName(file.Path),
            group: file => _dates!.Problems[file].Kind switch
            {
                DateProblemKind.NoDate => ("none", "No capture date: would be filed under Undated"),
                DateProblemKind.Inferred => ("inferred", "No capture date: would be dated by neighbouring camera numbers"),
                DateProblemKind.Implausible => ("implausible", "Implausible capture date"),
                _ => ("misfiled", "In a Year\\Month folder for a different month"),
            });

        // The biggest files, largest first, whatever they are: where the space goes. Needs no
        // analysis, so it is filled as soon as a folder is scanned.
        AddGalleryTab(largestTabPage, "Largest Files", "large file", new Size(300, 300),
            () => _files.OrderByDescending(f => f.Length).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).Take(LargestFilesShown).ToList(),
            file => $"{Path.GetFileName(file.Path)}  ({FormatSize(file.Length)})");

        // One section per reason. Most of these cannot be drawn, so the box is small; the few
        // that the preview decoder copes with still show a picture.
        AddGalleryTab(unreadableTabPage, "Unreadable", "unreadable file", new Size(240, 240),
            () => _readability is { } readability
                ? _files.Where(readability.IsUnreadable).OrderBy(f => readability.Problems[f], StringComparer.OrdinalIgnoreCase).ToList()
                : null,
            file => Path.GetFileName(file.Path),
            group: file =>
            {
                string reason = _readability!.Problems[file];
                return (reason, reason);
            });
    }

    /// <summary>The clip's name and length, and its photo's path when that is not simply the same name alongside.</summary>
    private string ClipLabel(ImageFile file)
    {
        string name = Path.GetFileName(file.Path);
        if (_livePhotos?.Clips.TryGetValue(file, out var clip) != true)
        {
            return name;
        }
        string photo = clip!.Photo is { } p && !LivePhotoDetector.SameName(file, p) ? $" > {p.RelativePath}" : "";
        return $"{name}{photo}  ({VideoDecoder.FormatDuration(clip.Duration)})";
    }

    private void AddGalleryTab(TabPage page, string title, string noun, Size box, Func<List<ImageFile>?> wanted, Func<ImageFile, string> label,
        Func<ImageFile, (string Key, string Header)>? group = null, Func<ImageFile, bool>? highlight = null)
    {
        var tab = new GalleryTab
        {
            Page = page,
            Gallery = new ThumbnailGallery(box),
            Title = title,
            Noun = noun,
            Wanted = wanted,
            Label = label,
            Group = group,
            Highlight = highlight,
        };
        tab.Gallery.SelectedIndexChanged += (_, _) =>
        {
            UpdateCommandState();
            DescribeGallerySelection(tab);
        };
        tab.Gallery.ItemActivate += (_, _) => OpenInFilesTab(tab);
        page.Controls.Add(tab.Gallery);
        _galleryTabs.Add(tab);
    }

    private void ViewTabControl_SelectedIndexChanged(object? sender, EventArgs e)
    {
        if (ActiveGalleryTab is { } tab)
        {
            if (tab.Stale)
            {
                SyncGalleryTab(tab);
            }
            DescribeGallerySelection(tab);
        }
        UpdateCommandState();
    }

    /// <summary>Forgets every thumbnail; used when a different folder is loaded.</summary>
    private void ResetGalleryTabs()
    {
        foreach (var tab in _galleryTabs)
        {
            tab.Gallery.Reset();
        }
    }

    /// <summary>Updates each tab's caption, and the visible tab's thumbnails; hidden tabs catch up when next shown.</summary>
    private void UpdateGalleryTabs()
    {
        foreach (var tab in _galleryTabs)
        {
            var wanted = tab.Wanted();
            tab.Page.Text = wanted is null ? tab.Title : $"{tab.Title} ({wanted.Count:N0})";
            if (tab == ActiveGalleryTab)
            {
                SyncGalleryTab(tab, wanted);
            }
            else
            {
                tab.Stale = true;
            }
        }
    }

    private void SyncGalleryTab(GalleryTab tab) => SyncGalleryTab(tab, tab.Wanted());

    private void SyncGalleryTab(GalleryTab tab, List<ImageFile>? wanted)
    {
        tab.Stale = false;
        tab.Gallery.Sync(wanted ?? [], tab.Label, file => $"{file.RelativePath} ({FormatSize(file.Length)})", tab.Group, tab.Highlight);
    }

    private void DescribeGallerySelection(GalleryTab tab)
    {
        if (IsBusy || _runningAll)
        {
            return; // the status line is showing progress
        }

        var selected = tab.Gallery.SelectedFiles;
        if (selected.Count > 0)
        {
            statusLabel.Text = $"{selected.Count:N0} {tab.Noun}(s) selected ({FormatSize(selected.Sum(f => f.Length))}). Press Delete to move them to the Recycle Bin, or F8 to move them to the upload folder."
                + (selected is [var only] && GroupOf(only) is not null
                    ? " F9 compares its group side by side, F10 keeps only this one, F11 keeps this one and leaves the rest in the group, F12 keeps the whole group, Shift+Delete removes the whole group."
                    : "");
        }
        else if (tab.Wanted() is null)
        {
            statusLabel.Text = $"This tab fills in once the {tab.Noun} analysis has run.";
        }
        else
        {
            statusLabel.Text = $"{tab.Gallery.Items.Count:N0} {tab.Noun}(s). Select with Ctrl or Shift click (Ctrl+A for all"
                + (tab.Highlight is not null ? ", Ctrl+Shift+A for all but the best of each group" : "")
                + ") and press Delete; double-click one to open it in the Files tab.";
        }
    }

    /// <summary>
    /// In the Duplicates or Similar Shots tab, selects every thumbnail except the best copy
    /// or sharpest shot of each group, ready for Delete.
    /// </summary>
    private void SelectAllButBestMenuItem_Click(object? sender, EventArgs e)
    {
        if (ActiveGalleryTab is { Highlight: not null } tab)
        {
            tab.Gallery.SelectAllButHighlighted();
        }
    }

    /// <summary>Opens the double-clicked thumbnail's file in the Files tab, where it is previewed at full size.</summary>
    private void OpenInFilesTab(GalleryTab tab)
    {
        if (tab.Gallery.SelectedFiles is not [var file, ..])
        {
            return;
        }

        var target = imageListView.Items.Cast<ListViewItem>().FirstOrDefault(i => ReferenceEquals(i.Tag, file));
        if (target is null)
        {
            return;
        }

        viewTabControl.SelectedTab = filesTabPage;
        imageListView.SelectedItems.Clear();
        target.Selected = true;
        target.Focused = true;
        target.EnsureVisible();
        imageListView.Focus();
    }

    /// <summary>
    /// Moves the selected thumbnails' files to the Recycle Bin. One file goes straight away,
    /// like Delete in the Files tab; several ask first.
    /// </summary>
    private async Task DeleteSelectedThumbnailsAsync(GalleryTab tab)
    {
        var gallery = tab.Gallery;
        if (IsBusy || _runningAll || gallery.SelectedItems.Count == 0)
        {
            return;
        }

        var files = gallery.SelectedFiles;
        int index = gallery.SelectedIndices.Cast<int>().Min();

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
            statusLabel.Text = $"Moved {file.RelativePath} to the Recycle Bin. {gallery.Items.Count:N0} {tab.Noun}(s) remaining.";
        }
        else if (!await RemoveFilesAsync(files, $"selected {tab.Noun}s",
            $"Only the {tab.Noun}s you selected are moved.", defaultOk: true))
        {
            return;
        }

        // Selecting the next thumbnail rewrites the status line; keep the result message instead.
        string result = statusLabel.Text ?? "";
        gallery.SelectAt(index);
        statusLabel.Text = result;
        UpdateCommandState();
    }

    /// <summary>Moves the several rows selected in the Files tab to the Recycle Bin, after asking, and selects what follows.</summary>
    private async Task DeleteSelectedRowsAsync()
    {
        var files = SelectedFiles;
        int index = FirstIndexOf(files);
        if (await RemoveFilesAsync(files, "selected files", "Only the files you selected are moved.", defaultOk: true))
        {
            SelectAt(index);
        }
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
        _crops = null;
        ResetGalleryTabs();
        _blur = null;
        _screenshots = null;
        _readability = null;
        _hiddenDamage = null;
        _livePhotos = null;
        _dates = null;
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
            // A complete scan shows which cached files under this folder have gone.
            var present = _files.ToArray();
            _ = Task.Run(() => AnalysisCache.Shared.Prune(folder, present));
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

    private async void FindCroppedCopiesMenuItem_Click(object? sender, EventArgs e) => await FindCroppedCopiesAsync();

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
            steps.Add(FindCroppedCopiesAsync);
            steps.Add(FindBlurryAsync);
            steps.Add(FindScreenshotsAsync);
            steps.Add(FindUnreadableAsync);
            steps.Add(FindDateProblemsAsync); // after the Live Photo step, whose pairs it uses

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
            Add("orphaned clips", _livePhotos.ConfirmedOrphans);
        }
        if (_readability is not null)
        {
            Add("unreadable", _readability.Problems.Keys);
        }
        if (_blur is not null)
        {
            Add("blurry", _blur.Blurry(_settings.BlurLimit));
        }
        if (_screenshots is not null)
        {
            Add("screenshots", _screenshots.Features.Where(kv => kv.Value.IsScreenshot).Select(kv => kv.Key));
        }
        if (_similarShots is not null)
        {
            Add("similar shots (your call)", _similarShots.Alternates);
        }
        if (_crops is not null)
        {
            Add("cropped copies (your call)", _crops.Crops);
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
        int count = imageListView.SelectedItems.Count;
        bool hasSelection = count > 0;
        ImageFile? selected = count == 1 ? (ImageFile)imageListView.SelectedItems[0].Tag! : null;
        var others = selected is null ? null : OthersInGroup(selected);

        deleteContextMenuItem.Enabled = !busy && hasSelection;
        deleteContextMenuItem.Text = count > 1 ? $"Move {count:N0} files to &Recycle Bin..." : "Move to &Recycle Bin";
        moveSelectedContextMenuItem.Enabled = !busy && hasSelection;
        moveSelectedContextMenuItem.Text = count > 1 ? $"Move {count:N0} files to &upload folder..." : "Move to &upload folder...";
        var group = selected is null ? null : GroupOf(selected);
        deleteGroupContextMenuItem.Enabled = !busy && group is not null;
        keepGroupContextMenuItem.Enabled = !busy && group is not null;
        keepOneContextMenuItem.Enabled = !busy && group is not null;
        deleteGroupContextMenuItem.Text = group is null
            ? "Move whole &group to Recycle Bin"
            : $"Move whole &group ({group.Value.Files.Count:N0} files) to Recycle Bin";
        keepThisMenuItem.Enabled = !busy && others is not null;
        keepThisMenuItem.Text = others is null
            ? "&Keep this, move other copies to Recycle Bin"
            : $"&Keep this, move the other {others.Value.Files.Count:N0} {others.Value.What} to Recycle Bin";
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

    private Task<bool> FindCroppedCopiesAsync(string prefix = "") => RunAnalysisAsync(
        prefix + "Finding cropped copies",
        (progress, token) => new CroppedCopyFinder().FindAsync(ImageFiles, _duplicates, progress, token),
        report =>
        {
            _crops = report;
            RefreshList();
            statusLabel.Text = DescribeCroppedCopies(report);
            // The store is in memory now, so this is the moment to drop files that have gone.
            if (_currentFolder is { } folder)
            {
                CropFeatureStore.Shared.Prune(folder, _files);
            }
        });

    private static string DescribeCroppedCopies(CroppedCopyReport report) =>
        report.Groups.Count == 0
            ? $"No cropped copies among {report.FilesAnalysed:N0} image(s)."
            : $"{report.Crops.Count():N0} cropped copy(ies) of {report.Groups.Count:N0} picture(s) among {report.FilesAnalysed:N0} image(s). The original of each is highlighted; which to keep is yours to judge.";

    private static string DescribeSimilarShots(SimilarShotReport report)
    {
        var text = report.Groups.Count == 0
            ? $"No similar shots among {report.FilesAnalysed:N0} image(s)."
            : $"{report.Groups.Count:N0} group(s) of similar shots covering {report.Matches.Count:N0} file(s); the sharpest of each is highlighted, the other {report.Alternates.Count():N0} are yours to judge.";
        int matching = report.Groups.Count(g => g.Matching);
        if (matching > 0)
        {
            text += $" In {matching:N0} of the groups every shot shows the same as the sharpest, so that one can be kept without a look (Matching Shots tab).";
        }
        if (report.FilesUndated > 0)
        {
            text += $" {report.FilesUndated:N0} image(s) have no capture time and were compared only within their own folder.";
        }
        return text;
    }

    private Task<bool> FindBlurryAsync(string prefix = "") => RunAnalysisAsync(
        prefix + "Measuring focus and sharpness",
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
            _readability = WithHiddenDamage(report);
            RefreshList();
            statusLabel.Text = report.Problems.Count == 0
                ? $"All {report.FilesAnalysed:N0} file(s) can be decoded."
                : $"{report.Problems.Count:N0} of {report.FilesAnalysed:N0} file(s) cannot be shown. See the Issue column for the reason.";
        },
        imagesOnly: false);

    /// <summary>Adds what the thorough check found to a fresh report from the quick one.</summary>
    private ReadabilityReport WithHiddenDamage(ReadabilityReport report)
    {
        if (_hiddenDamage is not { Count: > 0 } hidden)
        {
            return report;
        }
        var listed = _files.ToHashSet();
        return report.With(hidden.Where(p => listed.Contains(p.Key)));
    }

    private async void FindHiddenDamageMenuItem_Click(object? sender, EventArgs e) => await FindHiddenDamageAsync();

    /// <summary>
    /// The thorough check: reads the data of every JPEG the quick check passed, for damage a
    /// decoder draws as noise without reporting it. What it finds joins the unreadable files.
    /// </summary>
    private Task<bool> FindHiddenDamageAsync()
    {
        var known = _readability;
        var files = _files.Where(f => !f.IsVideo && DamageAnalyser.IsJpegName(f.Path) && known?.IsUnreadable(f) != true).ToArray();
        if (files.Length == 0)
        {
            statusLabel.Text = "No JPEG pictures to check.";
            return Task.FromResult(true);
        }
        return RunAnalysisAsync(
            "Reading picture data",
            (progress, token) => DamageAnalyser.FindHiddenAsync(files, progress, token),
            found =>
            {
                var hidden = new Dictionary<ImageFile, string>(_hiddenDamage ?? new Dictionary<ImageFile, string>());
                foreach (var (file, reason) in found)
                {
                    hidden[file] = reason;
                }
                _hiddenDamage = hidden;
                _readability = WithHiddenDamage(_readability ?? new ReadabilityReport(new Dictionary<ImageFile, string>(), files.Length));
                RefreshList();
                statusLabel.Text = found.Count == 0
                    ? $"The data of all {files.Length:N0} JPEG picture(s) is sound."
                    : $"{found.Count:N0} of {files.Length:N0} JPEG picture(s) have damaged data that a viewer shows as noise or a blank band. They are listed in the Unreadable tab; File > Restore Damaged Pictures saves what is sound.";
            },
            imagesOnly: false);
    }

    /// <summary>
    /// Works out what is wrong with each damaged picture and what can be got back, shows that
    /// for the user to choose from, and writes the restored copies beside the damaged files.
    /// </summary>
    private async void RestoreDamagedMenuItem_Click(object? sender, EventArgs e)
    {
        if (IsBusy || _runningAll || _files.Count == 0)
        {
            return;
        }
        if (_readability is null && !await FindUnreadableAsync())
        {
            return;
        }
        if (_readability is not { } readability)
        {
            return;
        }

        var damaged = _files.Where(f => !f.IsVideo && readability.IsUnreadable(f)).ToArray();
        if (damaged.Length == 0)
        {
            statusLabel.Text = "No damaged pictures found. Analyse > Find Hidden Damage reads every JPEG's data for faults a viewer does not report.";
            return;
        }

        IReadOnlyList<DamageFinding>? findings = null;
        await RunAnalysisAsync(
            "Examining damaged pictures",
            (progress, token) => DamageAnalyser.AnalyseAsync(damaged, progress, token),
            result => findings = result,
            imagesOnly: false);
        if (findings is null)
        {
            return;
        }
        int restorable = findings.Count(f => f.CanRestore);
        statusLabel.Text = $"{restorable:N0} of {findings.Count:N0} damaged picture(s) can be restored.";

        using var dialog = new RestoreDialog(findings);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Chosen.Count == 0 || IsBusy || _currentFolder is not { } folder)
        {
            return;
        }

        var chosen = dialog.Chosen;
        bool recycle = dialog.RecycleOriginals;
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        _operationCts = cts;
        BeginOperation(determinate: true);
        progressBar.Maximum = chosen.Count;
        progressBar.Value = 0;
        _previewCts?.Cancel();
        ClearPreview();

        // Each picture is shown as it is done: the damaged file beside its restored copy.
        int recycled = 0;
        using var live = new RestoreProgressDialog(chosen, async (finding, option) =>
        {
            string path = await Task.Run(() => DamageAnalyser.Restore(finding, option), CancellationToken.None);
            var info = new FileInfo(path);
            _files.Add(new ImageFile(path, Path.GetRelativePath(folder, path), info.Length, info.LastWriteTime));
            progressBar.Value = Math.Min(progressBar.Maximum, progressBar.Value + 1);
            statusLabel.Text = $"Restoring pictures... {progressBar.Value:N0} of {chosen.Count:N0}";

            if (recycle)
            {
                await Task.Run(() => RecycleFile(finding.File.Path), CancellationToken.None);
                _files.Remove(finding.File);
                RemoveFromReports(finding.File);
                recycled++;
            }
            return path;
        });
        live.ShowDialog(this);
        int written = live.Written, failed = live.Failed;
        string? firstError = live.FirstError;
        bool stopped = live.Stopped || token.IsCancellationRequested;

        EndOperation(cts);
        RefreshList();
        statusLabel.Text = $"Restored {written:N0} picture(s); each copy is beside its damaged file."
            + (recycle ? $" {recycled:N0} damaged file(s) moved to the Recycle Bin." : " The damaged files are still listed as unreadable.")
            + (failed > 0 ? $" {failed:N0} failed (first: {firstError})." : "")
            + (stopped ? " Stopped before finishing." : "");
    }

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

    private async void FindDateProblemsMenuItem_Click(object? sender, EventArgs e) => await FindDateProblemsAsync();

    private Task<bool> FindDateProblemsAsync(string prefix = "") => RunAnalysisAsync(
        prefix + "Checking capture dates",
        (progress, token) => new DateChecker().AnalyseAsync(_files.ToArray(), _livePhotos, progress, token),
        report =>
        {
            _dates = report;
            RefreshList();
            statusLabel.Text = DescribeDates(report);
        },
        imagesOnly: false);

    private static string DescribeDates(DateReport report)
    {
        if (report.Problems.Count == 0)
        {
            return $"All {report.FilesAnalysed:N0} file(s) have a usable capture date.";
        }

        var parts = new List<string>();
        void Add(DateProblemKind kind, string text)
        {
            int count = report.Count(kind);
            if (count > 0)
            {
                parts.Add($"{count:N0} {text}");
            }
        }
        Add(DateProblemKind.NoDate, "with no date");
        Add(DateProblemKind.Inferred, "datable only by their neighbours");
        Add(DateProblemKind.Implausible, "with an implausible date");
        Add(DateProblemKind.Misfiled, "in the wrong month's folder");
        return $"{report.Problems.Count:N0} of {report.FilesAnalysed:N0} file(s) have a date problem: {string.Join(", ", parts)}. See the Date Problems tab.";
    }

    private static string DescribeLivePhotos(LivePhotoReport report)
    {
        if (report.Clips.Count == 0)
        {
            return $"No Live Photo clips among {report.VideosAnalysed:N0} video(s).";
        }

        var withPhoto = report.ClipsWithPhoto.ToList();
        int confirmed = report.ConfirmedOrphans.Count();
        int possibleVideos = report.PossibleVideos.Count();
        var text = $"{report.Clips.Count:N0} short clip(s) found: {withPhoto.Count:N0} Live Photo clip(s) still have their photo ({FormatSize(withPhoto.Sum(f => f.Length))}, removable via File menu)";
        int renamed = report.FoundByIdentifierAlone;
        text += renamed > 0 ? $" ({renamed:N0} found under a different name by identifier)" : "";
        text += confirmed > 0 ? $", {confirmed:N0} confirmed Live Photo clip(s) no longer do" : "";
        text += possibleVideos > 0 ? $", {possibleVideos:N0} with no photo may be ordinary videos (see the Orphaned Clips tab)." : ".";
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
        var clips = _livePhotos?.ConfirmedOrphans.ToList() ?? [];
        int possibleVideos = _livePhotos?.PossibleVideos.Count() ?? 0;
        await RemoveFilesAsync(clips, "orphaned Live Photo clips",
            "Their metadata confirms these are Live Photo clips, and they have no matching photo any more, so there is nothing for them to accompany."
            + (possibleVideos > 0
                ? $" {possibleVideos:N0} other short clip(s) with no photo may be ordinary videos and are left alone; review them in the Orphaned Clips tab."
                : ""));
    }

    private async void DeleteDuplicateCopiesMenuItem_Click(object? sender, EventArgs e)
    {
        var copies = _duplicates?.Matches.Where(kv => !kv.Value.IsBest).Select(kv => kv.Key).ToList() ?? [];
        int unsure = _duplicates?.Matches.Values.Count(m => !m.IsBest && !m.IsExact && m.Sameness == Sameness.Differs) ?? 0;
        await RemoveFilesAsync(copies, "duplicate copies",
            "The best copy of every group (highlighted in green) is kept. Every other member of every group is moved."
            + (unsure > 0
                ? $"\n\n{unsure:N0} of them do not look the same as the copy being kept: a closer comparison found a difference, as between two frames of a burst, a crop or an edit. "
                    + "Move Lesser Copy of Each Matching Pair leaves those alone."
                : ""));
    }

    /// <summary>What makes a pair one whose lesser file can go unseen, for a section heading.</summary>
    private static string DescribePair(DuplicateGroup group) => group.Pair switch
    {
        PairKind.Repaired => "a copy repaired after damage, and the same picture undamaged",
        PairKind.LooksSame => "the same picture, one copy smaller or more compressed",
        PairKind.Identical when group.Kind == DuplicateKind.Exact => "exact copies",
        PairKind.Identical => "the same picture pixel for pixel; only the files differ",
        _ => "",
    };

    /// <summary>
    /// Moves the lesser file of every matching pair: duplicate groups of exactly two whose
    /// second file is the same bytes or pixels as the first, looks the same and is no
    /// larger, or is a repaired copy of a picture the first holds undamaged.
    /// </summary>
    private async void DeletePairCopiesMenuItem_Click(object? sender, EventArgs e)
    {
        var pairs = _duplicates?.Groups.Where(g => g.Pair != PairKind.None).ToList() ?? [];
        int identical = pairs.Count(g => g.Pair == PairKind.Identical);
        int same = pairs.Count(g => g.Pair == PairKind.LooksSame);
        int repaired = pairs.Count(g => g.Pair == PairKind.Repaired);
        int others = (_duplicates?.Groups.Count ?? 0) - pairs.Count;
        var parts = new List<string>(3);
        if (identical > 0) parts.Add($"{identical:N0} the same bytes or pixels as the file kept");
        if (same > 0) parts.Add($"{same:N0} that look the same and are no larger");
        if (repaired > 0) parts.Add($"{repaired:N0} repaired after damage where the picture is also here undamaged");
        await RemoveFilesAsync(pairs.Select(g => g.Files[1]).ToList(), "lesser copies of matching pairs",
            "One file of each pair of duplicates is moved, and only where there are just the two and nothing needs judging: "
            + string.Join("; ", parts) + ". The Matching Pairs tab shows every pair, with the file that stays in green."
            + (others > 0 ? $"\n\n{others:N0} other duplicate group(s) are left as they are: three or more files, or two that differ in some way." : ""));
    }

    private static bool IsHeic(ImageFile file) =>
        Path.GetExtension(file.Path) is var extension
        && (extension.Equals(".heic", StringComparison.OrdinalIgnoreCase) || extension.Equals(".heif", StringComparison.OrdinalIgnoreCase));

    private static bool IsJpeg(ImageFile file) =>
        Path.GetExtension(file.Path) is var extension
        && (extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The HEIC files that have a JPEG of the same picture, so removing them loses nothing:
    /// a JPEG of the same name in the same folder (how a phone export pairs them), or, once
    /// the duplicate check has run, a JPEG in the same duplicate group.
    /// </summary>
    private List<ImageFile> HeicWithJpeg()
    {
        var jpegNames = _files.Where(IsJpeg)
            .Select(f => Path.ChangeExtension(f.Path, null))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _files.Where(IsHeic)
            .Where(f => jpegNames.Contains(Path.ChangeExtension(f.Path, null))
                || (_duplicates?.Matches.TryGetValue(f, out var match) == true && match.Group.Files.Any(IsJpeg)))
            .ToList();
    }

    private async void DeleteHeicWithJpegMenuItem_Click(object? sender, EventArgs e)
    {
        var twins = HeicWithJpeg();
        int alone = _files.Count(IsHeic) - twins.Count;
        await RemoveFilesAsync(twins, "HEIC files that have a JPEG",
            "Each has a JPEG of the same picture: one with the same name beside it"
            + (_duplicates is not null ? ", or one the duplicate check grouped it with" : "")
            + ". The JPEGs are kept."
            + (alone > 0 ? $" {alone:N0} HEIC file(s) with no JPEG are left alone." : "")
            + (_duplicates is null ? " Run Find Duplicates first to also catch JPEG copies under a different name." : ""));
    }

    private async void DeleteHeicMenuItem_Click(object? sender, EventArgs e)
    {
        var all = _files.Where(IsHeic).ToList();
        int alone = all.Count - HeicWithJpeg().Count;
        await RemoveFilesAsync(all, "HEIC files",
            "Every .heic file in the scanned folder and its subfolders is moved, whether or not it has a JPEG counterpart."
            + (alone > 0 ? $" {alone:N0} of them have no JPEG, so those pictures would be gone." : ""));
    }

    private async void KeepThisMenuItem_Click(object? sender, EventArgs e)
    {
        if (IsBusy || _runningAll || CommandFile is not { } keeper)
        {
            return;
        }

        if (OthersInGroup(keeper) is not { } others)
        {
            statusLabel.Text = $"{keeper.RelativePath} is not in a duplicate, similar-shot or cropped-copy group.";
            return;
        }

        // The group dissolves once only the keeper is left, so whatever takes its place is next.
        int index = FirstIndexOf(others.Files.Append(keeper));

        // No confirmation: the command says what it does, and the Recycle Bin is the way back.
        bool removed = await RemoveFilesAsync(others.Files, $"other {others.What} of {keeper.RelativePath}", "", confirm: false);
        if (removed)
        {
            SelectAt(index);
        }
    }

    /// <summary>
    /// Opens the selected file's duplicate or similar-shot group in the side-by-side compare
    /// view, then carries out what was decided there.
    /// </summary>
    private async void CompareGroupMenuItem_Click(object? sender, EventArgs e)
    {
        if (IsBusy || _runningAll || CommandFile is not { } selected)
        {
            return;
        }

        if (GroupOf(selected) is not { } group)
        {
            statusLabel.Text = $"{selected.RelativePath} is not in a duplicate, similar-shot or cropped-copy group.";
            return;
        }

        // The captions and the "best" mark are the ones the group's thumbnail tab shows.
        var tab = _galleryTabs.First(t => t.Page == group.Page);
        var items = group.Files.Select(f => new CompareItem(f, tab.Label(f), tab.Highlight?.Invoke(f) == true)).ToList();

        _previewCts?.Cancel();
        using var dialog = new CompareForm(group.GroupName, items, FormatSize, startWith: selected);
        dialog.ShowDialog(this);

        switch (dialog.Outcome)
        {
            case CompareOutcome.KeepAll:
                KeepGroupMenuItem_Click(sender, e);
                break;
            case CompareOutcome.Remove:
                int index = FirstIndexOf(group.Files);
                // Marking and pressing Enter (or F10) in the compare view was the confirmation.
                if (await RemoveFilesAsync(dialog.FilesToRemove, $"file(s) from {group.GroupName}", "", confirm: false))
                {
                    SelectAt(index);
                }
                break;
        }
    }

    /// <summary>
    /// The file the group commands act on: the selected row in the Files tab or the selected
    /// thumbnail in a thumbnail tab, when exactly one is selected.
    /// </summary>
    private ImageFile? CommandFile =>
        ActiveGalleryTab is { } tab
            ? (tab.Gallery.SelectedFiles is [var only] ? only : null)
            : imageListView.SelectedItems.Count == 1 ? (ImageFile)imageListView.SelectedItems[0].Tag! : null;

    /// <summary>The lowest position occupied by any of <paramref name="files"/> in whichever view is showing.</summary>
    private int FirstIndexOf(IEnumerable<ImageFile> files)
    {
        var members = files.ToHashSet();
        ListView view = ActiveGalleryTab is { } tab ? tab.Gallery : imageListView;
        return view.Items.Cast<ListViewItem>()
            .Where(i => members.Contains((ImageFile)i.Tag!))
            .Select(i => i.Index)
            .DefaultIfEmpty(0)
            .Min();
    }

    /// <summary>Selects the item at <paramref name="index"/> (or the last one) in whichever view is showing and gives it the focus.</summary>
    private void SelectAt(int index)
    {
        if (ActiveGalleryTab is { } tab)
        {
            // Selecting a thumbnail rewrites the status line; keep the message already there.
            string status = statusLabel.Text ?? "";
            tab.Gallery.SelectAt(index);
            statusLabel.Text = status;
            return;
        }
        if (imageListView.Items.Count == 0)
        {
            return;
        }
        var next = imageListView.Items[Math.Min(index, imageListView.Items.Count - 1)];
        imageListView.SelectedItems.Clear();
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
        if (IsBusy || _runningAll || CommandFile is not { } selected)
        {
            return;
        }

        if (GroupOf(selected) is not { } group)
        {
            statusLabel.Text = $"{selected.RelativePath} is not in a duplicate, similar-shot or cropped-copy group.";
            return;
        }

        int index = FirstIndexOf(group.Files);

        // No confirmation: Shift+Delete is a deliberate chord, and the Recycle Bin is the way back.
        bool removed = await RemoveFilesAsync(group.Files, $"files in {group.GroupName}", "", confirm: false);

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
        if (IsBusy || _runningAll || CommandFile is not { } selected)
        {
            return;
        }

        if (GroupOf(selected) is not { } group)
        {
            statusLabel.Text = $"{selected.RelativePath} is not in a duplicate, similar-shot or cropped-copy group.";
            return;
        }

        int index = FirstIndexOf(group.Files);
        foreach (var file in group.Files)
        {
            if (group.Page == duplicatesTabPage)
            {
                _duplicates = _duplicates?.Without(file);
            }
            else if (group.Page == similarShotsTabPage)
            {
                _similarShots = _similarShots?.Without(file);
            }
            else
            {
                _crops = _crops?.Without(file);
            }
        }

        _previewCts?.Cancel();
        RefreshList();
        statusLabel.Text = $"Kept all {group.Files.Count:N0} files in {group.GroupName}. {DescribeSavings(prefix: "Remaining potential savings")}";
        SelectAt(index);
        UpdateCommandState();
    }

    /// <summary>
    /// Keeps the selected file and takes it out of its group: it stops being flagged, nothing
    /// is moved, and the rest of the group stays as it was for a decision of its own. A group
    /// left with one member is dissolved, since there is nothing left to compare it with.
    /// </summary>
    private void KeepOneMenuItem_Click(object? sender, EventArgs e)
    {
        if (IsBusy || _runningAll || CommandFile is not { } selected)
        {
            return;
        }

        if (GroupOf(selected) is not { } group)
        {
            statusLabel.Text = $"{selected.RelativePath} is not in a duplicate, similar-shot or cropped-copy group.";
            return;
        }

        int index = FirstIndexOf([selected]);
        if (group.Page == duplicatesTabPage)
        {
            _duplicates = _duplicates?.Without(selected);
        }
        else if (group.Page == similarShotsTabPage)
        {
            _similarShots = _similarShots?.Without(selected);
        }
        else
        {
            _crops = _crops?.Without(selected);
        }

        _previewCts?.Cancel();
        RefreshList();
        var rest = group.Files.Where(f => f != selected).ToList();
        bool stillGrouped = rest.Count > 0 && GroupOf(rest[0]) is { } after && after.Page == group.Page;
        statusLabel.Text = $"Kept {selected.RelativePath} and took it out of {group.GroupName}. "
            + (stillGrouped ? $"The other {rest.Count:N0} stay in the group. " : "That left one file, so the group is gone. ")
            + DescribeSavings(prefix: "Remaining potential savings");
        SelectAt(index);
        UpdateCommandState();
    }

    /// <summary>
    /// The duplicate, similar-shot or cropped-copy group <paramref name="file"/> belongs to, if
    /// any, and the tab that shows it. A file can be in more than one kind: the group commands
    /// mean the kind whose tab is showing, and otherwise the first of those three it is in.
    /// </summary>
    private (IReadOnlyList<ImageFile> Files, string What, string GroupName, TabPage Page)? GroupOf(ImageFile file)
    {
        var active = ActiveGalleryTab?.Page;
        if (active == matchingShotsTabPage)
        {
            active = similarShotsTabPage; // the same groups, fewer of them
        }
        if (active != similarShotsTabPage && active != croppedTabPage && _duplicates?.Matches.TryGetValue(file, out var duplicate) == true)
        {
            return (duplicate.Group.Files.ToList(), "copies", $"duplicate group {duplicate.Group.Id}", duplicatesTabPage);
        }
        if (active != croppedTabPage && _similarShots?.Matches.TryGetValue(file, out var similar) == true)
        {
            return (similar.Group.Files.ToList(), "similar shots", $"similar-shot group {similar.Group.Id}", similarShotsTabPage);
        }
        if (_crops?.Matches.TryGetValue(file, out var crop) == true)
        {
            return (crop.Group.Files.ToList(), "members", $"cropped-copy group {crop.Group.Id}", croppedTabPage);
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
    private async Task<bool> RemoveFilesAsync(IReadOnlyList<ImageFile> files, string what, string explanation, bool defaultOk = false, bool confirm = true)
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
        if (confirm)
        {
            var answer = MessageBox.Show(this,
                $"Move {files.Count:N0} {what} ({FormatSize(total)}) to the Recycle Bin?\n\n{explanation}",
                $"Move {what} to Recycle Bin", MessageBoxButtons.OKCancel, MessageBoxIcon.Question,
                defaultOk ? MessageBoxDefaultButton.Button1 : MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.OK)
            {
                return false;
            }
        }

        var cts = new CancellationTokenSource();
        var token = cts.Token;
        _operationCts = cts;
        BeginOperation(determinate: true);
        progressBar.Maximum = files.Count;
        progressBar.Value = 0;
        _previewCts?.Cancel();
        ClearPreview();

        var (moved, failed, bytes) = await RecycleAsync(files, what, token);

        EndOperation(cts);
        RefreshList();
        statusLabel.Text = $"Moved {moved:N0} {what} ({FormatSize(bytes)}) to the Recycle Bin."
            + (failed > 0 ? $" {failed:N0} could not be moved." : "")
            + (token.IsCancellationRequested ? " Cancelled before finishing." : "")
            + $" {DescribeSavings(prefix: "Remaining potential savings")}";
        return true;
    }

    /// <summary>
    /// Moves <paramref name="files"/> to the Recycle Bin one by one, keeping the file list and
    /// every analysis result in step, until done or cancelled. The caller owns the operation.
    /// </summary>
    private async Task<(int Moved, int Failed, long Bytes)> RecycleAsync(IReadOnlyList<ImageFile> files, string what, CancellationToken token)
    {
        int moved = 0, failed = 0;
        long bytes = 0;
        progressBar.Maximum = files.Count;
        progressBar.Value = 0;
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
        return (moved, failed, bytes);
    }

    /// <summary>
    /// Keeps the sharpest shot of every matching group (see <see cref="SimilarShotGroup.Matching"/>)
    /// by moving it to the upload folder, and moves the other shots of those groups to the
    /// Recycle Bin, after one confirmation that shows both.
    /// </summary>
    private async void KeepMatchingShotsMenuItem_Click(object? sender, EventArgs e)
    {
        var matching = _similarShots?.Groups.Where(g => g.Matching).ToList() ?? [];
        if (matching.Count == 0)
        {
            statusLabel.Text = "No similar-shot group has every shot the same as its sharpest.";
            return;
        }
        await MoveToUploadAsync(matching.Select(g => g.Sharpest).ToList(), matching);
    }

    /// <summary>
    /// The second half of keeping the sharpest of each matching group: the other shots go to
    /// the Recycle Bin, for the groups whose sharpest shot is among <paramref name="arrived"/>
    /// in the upload folder. Returns what to add to the status line.
    /// </summary>
    private async Task<string> RecycleOtherShotsAsync(IReadOnlyList<SimilarShotGroup> matching, HashSet<ImageFile> arrived, bool cancelled)
    {
        var listed = _files.ToHashSet();
        var others = matching.Where(g => arrived.Contains(g.Sharpest)).SelectMany(g => g.Others).Where(listed.Contains).ToList();
        int heldBack = matching.Count(g => !arrived.Contains(g.Sharpest));
        string text = "";
        if (cancelled)
        {
            // Told to stop, so nothing more is touched.
            return others.Count > 0 ? $" The other {others.Count:N0} shot(s) of the groups already dealt with were left where they are." : "";
        }

        var going = others.ToHashSet();
        var clips = _livePhotos?.Clips.Count(kv => kv.Value.Photo is { } photo && going.Contains(photo)) ?? 0;
        if (others.Count > 0)
        {
            var cts = new CancellationTokenSource();
            _operationCts = cts;
            BeginOperation(determinate: true);
            var (moved, failed, bytes) = await RecycleAsync(others, "the other shots", cts.Token);
            EndOperation(cts);
            RefreshList();
            text += $" Moved the other {moved:N0} shot(s) of those groups ({FormatSize(bytes)}) to the Recycle Bin.";
            if (failed > 0) text += $" {failed:N0} could not be moved there.";
            if (cts.IsCancellationRequested) text += $" Cancelled with {others.Count - moved - failed:N0} still to go.";
            if (clips > 0) text += $" {clips:N0} Live Photo clip(s) belonged to them and are now without a photo.";
        }
        if (heldBack > 0)
        {
            text += $" {heldBack:N0} group(s) were left whole because the sharpest shot did not move.";
        }
        return text;
    }

    private async void MoveToUploadMenuItem_Click(object? sender, EventArgs e) => await MoveToUploadAsync(null);

    /// <summary>
    /// Moves the files selected in the showing tab to the upload folder, filed by year and
    /// month as the move of everything would file them, and selects whatever follows.
    /// </summary>
    private async void MoveSelectedToUploadMenuItem_Click(object? sender, EventArgs e)
    {
        var selected = SelectedFiles;
        if (selected.Count == 0)
        {
            return;
        }

        int index = FirstIndexOf(selected);
        if (await MoveToUploadAsync(selected))
        {
            SelectAt(index);
        }
    }

    /// <summary>
    /// Moves <paramref name="selected"/>, or everything still listed when it is null, into
    /// Year\Month folders under the upload folder, after showing where the files will go.
    /// Returns false when nothing was attempted.
    /// </summary>
    private async Task<bool> MoveToUploadAsync(IReadOnlyList<ImageFile>? selected, IReadOnlyList<SimilarShotGroup>? matching = null)
    {
        if (IsBusy || _runningAll || _files.Count == 0)
        {
            return false;
        }

        // The Live Photo clips of the selected photos, not selected themselves. They are planned
        // with the rest so the dialog can offer to take them along.
        var clips = new HashSet<ImageFile>();
        if (selected is not null && _livePhotos is { } livePhotos)
        {
            var chosen = selected.ToHashSet();
            clips.UnionWith(livePhotos.Clips.Where(kv => kv.Value.Photo is { } photo && chosen.Contains(photo) && !chosen.Contains(kv.Key)).Select(kv => kv.Key));
        }

        // Phase 1: read capture dates (cancellable, with progress).
        var planCts = new CancellationTokenSource();
        _operationCts = planCts;
        BeginOperation(determinate: true);
        progressBar.Maximum = selected?.Count ?? _files.Count;
        progressBar.Value = 0;
        statusLabel.Text = "Reading capture dates...";
        var planProgress = new Progress<AnalysisProgress>(p =>
        {
            // Reports arrive a moment after they are made: one that lands once the reading is over is stale.
            if (_operationCts != planCts || planCts.IsCancellationRequested) return;
            progressBar.Maximum = p.Total;
            progressBar.Value = Math.Min(p.Completed, p.Total);
            statusLabel.Text = $"Reading capture dates... {p.Completed:N0} of {p.Total:N0}";
        });

        OrganisePlan plan;
        try
        {
            plan = await PhotoOrganiser.PlanAsync(_files.ToArray(), selected is null ? null : [.. selected, .. clips], _livePhotos, planProgress, planCts.Token);
        }
        catch (OperationCanceledException)
        {
            statusLabel.Text = "Move cancelled.";
            return false;
        }
        catch (Exception ex)
        {
            statusLabel.Text = $"Could not read capture dates: {ex.Message}";
            return false;
        }
        finally
        {
            EndOperation(planCts);
        }

        // Phase 2: confirm destination.
        // What goes to the Recycle Bin afterwards is worked out now: a group is taken apart as its sharpest shot leaves the list.
        var others = matching?.SelectMany(g => g.Others).ToList() ?? [];
        using var dialog = matching is null
            ? new OrganiseDialog(plan, _settings.UploadFolder, IsFlagged, FormatSize, selection: selected is not null, clips)
            : new OrganiseDialog(plan, _settings.UploadFolder, IsFlagged, FormatSize, selection: true, clips,
                title: "Keep the Sharpest of Each Matching Group",
                subject: $"the sharpest shot of each of the {matching.Count:N0} matching group(s)",
                afterwards: $"Then the other {others.Count:N0} shot(s) of those groups ({FormatSize(others.Sum(f => f.Length))}) go to the Recycle Bin: "
                    + "each shows the same as the one kept (the Matching Shots tab has them side by side). "
                    + "A group whose sharpest shot cannot be moved is left whole.");
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            statusLabel.Text = "Move cancelled.";
            return false;
        }

        plan = dialog.Plan;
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
            // The last report lands after the move is over, and must not write over its result.
            if (_operationCts != cts) return;
            progressBar.Maximum = p.Total;
            progressBar.Value = Math.Min(p.Completed, p.Total);
            statusLabel.Text = $"Moving files to {root}... {p.Completed:N0} of {p.Total:N0}";
        });

        var arrived = new HashSet<ImageFile>();
        OrganiseResult result;
        try
        {
            result = await PhotoOrganiser.ExecuteAsync(plan, root, moved => { arrived.Add(moved); _files.Remove(moved); RemoveFromReports(moved); }, moveProgress, cts.Token);
        }
        catch (Exception ex)
        {
            statusLabel.Text = $"Move failed: {ex.Message}";
            RefreshList();
            return true;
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
        if (matching is not null)
        {
            text += await RecycleOtherShotsAsync(matching, arrived, result.Cancelled);
        }
        if (selected is not null) text += $" {_files.Count:N0} file(s) remaining.";
        statusLabel.Text = text;
        return true;
    }

    /// <summary>True when any analysis has flagged the file.</summary>
    private bool IsFlagged(ImageFile file) =>
        (_duplicates?.Matches.TryGetValue(file, out var m) == true && !m.IsBest)
        || (_similarShots?.Matches.TryGetValue(file, out var s) == true && !s.IsSharpest)
        || (_crops?.Matches.TryGetValue(file, out var c) == true && !c.IsOriginal)
        || _blur?.IsBlurry(file, _settings.BlurLimit) == true
        || _screenshots?.IsScreenshot(file) == true
        || _readability?.IsUnreadable(file) == true
        || _livePhotos?.IsClip(file) == true
        || _dates?.HasProblem(file) == true;

    private static void RecycleFile(string path) =>
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
            path,
            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);

    private void RemoveFromReports(ImageFile file)
    {
        _duplicates = _duplicates?.Without(file);
        _similarShots = _similarShots?.Without(file);
        _crops = _crops?.Without(file);
        _blur = _blur?.Without(file);
        _screenshots = _screenshots?.Without(file);
        _readability = _readability?.Without(file);
        _livePhotos = _livePhotos?.Without(file);
        _dates = _dates?.Without(file);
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
        using var dialog = new BlurThresholdDialog(_settings.BlurLimit);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Threshold == _settings.BlurLimit)
        {
            return;
        }

        _settings.BlurLimit = dialog.Threshold;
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
            // Also after a cancel or failure: what was measured before it stopped is still good.
            _ = Task.Run(() =>
            {
                AnalysisCache.Shared.Save();
                CropFeatureStore.Shared.SaveAndUnload();
            });
        }
    }

    private void ClearCacheMenuItem_Click(object? sender, EventArgs e)
    {
        if (IsBusy || _runningAll)
        {
            return;
        }
        int count = AnalysisCache.Shared.FileCount;
        AnalysisCache.Shared.Clear();
        CropFeatureStore.Shared.Clear();
        statusLabel.Text = $"Cleared the stored analysis results for {count:N0} file(s). The next analysis measures every file again.";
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
        int pairs = report.Groups.Count(g => g.Pair != PairKind.None);
        if (pairs > 0)
        {
            text += $" {pairs:N0} are matching pairs, whose lesser file can go without a look (Matching Pairs tab).";
        }
        if (report.FilesUndecodable > 0)
        {
            text += $" {report.FilesUndecodable:N0} file(s) could not be decoded.";
        }
        return text;
    }

    private string DescribeBlur(BlurReport report)
    {
        int blurry = report.CountBlurry(_settings.BlurLimit);
        var text = $"{blurry:N0} of {report.FilesAnalysed:N0} image(s) are blurred all over (blur {_settings.BlurLimit:0.#} or more in their sharpest part).";
        int unjudged = report.CountUnjudged();
        if (unjudged > 0)
        {
            text += $" {unjudged:N0} too dark or plain to judge were left out.";
        }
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
        var crops = _crops;
        var blur = _blur;
        var screenshots = _screenshots;
        var readability = _readability;
        var livePhotos = _livePhotos;
        var dates = _dates;
        double threshold = _settings.BlurLimit;
        bool hasResults = duplicates is not null || similarShots is not null || crops is not null || blur is not null || screenshots is not null || readability is not null || livePhotos is not null || dates is not null;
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
            if (dates?.Problems.TryGetValue(file, out var dateProblem) == true) issues.Add(dateProblem.Description);
            if (crops?.Matches.TryGetValue(file, out var crop) == true)
            {
                issues.Add(crop.IsOriginal ? crop.Describe() : $"{crop.Describe()}: {crop.Group.Original.RelativePath}");
            }
            return issues;
        }

        if (duplicates is not null)
        {
            // Grouped files first, in rank order (best first), so the ranking is visible.
            foreach (var group in duplicates.Groups)
            {
                string kind = group.Kind == DuplicateKind.Exact ? "exact copies" : group.Files.All(f => f.IsVideo) ? "similar videos" : "similar images";
                var listGroup = new ListViewGroup($"Duplicate group {group.Id}: {group.Files.Count} {kind}{(group.Pair != PairKind.None ? " (matching pair)" : "")}");
                imageListView.Groups.Add(listGroup);

                foreach (var file in group.Files)
                {
                    grouped.Add(file);
                    var match = duplicates.Matches[file];
                    var issues = CommonIssues(file, out bool blurry, out bool screenshot, out bool unreadable);
                    issues.Insert(0, match.Describe());

                    var item = CreateItem(file, issues, (file.IsVideo ? null : match.Quality?.Sharpness) ?? SharpnessOf(blur, file), DescribeDuplicate(match, file.IsVideo));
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
                var listGroup = new ListViewGroup($"Similar shots {group.Id}: {group.Files.Count} {group.DescribeSpan()}{(group.Matching ? " (matching)" : "")}");
                imageListView.Groups.Add(listGroup);

                foreach (var file in group.Files)
                {
                    grouped.Add(file);
                    var match = similarShots.Matches[file];
                    var issues = CommonIssues(file, out bool blurry, out bool screenshot, out bool unreadable);
                    issues.Insert(0, match.Describe());

                    var item = CreateItem(file, issues, match.Sharpness, match.IsSharpest ? null
                        : $"differs by {match.Distance} of 64 bits{(match.Look is { } look ? $", {look.Describe()}" : "")}");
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
            if (onlyFlagged && !blurry && !screenshot && !unreadable && !livePhoto && dates?.HasProblem(file) != true)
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
        UpdateGalleryTabs();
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
    private static string? DescribeDuplicate(DuplicateMatch match, bool isVideo)
    {
        var parts = new List<string>(3);
        if (match.Quality is { } quality)
        {
            // A video has a frame size but no sharpness score or camera EXIF to report.
            parts.Add(isVideo ? $"{quality.Width}x{quality.Height}" : $"{quality.Width}x{quality.Height}, sharpness {quality.Sharpness:0}");
            if (!isVideo && !match.IsBest && quality.DescribeWeaknesses() is { Length: > 0 } weaknesses)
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
        if (_blur?.Focus.TryGetValue(file, out var focus) == true && focus.Known)
        {
            details.Add($"blur {focus.Spread:0.0}");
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
        findCroppedCopiesMenuItem.Enabled = canAnalyse;
        findBlurryMenuItem.Enabled = canAnalyse;
        findScreenshotsMenuItem.Enabled = canAnalyse;
        findUnreadableMenuItem.Enabled = canAnalyse;
        findHiddenDamageMenuItem.Enabled = canAnalyse;
        restoreDamagedMenuItem.Enabled = canAnalyse && (_readability?.Problems.Keys.Any(f => !f.IsVideo) ?? true);
        findLivePhotosMenuItem.Enabled = !busy && _files.Any(f => f.IsVideo);
        findDateProblemsMenuItem.Enabled = canAnalyse;
        deleteLivePhotoClipsMenuItem.Enabled = !busy && _livePhotos?.ClipsWithPhoto.Any() == true;
        deleteOrphanClipsMenuItem.Enabled = !busy && _livePhotos?.ConfirmedOrphans.Any() == true;
        deleteDuplicateCopiesMenuItem.Enabled = !busy && _duplicates?.Groups.Count > 0;
        deletePairCopiesMenuItem.Enabled = !busy && _duplicates?.Groups.Any(g => g.Pair != PairKind.None) == true;
        deleteHeicMenuItem.Enabled = !busy && _files.Any(IsHeic);
        deleteHeicWithJpegMenuItem.Enabled = !busy && _files.Any(IsHeic) && HeicWithJpeg().Count > 0;
        moveToUploadMenuItem.Enabled = !busy && _files.Count > 0;
        keepMatchingShotsMenuItem.Enabled = !busy && _similarShots?.Groups.Any(g => g.Matching) == true;
        // Delete, the move of the selection and the group commands follow the visible tab.
        var galleryTab = ActiveGalleryTab;
        bool anySelected = galleryTab is not null ? galleryTab.Gallery.SelectedItems.Count > 0 : imageListView.SelectedItems.Count > 0;
        deleteMenuItem.Enabled = !busy && anySelected;
        moveSelectedToUploadMenuItem.Enabled = !busy && anySelected;
        bool inGroup = CommandFile is { } commandFile && GroupOf(commandFile) is not null;
        deleteGroupMenuItem.Enabled = !busy && inGroup;
        keepThisFileMenuItem.Enabled = !busy && inGroup;
        keepGroupMenuItem.Enabled = !busy && inGroup;
        keepOneMenuItem.Enabled = !busy && inGroup;
        compareGroupMenuItem.Enabled = !busy && inGroup;
        selectAllButBestMenuItem.Enabled = !busy && ActiveGalleryTab is { Highlight: not null } bestTab && bestTab.Gallery.Items.Count > 0;
    }

    /// <summary>
    /// Selecting a range of rows raises this once for every row in it, so the work is put off
    /// until the list has settled and then done once.
    /// </summary>
    private void ImageListView_SelectedIndexChanged(object? sender, EventArgs e)
    {
        if (_selectionChanging || !IsHandleCreated)
        {
            return;
        }
        _selectionChanging = true;
        BeginInvoke(ShowSelection);
    }

    /// <summary>Ctrl+A selects every row of the Files tab, as it does every thumbnail in the other tabs.</summary>
    private void ImageListView_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyData != (Keys.Control | Keys.A))
        {
            return;
        }

        imageListView.BeginUpdate();
        foreach (ListViewItem item in imageListView.Items)
        {
            item.Selected = true;
        }
        imageListView.EndUpdate();
        e.Handled = true;
        e.SuppressKeyPress = true;
    }

    /// <summary>
    /// Brings the commands and the preview in line with the rows selected in the Files tab.
    /// With several selected the preview shows the one with the focus, the last one clicked or
    /// moved to.
    /// </summary>
    private async void ShowSelection()
    {
        _selectionChanging = false;
        _previewCts?.Cancel();
        ClearPreview();
        UpdateCommandState();

        int count = imageListView.SelectedItems.Count;
        if (count == 0)
        {
            return;
        }

        var shown = imageListView.FocusedItem is { Selected: true } focused ? focused : imageListView.SelectedItems[0];
        var file = (ImageFile)shown.Tag!;
        if (count > 1 && !IsBusy && !_runningAll)
        {
            statusLabel.Text = $"{count:N0} files selected ({FormatSize(SelectedFiles.Sum(f => f.Length))}). Press Delete to move them to the Recycle Bin, or F8 to move them to the upload folder.";
        }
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
        AnalysisCache.Shared.Save();
        CropFeatureStore.Shared.SaveAndUnload();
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
