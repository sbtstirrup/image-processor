using System.IO.Compression;
using System.Text.Json;
using ImageProcessor.Scanning;

namespace ImageProcessor.Analysis;

/// <summary>
/// Remembers the per-file measurements the analyses make (hashes, sharpness, screenshot
/// signals, readability, clip duration and so on) across runs, in one gzipped JSON file
/// under %LocalAppData%\ImageProcessor. A measurement is reused only while the file's
/// path, length and last-write time are unchanged. Grouping (which files are duplicates
/// of which) is not stored: it is quick to redo from the measurements and depends on
/// what else is in the folder.
/// </summary>
public sealed class AnalysisCache
{
    // Measurement kinds. The suffix is a version: bump it when the way a value is computed
    // changes, and the old values are simply never asked for again.
    public const string Signature = "signature.2";
    public const string CaptureTime = "captureTime.2";
    public const string CaptureDate = "captureDate.2";
    public const string ContentHash = "sha256.1";
    public const string Quality = "quality.4";
    public const string Sharpness = "sharpness.2";
    public const string Focus = "focus.1";
    public const string Screenshot = "screenshot.2";
    public const string Readability = "readability.2";
    public const string VideoDuration = "videoDuration.1";
    public const string VideoSignature = "videoSignature.1";
    public const string LivePhotoClip = "livePhotoClip.1";
    public const string PhotoIdentifier = "photoIdentifier.1";
    public const string JpegData = "jpegData.2";
    public const string ShotLook = "shotLook.1";

    private static readonly string DefaultPath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ImageProcessor", "analysis-cache.json.gz");

    /// <summary>The cache every analysis uses.</summary>
    public static AnalysisCache Shared { get; } = Load(DefaultPath);

    /// <summary>What is stored for one file: the size and time it had, and its measurements as JSON by kind.</summary>
    public sealed class Entry
    {
        public long Length { get; set; }
        public long Ticks { get; set; }
        public Dictionary<string, JsonElement> Values { get; set; } = [];
    }

    /// <summary>A sharpness of NaN or infinity must store and read back rather than throw.</summary>
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    private readonly string _path;
    private readonly object _gate = new();
    private readonly object _saveGate = new();
    private Dictionary<string, Entry> _entries;
    private bool _dirty;

    private AnalysisCache(string path, Dictionary<string, Entry> entries)
    {
        _path = path;
        _entries = entries;
    }

    public int FileCount
    {
        get { lock (_gate) return _entries.Count; }
    }

