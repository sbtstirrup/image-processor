namespace ImageProcessor;

public partial class MainForm : Form
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".heic"
    };

    private string? _currentFolder;

    public MainForm()
    {
        InitializeComponent();
    }

    private void BrowseButton_Click(object? sender, EventArgs e)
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
            LoadFolder(dialog.SelectedPath);
        }
    }

    private void LoadFolder(string folder)
    {
        _currentFolder = folder;
        folderTextBox.Text = folder;
        imageListView.Items.Clear();
        ClearPreview();

        var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(f => ImageExtensions.Contains(Path.GetExtension(f)))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        imageListView.BeginUpdate();
        foreach (var file in files)
        {
            var info = new FileInfo(file);
            var item = new ListViewItem(Path.GetRelativePath(folder, file)) { Tag = file };
            item.SubItems.Add(FormatSize(info.Length));
            item.SubItems.Add(info.LastWriteTime.ToString("yyyy-MM-dd HH:mm"));
            imageListView.Items.Add(item);
        }
        imageListView.EndUpdate();

        statusLabel.Text = $"{files.Count} image(s) found in {folder}";
    }

    private void ImageListView_SelectedIndexChanged(object? sender, EventArgs e)
    {
        ClearPreview();

        if (imageListView.SelectedItems.Count == 0)
        {
            return;
        }

        var path = (string)imageListView.SelectedItems[0].Tag!;
        try
        {
            // Load from a stream so the file is not locked while displayed.
            using var stream = File.OpenRead(path);
            previewPictureBox.Image = Image.FromStream(stream);
        }
        catch (Exception ex)
        {
            statusLabel.Text = $"Could not load preview: {ex.Message}";
        }
    }

    private void ClearPreview()
    {
        var old = previewPictureBox.Image;
        previewPictureBox.Image = null;
        old?.Dispose();
    }

    private void ExitMenuItem_Click(object? sender, EventArgs e) => Close();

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
