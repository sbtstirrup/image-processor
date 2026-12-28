using System.Buffers.Binary;
using SkiaSharp;

namespace ImageProcessor.Imaging;

/// <summary>
/// The JPEG picture a camera stores inside its raw file, for showing on the camera's own
/// screen. Developing the raw data takes over a second a picture; this is the same shot,
/// already developed by the camera, and decodes like any JPEG. A Nikon NEF is a TIFF file
/// whose sub-directories each describe one picture: the raw data, and one or more JPEGs.
/// </summary>
public static class RawPreview
{
    public static readonly IReadOnlySet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".nef" };

    public static bool IsRaw(string path) => Extensions.Contains(Path.GetExtension(path));

    private const ushort TagOrientation = 0x0112;
    private const ushort TagSubDirectories = 0x014A;
    private const ushort TagJpegOffset = 0x0201;
    private const ushort TagJpegLength = 0x0202;
    private const int MaxDirectoryEntries = 512;
    private const long MaxJpegBytes = 64L * 1024 * 1024;

    /// <summary>
    /// The largest JPEG stored in the raw file at <paramref name="path"/> and the way up the
    /// camera recorded for the shot, or null if the file is not a raw file with one.
    /// </summary>
    public static (byte[] Jpeg, SKEncodedOrigin Origin)? Read(string path)
    {
        if (!IsRaw(path))
        {
            return null;
        }
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> header = stackalloc byte[8];
            if (stream.ReadAtLeast(header, 8, throwOnEndOfStream: false) < 8)
            {
                return null;
            }
            bool little = header[0] == (byte)'I' && header[1] == (byte)'I';
            if (!little && !(header[0] == (byte)'M' && header[1] == (byte)'M'))
            {
                return null;
            }

            var first = ReadDirectory(stream, U32(header[4..], little), little);
            var origin = first.TryGetValue(TagOrientation, out var o) && o.Values is [>= 1 and <= 8, ..] ? (SKEncodedOrigin)o.Values[0] : SKEncodedOrigin.TopLeft;

            (long Offset, long Length) best = Jpeg(first);
            if (first.TryGetValue(TagSubDirectories, out var subs))
            {
                foreach (uint offset in subs.Values)
                {
                    var candidate = Jpeg(ReadDirectory(stream, offset, little));
                    if (candidate.Length > best.Length) best = candidate;
                }
            }
            if (best.Length < 4 || best.Length > MaxJpegBytes || best.Offset <= 0 || best.Offset + best.Length > stream.Length)
            {
                return null;
            }

            var jpeg = new byte[best.Length];
            stream.Position = best.Offset;
            stream.ReadExactly(jpeg);
            return jpeg[0] == 0xFF && jpeg[1] == 0xD8 ? (jpeg, origin) : null;
        }
        catch (Exception)
        {
            return null; // unreadable or not laid out as expected: the caller falls back to developing the raw data
        }
    }

    private static (long Offset, long Length) Jpeg(Dictionary<ushort, (int Count, uint[] Values)> directory) =>
        directory.TryGetValue(TagJpegOffset, out var offset) && directory.TryGetValue(TagJpegLength, out var length) && offset.Values.Length > 0 && length.Values.Length > 0
            ? (offset.Values[0], length.Values[0])
            : (0, 0);

    /// <summary>The whole-number entries of the directory at <paramref name="offset"/>, by tag.</summary>
    private static Dictionary<ushort, (int Count, uint[] Values)> ReadDirectory(Stream stream, uint offset, bool little)
    {
        var entries = new Dictionary<ushort, (int, uint[])>();
        if (offset == 0 || offset + 2 > stream.Length)
        {
            return entries;
        }
        stream.Position = offset;
        Span<byte> two = stackalloc byte[2];
        stream.ReadExactly(two);
        int count = Math.Min((int)U16(two, little), MaxDirectoryEntries);
        var raw = new byte[count * 12];
        stream.ReadExactly(raw);

        for (int i = 0; i < count; i++)
        {
            var entry = raw.AsSpan(i * 12, 12);
            ushort tag = U16(entry, little), type = U16(entry[2..], little);
            uint n = U32(entry[4..], little);
            int size = type switch { 3 => 2, 4 or 13 => 4, _ => 0 }; // SHORT, LONG, IFD
            if (size == 0 || n == 0 || n > 16)
            {
                continue;
            }
            byte[] data = new byte[n * size];
            if (data.Length <= 4)
            {
                entry.Slice(8, data.Length).CopyTo(data);
            }
            else
            {
                long resume = stream.Position;
                stream.Position = U32(entry[8..], little);
                stream.ReadExactly(data);
                stream.Position = resume;
            }
            var values = new uint[n];
            for (int k = 0; k < n; k++)
            {
                values[k] = size == 2 ? U16(data.AsSpan(k * 2), little) : U32(data.AsSpan(k * 4), little);
            }
            entries[tag] = ((int)n, values);
        }
        return entries;
    }

    private static ushort U16(ReadOnlySpan<byte> data, bool little) =>
        little ? BinaryPrimitives.ReadUInt16LittleEndian(data) : BinaryPrimitives.ReadUInt16BigEndian(data);

    private static uint U32(ReadOnlySpan<byte> data, bool little) =>
        little ? BinaryPrimitives.ReadUInt32LittleEndian(data) : BinaryPrimitives.ReadUInt32BigEndian(data);
}