    public static AnalysisCache Load(string path)
    {
        Dictionary<string, Entry>? entries = null;
        try
        {
            if (File.Exists(path))
            {
                using var file = File.OpenRead(path);
                using var gzip = new GZipStream(file, CompressionMode.Decompress);
                entries = JsonSerializer.Deserialize<Dictionary<string, Entry>>(gzip);
            }
        }
        catch (Exception)
        {
            // Corrupt or unreadable cache: start empty; everything is simply measured again.
        }
        return new AnalysisCache(path, new Dictionary<string, Entry>(entries ?? [], StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Returns the stored <paramref name="kind"/> measurement of <paramref name="file"/>, or
    /// runs <paramref name="compute"/> and stores what it returns. A null result is stored
    /// too ("cannot be decoded" is as expensive to find out as anything else). An exception
    /// from <paramref name="compute"/> is not stored, so a passing failure is retried next time.
    /// </summary>
    public T GetOrCompute<T>(ImageFile file, string kind, Func<T> compute)
    {
        if (TryGet<T>(file, kind, out var cached))
        {
            return cached;
        }
        var value = compute();
        Set(file, kind, value);
        return value;
    }

    /// <summary>
    /// As <see cref="GetOrCompute{T}(ImageFile, string, Func{T})"/>, for a measurement that
    /// depends on something besides the file itself. What is stored is only used if
    /// <paramref name="usable"/> accepts it; a result that <paramref name="store"/> rejects is
    /// returned but not kept.
    /// </summary>
    public T GetOrCompute<T>(ImageFile file, string kind, Func<T, bool> usable, Func<T> compute, Func<T, bool>? store = null)
    {
        if (TryGet<T>(file, kind, out var cached) && cached is not null && usable(cached))
        {
            return cached;
        }
        var value = compute();
        if (store is null || store(value))
        {
            Set(file, kind, value);
        }
        return value;
    }

    /// <summary>
    /// As <see cref="GetOrCompute{T}(ImageFile, string, Func{T})"/>. A result that <paramref name="store"/> rejects is
    /// returned but not kept, for answers that may differ next time (a file that was locked).
    /// </summary>
    public async Task<T> GetOrComputeAsync<T>(ImageFile file, string kind, Func<Task<T>> compute, Func<T, bool>? store = null)
    {
        if (TryGet<T>(file, kind, out var cached))
        {
            return cached;
        }
        var value = await compute();
        if (store is null || store(value))
        {
            Set(file, kind, value);
        }
        return value;
    }

    private bool TryGet<T>(ImageFile file, string kind, out T value)
    {
        JsonElement json;
        lock (_gate)
        {
            if (!_entries.TryGetValue(file.Path, out var entry) || !Matches(entry, file) || !entry.Values.TryGetValue(kind, out json))
            {
                value = default!;
                return false;
            }
        }

        try
        {
            value = json.Deserialize<T>(JsonOptions)!;
            return true;
        }
        catch (Exception)
        {
            value = default!;
            return false; // stored in a shape this version cannot read: measure again
        }
    }

    private void Set<T>(ImageFile file, string kind, T value)
    {
        var json = JsonSerializer.SerializeToElement(value, JsonOptions);
        lock (_gate)
        {
            if (!_entries.TryGetValue(file.Path, out var entry) || !Matches(entry, file))
            {
                // New file, or one that has changed since: nothing measured before still holds.
                _entries[file.Path] = entry = new Entry { Length = file.Length, Ticks = file.LastWriteTime.Ticks };
            }
            entry.Values[kind] = json;
            _dirty = true;
        }
    }

    private static bool Matches(Entry entry, ImageFile file) =>
        entry.Length == file.Length && entry.Ticks == file.LastWriteTime.Ticks;

    /// <summary>
    /// Forgets files under <paramref name="folder"/> that a fresh scan of it did not find
    /// (deleted, moved or renamed), so the cache does not grow without limit.
    /// </summary>
    public void Prune(string folder, IEnumerable<ImageFile> present)
    {
        string prefix = System.IO.Path.TrimEndingDirectorySeparator(folder) + System.IO.Path.DirectorySeparatorChar;
        var keep = present.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            foreach (var path in _entries.Keys.Where(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !keep.Contains(p)).ToList())
            {
                _entries.Remove(path);
                _dirty = true;
            }
        }
    }

    /// <summary>
    /// Carries a file's measurements over to its new path after a move or rename, which
    /// leaves its contents, length and last-write time as they were.
    /// </summary>
    public void Rename(string oldPath, string newPath)
    {
        lock (_gate)
        {
            if (_entries.Remove(oldPath, out var entry))
            {
                _entries[newPath] = entry;
                _dirty = true;
            }
        }
    }

    /// <summary>Forgets everything, in memory and on disk.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            _dirty = false;
        }
        lock (_saveGate)
        {
            try { File.Delete(_path); } catch (Exception) { /* nothing to delete, or in use: the next save replaces it */ }
        }
    }

    /// <summary>Writes the cache to disk if anything changed since the last save. Safe to call from any thread.</summary>
    public void Save()
    {
        lock (_saveGate)
        {
            byte[] json;
            lock (_gate)
            {
                if (!_dirty)
                {
                    return;
                }
                json = JsonSerializer.SerializeToUtf8Bytes(_entries);
                _dirty = false;
            }

            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path)!);
                // Written beside the real file and swapped in, so a crash mid-write cannot leave half a cache.
                string temp = _path + ".tmp";
                using (var file = File.Create(temp))
                using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
                {
                    gzip.Write(json);
                }
                File.Move(temp, _path, overwrite: true);
            }
            catch (Exception)
            {
                // The cache only saves time; failing to write it must not fail an analysis.
                lock (_gate) _dirty = true;
            }
        }
    }
}
