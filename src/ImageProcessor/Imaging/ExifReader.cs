using System.Buffers.Binary;
using System.Text;

namespace ImageProcessor.Imaging;

/// <summary>The subset of EXIF metadata useful for telling camera photos from generated images.</summary>
public sealed record ExifInfo(string? Make, string? Model, string? Software, bool HasExposureData, string? DateTimeOriginal, string? SubSecTimeOriginal = null)
{
    /// <summary>True when the file carries the tags a camera writes (make/model or exposure settings).</summary>
    public bool LooksLikeCamera => HasExposureData || !string.IsNullOrWhiteSpace(Make) || !string.IsNullOrWhiteSpace(Model);
}

/// <summary>
/// Minimal EXIF reader for JPEG files. Reads only IFD0 and the Exif sub-IFD, and
/// never throws on malformed data: a file it cannot parse simply has no EXIF.
/// </summary>
public static class ExifReader
{
    private const ushort TagMake = 0x010F;
    private const ushort TagModel = 0x0110;
    private const ushort TagSoftware = 0x0131;
    private const ushort TagExifIfdPointer = 0x8769;
    private const ushort TagExposureTime = 0x829A;
    private const ushort TagFNumber = 0x829D;
    private const ushort TagIso = 0x8827;
    private const ushort TagDateTimeOriginal = 0x9003;
    private const ushort TagSubSecTimeOriginal = 0x9291;

