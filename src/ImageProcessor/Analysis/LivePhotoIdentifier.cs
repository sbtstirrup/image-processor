using System.Buffers.Binary;
using System.Text;

namespace ImageProcessor.Analysis;

/// <summary>
/// What a clip's movie header says about being half of a Live Photo.
/// <see cref="HasMarker"/> is true when either of Apple's Live Photo metadata keys is
/// present; <see cref="ContentIdentifier"/> is the value shared with the still, when it
/// could be read.
/// </summary>
public sealed record LivePhotoClipMetadata(bool HasMarker, string? ContentIdentifier);

/// <summary>
/// Reads the identifier an iPhone writes into both halves of a Live Photo: into the clip's
/// QuickTime metadata (key <c>com.apple.quicktime.content.identifier</c>) and into the
/// still's EXIF MakerNote (Apple tag 0x0011). Two files with the same value were recorded
/// together, whatever they have since been called.
/// </summary>
public static class LivePhotoIdentifier
{
    private static readonly byte[] ContentIdentifierKey = "com.apple.quicktime.content.identifier"u8.ToArray();
    private static readonly byte[] StillImageTimeKey = "com.apple.quicktime.still-image-time"u8.ToArray();

    /// <summary>A movie header larger than this is not a few-second clip's; it is not read.</summary>
    private const long MaxMovieHeaderBytes = 32 * 1024 * 1024;

    /// <summary>How much of a photo is searched for the MakerNote. EXIF sits at the front of a JPEG and near the front of a HEIC.</summary>
    private const int PhotoHeaderBytes = 256 * 1024;

    private const ushort ContentIdentifierTag = 0x0011;
    private const ushort AsciiType = 2;

