using ImageProcessor.Scanning;

namespace ImageProcessor.Analysis;

/// <summary>The spots found in one picture, and the size of the work picture their positions refer to. Empty when it could not be decoded.</summary>
public sealed record CropFeatureSet(int Width, int Height, CropFeature[] Features)
{
    public static CropFeatureSet Empty { get; } = new(0, 0, []);
}

/// <summary>
/// Keeps every picture's <see cref="CropFeatureSet"/> on disk between runs, so the cropped-copy
/// check decodes a picture once. It is a file of its own, read only when that check runs: at
/// about 3 KB a picture it is too bulky for <see cref="AnalysisCache"/>, which is loaded on
/// every start. As there, an entry is trusted while the file's size and modified time are
/// unchanged.
/// </summary>
public sealed class CropFeatureStore
{
    private const uint Magic = 0x46435049; // "IPCF"

    /// <summary>Changes whenever <see cref="CropFeatures"/> would give a different answer for the same picture.</summary>
    private const int Version = 1;

    /// <summary>Positions are stored as whole numbers of this fraction of a pixel.</summary>
    private const float PositionScale = 256f;

    private readonly string _path;
    private readonly object _gate = new();
    private Dictionary<string, Entry>? _entries;
    private bool _dirty;

    private sealed record Entry(long Length, long Ticks, CropFeatureSet Set);

    public CropFeatureStore(string path) => _path = path;

    /// <summary>The store the app uses.</summary>
    public static CropFeatureStore Shared { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ImageProcessor", "crop-features.bin"));

    /// <summary>The stored set for <paramref name="file"/>, or what <paramref name="compute"/> returns, which is then stored.</summary>
    public CropFeatureSet GetOrCompute(ImageFile file, Func<CropFeatureSet> compute)
    {
        lock (_gate)
        {
            if (Entries.TryGetValue(file.Path, out var entry) && entry.Length == file.Length && entry.Ticks == file.LastWriteTime.Ticks)
            {
                return entry.Set;
            }
        }
        var set = compute();
        lock (_gate)
        {
            Entries[file.Path] = new Entry(file.Length, file.LastWriteTime.Ticks, set);
            _dirty = true;
        }
        return set;
    }

    /// <summary>Drops entries under <paramref name="folder"/> for files that are no longer there.</summary>
    public void Prune(string folder, IEnumerable<ImageFile> present)
    {
        string prefix = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var keep = new HashSet<string>(present.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            foreach (var path in Entries.Keys.Where(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !keep.Contains(p)).ToList())
            {
                Entries.Remove(path);
                _dirty = true;
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            _dirty = false;
            try
            {
                File.Delete(_path);
            }
            catch (Exception)
            {
                // Left behind, it is rewritten or ignored next time.
            }
        }
    }

    /// <summary>Writes the store to disk if anything changed. Failure is not an error: it only costs time next run.</summary>
    public void Save()
    {
        lock (_gate)
        {
            if (!_dirty || _entries is null)
            {
                return;
            }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                string temporary = _path + ".tmp";
                using (var writer = new BinaryWriter(File.Create(temporary)))
                {
                    writer.Write(Magic);
                    writer.Write(Version);
                    writer.Write(_entries.Count);
                    foreach (var (path, entry) in _entries)
                    {
                        writer.Write(path);
                        writer.Write(entry.Length);
                        writer.Write(entry.Ticks);
                        writer.Write((ushort)entry.Set.Width);
                        writer.Write((ushort)entry.Set.Height);
                        writer.Write(entry.Set.Features.Length);
                        foreach (var feature in entry.Set.Features)
                        {
                            writer.Write((ushort)Math.Clamp(feature.X * PositionScale, 0, ushort.MaxValue));
                            writer.Write((ushort)Math.Clamp(feature.Y * PositionScale, 0, ushort.MaxValue));
                            writer.Write(feature.Level);
                            writer.Write(feature.Low);
                            writer.Write(feature.High);
                        }
                    }
                }
                File.Move(temporary, _path, overwrite: true);
                _dirty = false;
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>
    /// Saves, then lets go of what is in memory (some tens of megabytes for a large library);
    /// it is read back the next time the check runs.
    /// </summary>
    public void SaveAndUnload()
    {
        lock (_gate)
        {
            Save();
            if (!_dirty)
            {
                _entries = null;
            }
        }
    }

    private Dictionary<string, Entry> Entries => _entries ??= Load();

    private Dictionary<string, Entry> Load()
    {
        var entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(_path))
            {
                return entries;
            }
            using var reader = new BinaryReader(new BufferedStream(File.OpenRead(_path), 1 << 16));
            if (reader.ReadUInt32() != Magic || reader.ReadInt32() != Version)
            {
                return entries;
            }
            int count = reader.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                string path = reader.ReadString();
                long length = reader.ReadInt64(), ticks = reader.ReadInt64();
                int width = reader.ReadUInt16(), height = reader.ReadUInt16();
                var features = new CropFeature[reader.ReadInt32()];
                for (int k = 0; k < features.Length; k++)
                {
                    float x = reader.ReadUInt16() / PositionScale, y = reader.ReadUInt16() / PositionScale;
                    features[k] = new CropFeature(x, y, reader.ReadByte(), reader.ReadUInt64(), reader.ReadUInt64());
                }
                entries[path] = new Entry(length, ticks, new CropFeatureSet(width, height, features));
            }
        }
        catch (Exception)
        {
            // A damaged or half-written file: keep what was read and recompute the rest.
        }
        return entries;
    }
}