    public static ExifInfo? Read(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var exif = FindExifSegment(stream);
            return exif is null ? null : Parse(exif);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Walks JPEG segments until the APP1 Exif segment or the start of scan data.</summary>
    private static byte[]? FindExifSegment(Stream stream)
    {
        Span<byte> header = stackalloc byte[4];
        if (stream.Read(header[..2]) != 2 || header[0] != 0xFF || header[1] != 0xD8)
        {
            return FindEmbeddedExif(stream); // not a JPEG
        }

        while (true)
        {
            if (stream.Read(header) != 4 || header[0] != 0xFF)
            {
                return null;
            }

            byte marker = header[1];
            int length = BinaryPrimitives.ReadUInt16BigEndian(header[2..]) - 2;
            if (marker == 0xDA || marker == 0xD9 || length < 0)
            {
                return null; // start of scan / end of image: no EXIF
            }

            if (marker == 0xE1 && length >= 6)
            {
                var data = new byte[length];
                if (stream.Read(data) != length)
                {
                    return null;
                }
                if (data[0] == (byte)'E' && data[1] == (byte)'x' && data[2] == (byte)'i' && data[3] == (byte)'f')
                {
                    return data[6..]; // skip "Exif\0\0"; the TIFF header follows
                }
                continue;
            }

            stream.Seek(length, SeekOrigin.Current);
        }
    }

    /// <summary>How much of a non-JPEG file is searched for its EXIF block.</summary>
    private const int EmbeddedSearchBytes = 512 * 1024;

    /// <summary>
    /// Finds the EXIF block of a file that is not a JPEG. A TIFF is one from its first byte;
    /// a HEIC carries the same "Exif" marker and TIFF header as a JPEG, near the front of the
    /// file. What follows the header is returned, as much as was read.
    /// </summary>
    private static byte[]? FindEmbeddedExif(Stream stream)
    {
        stream.Position = 0;
        var buffer = new byte[(int)Math.Min(EmbeddedSearchBytes, stream.Length)];
        int read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        var data = buffer.AsSpan(0, read);
        if (IsTiffHeader(data))
        {
            return data.ToArray();
        }

        int from = 0;
        while (from < data.Length)
        {
            int found = data[from..].IndexOf("Exif\0\0"u8);
            if (found < 0)
            {
                break;
            }
            int tiff = from + found + 6;
            if (IsTiffHeader(data[tiff..]))
            {
                return data[tiff..].ToArray();
            }
            from = tiff;
        }

        // Some writers leave out the "Exif" marker: look for a TIFF header whose first
        // directory follows it directly, which is how an EXIF block always starts.
        foreach (var header in (ReadOnlySpan<byte[]>)["MM\0*\0\0\0\u0008"u8.ToArray(), "II*\0\u0008\0\0\0"u8.ToArray()])
        {
            int found = data.IndexOf(header);
            if (found >= 0)
            {
                return data[found..].ToArray();
            }
        }
        return null;
    }

    private static bool IsTiffHeader(ReadOnlySpan<byte> data) =>
        data.Length >= 8 && (data[..4].SequenceEqual("II*\0"u8) || data[..4].SequenceEqual("MM\0*"u8));

    private static ExifInfo? Parse(byte[] tiff)
    {
        if (tiff.Length < 8)
        {
            return null;
        }

        bool little = tiff[0] == (byte)'I' && tiff[1] == (byte)'I';
        if (!little && !(tiff[0] == (byte)'M' && tiff[1] == (byte)'M'))
        {
            return null;
        }

        uint ifd0 = ReadU32(tiff, 4, little);
        string? make = null, model = null, software = null, dateTaken = null, subSeconds = null;
        bool hasExposure = false;
        uint exifIfd = 0;

        foreach (var (tag, type, count, valueOffset) in Entries(tiff, ifd0, little))
        {
            switch (tag)
            {
                case TagMake: make = ReadAscii(tiff, type, count, valueOffset, little); break;
                case TagModel: model = ReadAscii(tiff, type, count, valueOffset, little); break;
                case TagSoftware: software = ReadAscii(tiff, type, count, valueOffset, little); break;
                case TagExifIfdPointer: exifIfd = ReadU32(tiff, valueOffset, little); break;
            }
        }

        if (exifIfd != 0)
        {
            foreach (var (tag, type, count, valueOffset) in Entries(tiff, exifIfd, little))
            {
                switch (tag)
                {
                    case TagExposureTime:
                    case TagFNumber:
                    case TagIso:
                        hasExposure = true;
                        break;
                    case TagDateTimeOriginal:
                        dateTaken = ReadAscii(tiff, type, count, valueOffset, little);
                        break;
                    case TagSubSecTimeOriginal:
                        subSeconds = ReadAscii(tiff, type, count, valueOffset, little);
                        break;
                }
            }
        }

        return new ExifInfo(make, model, software, hasExposure, dateTaken, subSeconds);
    }

    /// <summary>Yields (tag, type, count, offset-of-value-field) for each entry in an IFD.</summary>
    private static IEnumerable<(ushort Tag, ushort Type, uint Count, int ValueOffset)> Entries(byte[] tiff, uint ifdOffset, bool little)
    {
        if (ifdOffset + 2 > tiff.Length)
        {
            yield break;
        }

        int count = ReadU16(tiff, (int)ifdOffset, little);
        for (int i = 0; i < count; i++)
        {
            int entry = (int)ifdOffset + 2 + i * 12;
            if (entry + 12 > tiff.Length)
            {
                yield break;
            }
            yield return (ReadU16(tiff, entry, little), ReadU16(tiff, entry + 2, little), ReadU32(tiff, entry + 4, little), entry + 8);
        }
    }

    private static string? ReadAscii(byte[] tiff, ushort type, uint count, int valueOffset, bool little)
    {
        if (type != 2 || count == 0 || count > 4096)
        {
            return null;
        }

        // Values of 4 bytes or fewer are stored inline; longer ones at an offset.
        int start = count <= 4 ? valueOffset : (int)ReadU32(tiff, valueOffset, little);
        if (start < 0 || start + count > tiff.Length)
        {
            return null;
        }

        var text = Encoding.ASCII.GetString(tiff, start, (int)count).TrimEnd('\0').Trim();
        return text.Length == 0 ? null : text;
    }

    private static ushort ReadU16(byte[] b, int offset, bool little) =>
        little ? BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(offset)) : BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(offset));

    private static uint ReadU32(byte[] b, int offset, bool little) =>
        little ? BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(offset)) : BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(offset));
}