    /// <summary>
    /// Reads the Live Photo metadata of a QuickTime/MP4 file. Only the movie header is read,
    /// not the video data. Ordinary videos, including ones shot on an iPhone, have neither
    /// key. A clip that has been re-encoded (by a messaging app, say) loses them, so no
    /// marker means "not known to be a Live Photo clip", not "is not one".
    /// </summary>
    public static LivePhotoClipMetadata ReadClip(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> header = stackalloc byte[16];
            long position = 0;
            while (position + 8 <= stream.Length)
            {
                stream.Position = position;
                stream.ReadExactly(header[..8]);
                long size = BinaryPrimitives.ReadUInt32BigEndian(header);
                int headerSize = 8;
                if (size == 1)
                {
                    stream.ReadExactly(header[8..]);
                    size = (long)BinaryPrimitives.ReadUInt64BigEndian(header[8..]);
                    headerSize = 16;
                }
                else if (size == 0)
                {
                    size = stream.Length - position; // the box runs to the end of the file
                }
                if (size < headerSize || position + size > stream.Length)
                {
                    break; // not a well-formed box structure
                }

                long bodySize = size - headerSize;
                if (header[4..8].SequenceEqual("moov"u8) && bodySize <= MaxMovieHeaderBytes)
                {
                    var body = new byte[bodySize];
                    stream.ReadExactly(body);
                    string? identifier = ReadClipIdentifier(body);
                    bool marker = identifier is not null
                        || body.AsSpan().IndexOf(ContentIdentifierKey) >= 0
                        || body.AsSpan().IndexOf(StillImageTimeKey) >= 0;
                    return new LivePhotoClipMetadata(marker, identifier);
                }
                position += size;
            }
        }
        catch (Exception)
        {
            // Unreadable or not a QuickTime file: nothing known.
        }
        return new LivePhotoClipMetadata(false, null);
    }

    /// <summary>
    /// The value of the content identifier key in a movie header: the key's position in the
    /// metadata key table ("keys") names the item in the value list ("ilst") that holds it.
    /// </summary>
    private static string? ReadClipIdentifier(ReadOnlySpan<byte> movie)
    {
        if (!TryFindBox(movie, "meta"u8, out var meta))
        {
            return null;
        }
        // QuickTime writes "meta" as a plain box; MP4 puts four bytes of version and flags first.
        if (!TryFindBox(meta, "keys"u8, out var keys))
        {
            if (meta.Length < 4 || !TryFindBox(meta[4..], "keys"u8, out keys))
            {
                return null;
            }
            meta = meta[4..];
        }
        if (!TryFindBox(meta, "ilst"u8, out var values) || keys.Length < 8)
        {
            return null;
        }

        uint count = BinaryPrimitives.ReadUInt32BigEndian(keys[4..]);
        int position = 8;
        uint index = 0;
        for (uint i = 1; i <= count && position + 8 <= keys.Length; i++)
        {
            int size = (int)BinaryPrimitives.ReadUInt32BigEndian(keys[position..]);
            if (size < 8 || position + size > keys.Length)
            {
                return null;
            }
            if (keys.Slice(position + 8, size - 8).SequenceEqual(ContentIdentifierKey))
            {
                index = i;
                break;
            }
            position += size;
        }
        if (index == 0)
        {
            return null;
        }

        Span<byte> itemType = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(itemType, index);
        // The value sits in a "data" box after four bytes of type and four of locale.
        if (!TryFindBox(values, itemType, out var item) || !TryFindBox(item, "data"u8, out var data) || data.Length <= 8)
        {
            return null;
        }
        return Clean(Encoding.ASCII.GetString(data[8..]));
    }

    /// <summary>Finds the first box of <paramref name="type"/> among the boxes laid end to end in <paramref name="boxes"/>.</summary>
    private static bool TryFindBox(ReadOnlySpan<byte> boxes, ReadOnlySpan<byte> type, out ReadOnlySpan<byte> content)
    {
        int position = 0;
        while (position + 8 <= boxes.Length)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(boxes[position..]);
            int headerSize = 8;
            if (size == 1)
            {
                if (position + 16 > boxes.Length)
                {
                    break;
                }
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(boxes[(position + 8)..]);
                headerSize = 16;
            }
            else if (size == 0)
            {
                size = boxes.Length - position;
            }
            if (size < headerSize || position + size > boxes.Length)
            {
                break;
            }
            if (boxes.Slice(position + 4, 4).SequenceEqual(type))
            {
                content = boxes.Slice(position + headerSize, (int)size - headerSize);
                return true;
            }
            position += (int)size;
        }
        content = default;
        return false;
    }

    /// <summary>
    /// Reads the content identifier from a JPEG or HEIC still's Apple MakerNote. Null for a
    /// photo that was not a Live Photo, was not taken on an iPhone, or has had its metadata
    /// stripped by an editor or messaging app.
    /// </summary>
    public static string? ReadPhoto(string path)
    {
        try
        {
            byte[] buffer;
            int read;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                buffer = new byte[(int)Math.Min(PhotoHeaderBytes, stream.Length)];
                read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            }
            var data = buffer.AsSpan(0, read);

            // The MakerNote opens with this signature and a big-endian marker, then a table of
            // 12-byte entries; offsets in it count from the start of the signature.
            int start = data.IndexOf("Apple iOS\0\0\u0001MM"u8);
            if (start < 0 || start + 16 > data.Length)
            {
                return null;
            }
            var note = data[start..];
            int entries = BinaryPrimitives.ReadUInt16BigEndian(note[14..]);
            for (int i = 0; i < entries; i++)
            {
                int entry = 16 + 12 * i;
                if (entry + 12 > note.Length)
                {
                    break;
                }
                if (BinaryPrimitives.ReadUInt16BigEndian(note[entry..]) != ContentIdentifierTag
                    || BinaryPrimitives.ReadUInt16BigEndian(note[(entry + 2)..]) != AsciiType)
                {
                    continue;
                }
                long length = BinaryPrimitives.ReadUInt32BigEndian(note[(entry + 4)..]);
                long offset = BinaryPrimitives.ReadUInt32BigEndian(note[(entry + 8)..]);
                if (length <= 4 || length > 256 || offset + length > note.Length)
                {
                    return null;
                }
                return Clean(Encoding.ASCII.GetString(note.Slice((int)offset, (int)length)));
            }
        }
        catch (Exception)
        {
            // Unreadable: no identifier known.
        }
        return null;
    }

    /// <summary>Trims padding and rejects anything too short to identify a photo.</summary>
    private static string? Clean(string value)
    {
        value = value.Trim('\0', ' ');
        return value.Length >= 8 ? value.ToUpperInvariant() : null;
    }
}
