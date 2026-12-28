namespace ImageProcessor.Imaging;

/// <summary>
/// What <see cref="JpegInspector"/> found of one JPEG picture inside a file: where it starts,
/// how big it says it is, and how far down its data is sound. A picture is stored as rows of
/// blocks from the top; <see cref="GoodRows"/> of the <see cref="Rows"/> were read without fault.
/// </summary>
public sealed record JpegPicture
{
    /// <summary>Offset of the picture's first byte in the file.</summary>
    public required int Offset { get; init; }
    /// <summary>Just past the picture's last byte when it is complete; otherwise where the sound data stops.</summary>
    public int End { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    /// <summary>Stored in several passes over the whole picture rather than top to bottom.</summary>
    public bool Progressive { get; init; }
    /// <summary>The picture data was read block by block, so <see cref="GoodRows"/> is exact.</summary>
    public bool Walked { get; init; }
    /// <summary>Pixel height of one row of blocks: 8 or 16.</summary>
    public int RowHeight { get; init; }
    public int Rows { get; init; }
    public int GoodRows { get; init; }
    /// <summary>Every row is sound.</summary>
    public bool Complete { get; init; }
    /// <summary>The end-of-picture mark follows the last row.</summary>
    public bool Ended { get; init; }
    /// <summary>What stopped the reading, or null when nothing did.</summary>
    public string? Problem { get; init; }
    /// <summary>Where in the file the reading stopped.</summary>
    public int ProblemOffset { get; init; }

    /// <summary>Where the camera's metadata segment sits in the file, marker included; length 0 if there is none.</summary>
    public int ExifOffset { get; init; }
    public int ExifLength { get; init; }

    // What a cut-down copy is made from: see JpegInspector.CopyGoodRows.
    internal int HeightFieldOffset { get; init; }
    internal int DataStart { get; init; }
    internal int[] RowEnd { get; init; } = [];
    internal byte[] RowEndBitsLeft { get; init; } = [];
    /// <summary>Where the sound data stops: the file offset the fault is taken to begin at.</summary>
    internal int SoundEnd { get; init; }
    /// <summary>The tables and layout the picture data is read with; null unless it is read block by block.</summary>
    internal object? Layout { get; init; }

    /// <summary>Pixel rows that are sound.</summary>
    public int GoodHeight => Complete ? Height : Math.Min(Height, GoodRows * RowHeight);

    /// <summary>The share of the picture that is sound, 0 to 1.</summary>
    public double GoodFraction => Height > 0 ? (double)GoodHeight / Height : 0;

    public long Pixels => (long)Width * Height;
}

/// <summary>
/// Reads the structure of a JPEG file without decoding it to pixels, to say what is wrong with
/// a damaged one and how much of it can be saved.
/// <para>
/// A decoder asked for a damaged picture draws whatever the bytes happen to say: where a
/// recovered file runs on into part of some other file, that is a band of coloured noise,
/// with nothing to mark where the real picture stopped. Reading the data the way the format
/// defines it does mark the place, because data that is not this picture's soon breaks the
/// format's rules: a code that is not in the picture's own code tables, a block of more than
/// 64 values, a brightness out of range, a marker in the middle of a block, or a restart
/// marker missing from where the header says one falls.
/// </para>
/// <para>
/// File recovery tools hand back files in whole disk sectors, so damage begins on a sector
/// boundary. The rules are usually broken a little after the bad data starts, never before
/// it, so the sound part is taken to end at the 4 KB boundary before the fault. A 512-byte
/// sector of nothing but zeros inside the picture data is a sector the tool could not read.
/// </para>
/// </summary>
public static partial class JpegInspector
{
    private const int Sector = 512;
    private const int Cluster = 4096;

    public const string StopsEarly = "The file stops before the picture ends";
    public const string BlankPart = "Part of the file is blank (zeros)";
    private const string UnexpectedMarker = "Picture data is not valid (unexpected marker)";
    private const string UnknownCode = "Picture data is not valid (unknown code)";
    private const string BlockOverruns = "Picture data is not valid (block overruns)";

    /// <summary>
    /// The picture that starts at <paramref name="offset"/>, or null if no JPEG starts there
    /// or its header is too damaged to say how big it is.
    /// </summary>
    public static JpegPicture? Inspect(byte[] data, int offset = 0)
    {
        int limit = data.Length;
        if (offset < 0 || offset + 4 > limit || data[offset] != 0xFF || data[offset + 1] != 0xD8 || data[offset + 2] != 0xFF)
        {
            return null;
        }

        var dc = new Huffman?[4];
        var ac = new Huffman?[4];
        var quant = new int[4][];
        Component[]? components = null;
        int width = 0, height = 0, heightField = 0, restartInterval = 0, sofKind = -1, exifOffset = 0, exifLength = 0;

        int p = offset + 2;
        while (true)
        {
            if (p + 4 > limit || data[p] != 0xFF)
            {
                return null; // ends, or stops making sense, before any picture data
            }
            while (p < limit && data[p] == 0xFF) p++;
            if (p >= limit) return null;
            int marker = data[p++];
            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7))
            {
                continue; // markers with nothing after them
            }
            if (marker is 0x00 or 0xD9 || p + 2 > limit)
            {
                return null;
            }
            int length = (data[p] << 8) | data[p + 1];
            if (length < 2 || p + length > limit)
            {
                return null;
            }
            var segment = data.AsSpan(p + 2, length - 2);

            switch (marker)
            {
                case 0xC4: // code tables
                    if (!ReadTables(segment, dc, ac)) return null;
                    break;

                case 0xDB: // quantisation tables, each 64 values in zigzag order
                    for (var q = segment; q.Length > 0;)
                    {
                        int wide = q[0] >> 4, slot = q[0] & 15, size = wide == 0 ? 64 : 128;
                        if (wide > 1 || slot > 3 || q.Length < 1 + size) return null;
                        var table = new int[64];
                        for (int i = 0; i < 64; i++)
                        {
                            table[i] = wide == 0 ? q[1 + i] : (q[1 + i * 2] << 8) | q[2 + i * 2];
                        }
                        quant[slot] = table;
                        q = q[(1 + size)..];
                    }
                    break;

                case 0xDD: // restart interval
                    if (segment.Length < 2) return null;
                    restartInterval = (segment[0] << 8) | segment[1];
                    break;

                case >= 0xC0 and <= 0xCF when marker is not (0xC8 or 0xCC):
                    if (segment.Length < 6) return null;
                    sofKind = marker;
                    heightField = p + 3;
                    height = (segment[1] << 8) | segment[2];
                    width = (segment[3] << 8) | segment[4];
                    int count = segment[5];
                    if (width == 0 || height == 0 || count is 0 or > 4 || segment.Length < 6 + count * 3 || segment[0] != 8 && sofKind == 0xC0)
                    {
                        return null;
                    }
                    components = new Component[count];
                    for (int i = 0; i < count; i++)
                    {
                        int h = segment[7 + i * 3] >> 4, v = segment[7 + i * 3] & 15;
                        if (h is 0 or > 4 || v is 0 or > 4) return null;
                        components[i] = new Component { Id = segment[6 + i * 3], H = h, V = v, Tq = segment[8 + i * 3] & 3 };
                    }
                    break;

                case 0xE1 when exifLength == 0 && segment.StartsWith("Exif\0\0"u8):
                    exifOffset = p - 2;
                    exifLength = length + 2;
                    break;

                case 0xDA: // start of the picture data
                    if (components is null) return null;
                    return ReadPicture(data, offset, p + length, segment, components, dc, ac, quant, width, height, heightField, restartInterval, sofKind)
                        with { ExifOffset = exifOffset, ExifLength = exifLength };
            }
            p += length;
        }
    }

    /// <summary>
    /// Every other JPEG picture stored inside the file: the small previews a camera puts in
    /// the metadata, and anything a recovery tool ran together with the file. Largest first.
    /// </summary>
    public static List<JpegPicture> FindEmbedded(byte[] data, JpegPicture? main = null)
    {
        var found = new List<JpegPicture>();
        int skipTo = 0;
        for (int i = 0; i + 3 < data.Length; i++)
        {
            if (data[i] != 0xFF || data[i + 1] != 0xD8 || data[i + 2] != 0xFF || i == main?.Offset || i < skipTo)
            {
                continue;
            }
            // Some cameras write a second start mark before the main picture's tables: the same picture, not another.
            if (Inspect(data, i) is { } picture && picture.DataStart != main?.DataStart)
            {
                found.Add(picture);
                if (picture.Complete && picture.Ended)
                {
                    skipTo = picture.End; // its own thumbnail, if it has one, is not a separate find
                }
            }
        }
        found.Sort((a, b) => (b.Pixels * b.GoodFraction).CompareTo(a.Pixels * a.GoodFraction));
        return found;
    }

    /// <summary>
    /// A JPEG file holding the sound rows of <paramref name="picture"/> and nothing else: the
    /// original header (so the camera's metadata and embedded thumbnail are kept) with the
    /// height changed, the picture data up to the end of the last sound row, and the
    /// end-of-picture mark. No pixel is decoded or re-compressed, so what is kept is exactly
    /// what was in the damaged file. Null if the picture was not read block by block or has
    /// no sound row.
    /// </summary>
    public static byte[]? CopyGoodRows(byte[] data, JpegPicture picture)
    {
        if (!picture.Walked || picture.GoodRows <= 0 || picture.GoodRows > picture.RowEnd.Length)
        {
            return null;
        }

        int end = picture.RowEnd[picture.GoodRows - 1];
        int bitsLeft = picture.RowEndBitsLeft[picture.GoodRows - 1];
        int headerLength = picture.DataStart - picture.Offset;
        var output = new byte[headerLength + (end - picture.DataStart) + 3];
        Array.Copy(data, picture.Offset, output, 0, headerLength + (end - picture.DataStart));
        int n = headerLength + (end - picture.DataStart);

        // The last row stops part-way through a byte. The format pads a final byte with ones,
        // and a byte of all ones has to be followed by a zero so it is not read as a marker.
        if (bitsLeft > 0 && end > picture.DataStart)
        {
            bool stuffed = end - 2 >= picture.DataStart && data[end - 1] == 0x00 && data[end - 2] == 0xFF;
            if (!stuffed)
            {
                output[n - 1] |= (byte)((1 << bitsLeft) - 1);
                if (output[n - 1] == 0xFF)
                {
                    output[n++] = 0x00;
                }
            }
        }
        output[n++] = 0xFF;
        output[n++] = 0xD9;

        int goodHeight = picture.GoodHeight;
        int field = picture.HeightFieldOffset - picture.Offset;
        output[field] = (byte)(goodHeight >> 8);
        output[field + 1] = (byte)goodHeight;

        return n == output.Length ? output : output[..n];
    }

    private sealed class Component
    {
        public int Id, H, V, Tq, Dc, Ac, Prediction;
    }

    private static bool ReadTables(ReadOnlySpan<byte> segment, Huffman?[] dc, Huffman?[] ac)
    {
        while (segment.Length > 0)
        {
            if (segment.Length < 17) return false;
            int kind = segment[0] >> 4, slot = segment[0] & 15;
            int total = 0;
            for (int i = 1; i <= 16; i++) total += segment[i];
            if (kind > 1 || slot > 3 || total > 256 || segment.Length < 17 + total) return false;
            var table = Huffman.Build(segment.Slice(1, 16), segment.Slice(17, total));
            if (table is null) return false;
            (kind == 0 ? dc : ac)[slot] = table;
            segment = segment[(17 + total)..];
        }
        return true;
    }

    private static JpegPicture ReadPicture(byte[] data, int offset, int dataStart, ReadOnlySpan<byte> scanHeader,
        Component[] components, Huffman?[] dc, Huffman?[] ac, int[][] quant, int width, int height, int heightField, int restartInterval, int sofKind)
    {
        int hMax = components.Max(c => c.H), vMax = components.Max(c => c.V);
        bool single = components.Length == 1;
        int rowHeight = single ? 8 : 8 * vMax;
        int blocksAcross = single ? (width + 7) / 8 : (width + 8 * hMax - 1) / (8 * hMax);
        int rows = (height + rowHeight - 1) / rowHeight;

        var picture = new JpegPicture
        {
            Offset = offset,
            Width = width,
            Height = height,
            Progressive = sofKind == 0xC2,
            RowHeight = rowHeight,
            Rows = rows,
            HeightFieldOffset = heightField,
            DataStart = dataStart,
        };

        // Only the ordinary layout is read block by block: one pass, every colour channel in
        // it, the usual code. That is what cameras and phones write.
        bool walkable = sofKind is 0xC0 or 0xC1 && scanHeader.Length >= 1 + components.Length * 2 + 3 && scanHeader[0] == components.Length;
        if (walkable)
        {
            for (int i = 0; i < components.Length && walkable; i++)
            {
                var c = components[i];
                int tables = scanHeader[2 + i * 2];
                c.Dc = tables >> 4;
                c.Ac = tables & 15;
                walkable = scanHeader[1 + i * 2] == c.Id && c.Dc < 4 && c.Ac < 4 && dc[c.Dc] is not null && ac[c.Ac] is not null;
            }
        }
        if (!walkable)
        {
            return Skim(data, picture);
        }
        var layout = new Layout(components, dc, ac, quant, blocksAcross, rows, restartInterval);
        return Walk(data, picture, components, dc, ac, blocksAcross, restartInterval) with { Layout = layout };
    }

    /// <summary>
    /// Reads every block of the picture, stopping at the first thing that cannot be right.
    /// A blank sector is not proof on its own, since a flat area of a drawing can be stored as
    /// a run of zeros: it is the fault only if the picture does not then read through to its end.
    /// </summary>
    private static JpegPicture Walk(byte[] data, JpegPicture picture, Component[] components, Huffman?[] dc, Huffman?[] ac, int blocksAcross, int restartInterval)
    {
        var bits = new BitReader(data, picture.DataStart);
        int rows = picture.Rows;
        var rowEnd = new int[rows];
        var rowEndBits = new byte[rows];
        bool single = components.Length == 1;
        int unit = 0, restarts = 0, rowsRead = 0;

        for (int row = 0; row < rows && bits.Problem is null; row++)
        {
            for (int column = 0; column < blocksAcross && bits.Problem is null; column++, unit++)
            {
                if (restartInterval > 0 && unit > 0 && unit % restartInterval == 0)
                {
                    if (!bits.TakeRestart(restarts++ & 7)) break;
                    foreach (var c in components) c.Prediction = 0;
                }
                foreach (var c in components)
                {
                    int blocks = single ? 1 : c.H * c.V;
                    for (int b = 0; b < blocks && bits.Problem is null; b++)
                    {
                        ReadBlock(ref bits, ref c.Prediction, dc[c.Dc]!, ac[c.Ac]!);
                    }
                }
            }
            if (bits.Problem is null)
            {
                bits.Sync();
                rowEnd[row] = bits.Position;
                rowEndBits[row] = (byte)bits.BitsLeft;
                rowsRead++;
            }
        }

        picture = picture with { Walked = true, RowEnd = rowEnd, RowEndBitsLeft = rowEndBits };
        bool ended = false;
        int endMark = 0;
        if (bits.Problem is null)
        {
            // Every block read. The end-of-picture mark should follow; some cameras pad before it.
            bits.Sync();
            endMark = bits.Position;
            while (endMark + 1 < data.Length && !(data[endMark] == 0xFF && data[endMark + 1] == 0xD9) && endMark - bits.Position < 16) endMark++;
            ended = endMark + 1 < data.Length && data[endMark] == 0xFF && data[endMark + 1] == 0xD9;
            if (ended)
            {
                return picture with { GoodRows = rows, Complete = true, Ended = true, End = endMark + 2 };
            }
        }

        // Where the bad data began: at the first blank sector if there is one, at the end of a
        // file that simply stops, and otherwise at the cluster boundary before the fault.
        bool blank = bits.FirstBlank >= 0;
        string? problem = blank ? BlankPart : bits.Problem;
        int offset = blank ? bits.FirstBlank : bits.Problem is null ? bits.Position : bits.ProblemOffset;
        int boundary = blank ? offset : bits.Problem is null || bits.RanOut ? data.Length : offset / Cluster * Cluster;
        int good = 0;
        while (good < rowsRead && rowEnd[good] <= boundary) good++;

        return picture with
        {
            GoodRows = good,
            Complete = good == rows,
            End = good > 0 ? rowEnd[good - 1] : picture.DataStart,
            SoundEnd = boundary,
            Problem = good == rows ? "The end-of-picture mark is missing" : problem,
            ProblemOffset = offset,
        };
    }

    private static void ReadBlock(ref BitReader bits, ref int prediction, Huffman dc, Huffman ac)
    {
        int size = dc.Decode(ref bits);
        if (bits.Problem is not null) return;
        if (size is < 0 or > 11)
        {
            bits.Fail(UnknownCode);
            return;
        }
        prediction += bits.Receive(size);
        if (bits.Problem is not null) return;
        if (prediction is < -2048 or > 2047)
        {
            bits.Fail("Picture data is not valid (brightness out of range)");
            return;
        }

        for (int k = 1; k < 64;)
        {
            int symbol = ac.Decode(ref bits);
            if (bits.Problem is not null) return;
            int run = symbol >> 4;
            size = symbol & 15;
            if (symbol < 0 || size > 10)
            {
                bits.Fail(UnknownCode);
                return;
            }
            if (size == 0)
            {
                if (run == 0) return;            // end of block
                if (run != 15)
                {
                    bits.Fail(UnknownCode);
                    return;
                }
                k += 16;
                if (k > 64)
                {
                    bits.Fail(BlockOverruns);
                    return;
                }
                continue;
            }
            k += run;
            if (k > 63)
            {
                bits.Fail(BlockOverruns);
                return;
            }
            bits.Skip(size);
            if (bits.Problem is not null) return;
            k++;
        }
    }

    /// <summary>
    /// For a layout that is not read block by block: follows the markers to the end of the
    /// picture, which says whether it is all there but not how much of a damaged one is sound.
    /// </summary>
    private static JpegPicture Skim(byte[] data, JpegPicture picture)
    {
        int firstBlank = -1;
        JpegPicture Faulty(string problem, int at, int end) => firstBlank >= 0
            ? picture with { End = firstBlank, Problem = BlankPart, ProblemOffset = firstBlank }
            : picture with { End = Math.Max(picture.DataStart, end), Problem = problem, ProblemOffset = at };

        int p = picture.DataStart;
        while (p + 1 < data.Length)
        {
            byte b = data[p];
            if (b == 0 && firstBlank < 0 && p % Sector == 0 && p + Sector <= data.Length && IsBlank(data, p))
            {
                firstBlank = p;
            }
            if (b != 0xFF)
            {
                p++;
                continue;
            }
            int marker = data[p + 1];
            if (marker is 0x00 or 0xFF or (>= 0xD0 and <= 0xD7))
            {
                p += marker == 0xFF ? 1 : 2;
                continue;
            }
            if (marker == 0xD9)
            {
                return picture with { End = p + 2, GoodRows = picture.Rows, Complete = true, Ended = true };
            }
            // Another pass, or tables for one: skip the segment and carry on.
            if (p + 4 > data.Length) break;
            int length = (data[p + 2] << 8) | data[p + 3];
            if (marker is not (0xDA or 0xC4 or 0xDD or 0xDB or 0xDC or 0xFE or (>= 0xE0 and <= 0xEF)) || length < 2)
            {
                return Faulty(UnexpectedMarker, p, p / Cluster * Cluster);
            }
            p += 2 + length;
        }
        return Faulty(StopsEarly, data.Length, data.Length);
    }

    internal static bool IsBlank(byte[] data, int sectorStart) =>
        data.AsSpan(sectorStart, Sector).IndexOfAnyExcept((byte)0) < 0;

    /// <summary>One of the picture's code tables: which bit patterns stand for which values.</summary>
    private sealed class Huffman
    {
        private const int FastBits = 9;

        private readonly int[] _minCode = new int[17];
        private readonly int[] _maxCode = new int[17];
        private readonly int[] _first = new int[17];
        private readonly byte[] _values;
        /// <summary>For every 9-bit pattern that starts with a code of 9 bits or fewer: its length and value.</summary>
        private readonly ushort[] _fast = new ushort[1 << FastBits];
        private readonly ushort[] _codeOf = new ushort[256];
        private readonly byte[] _lengthOf = new byte[256];

        /// <summary>The code that stands for <paramref name="value"/>; false if the table has none.</summary>
        public bool TryEncode(int value, out int code, out int length)
        {
            code = _codeOf[value];
            length = _lengthOf[value];
            return length > 0;
        }

        private Huffman(byte[] values) => _values = values;

        public static Huffman? Build(ReadOnlySpan<byte> counts, ReadOnlySpan<byte> values)
        {
            var table = new Huffman(values.ToArray());
            int code = 0, index = 0;
            for (int length = 1; length <= 16; length++)
            {
                int count = counts[length - 1];
                table._first[length] = index;
                table._minCode[length] = code;
                table._maxCode[length] = count == 0 ? -1 : code + count - 1;
                if (code + count > 1 << length) return null; // more codes than the length allows
                for (int i = 0; i < count; i++)
                {
                    table._codeOf[values[index + i]] = (ushort)(code + i);
                    table._lengthOf[values[index + i]] = (byte)length;
                }
                if (length <= FastBits)
                {
                    for (int i = 0; i < count; i++)
                    {
                        int from = (code + i) << (FastBits - length);
                        table._fast.AsSpan(from, 1 << (FastBits - length)).Fill((ushort)((length << 8) | values[index + i]));
                    }
                }
                code = (code + count) << 1;
                index += count;
            }
            return table;
        }

        /// <summary>The next value in the data, or -1 if the bits are not one of the table's codes.</summary>
        public int Decode(ref BitReader bits)
        {
            int look = bits.Peek16();
            int fast = _fast[look >> (16 - FastBits)];
            if (fast != 0)
            {
                bits.Skip(fast >> 8);
                return fast & 0xFF;
            }
            for (int length = FastBits + 1; length <= 16; length++)
            {
                int code = look >> (16 - length);
                if (code <= _maxCode[length])
                {
                    bits.Skip(length);
                    return _values[_first[length] + code - _minCode[length]];
                }
            }
            return -1;
        }
    }

    /// <summary>
    /// Hands out the picture data in bits, and notices where it cannot go on. Bytes are taken
    /// several at a time, so reaching the end of the data or a marker is only a fault once
    /// more bits are asked for than were there.
    /// </summary>
    private struct BitReader(byte[] data, int start, int limit = -1)
    {
        private readonly int _limit = limit < 0 ? data.Length : Math.Min(limit, data.Length);
        /// <summary>Bits handed out so far.</summary>
        public long Consumed;

        private ulong _buffer;      // the bits not yet handed out, from the top down
        private int _bits;          // how many of them are real
        private readonly int _start = start;
        private int _next = start;  // the next byte to take
        private string? _blocked;   // why no more bytes can be taken
        private bool _blockedByEnd;

        /// <summary>After <see cref="Sync"/>: the byte after the last one used, which may be only part used.</summary>
        public int Position;
        /// <summary>After <see cref="Sync"/>: the bits of that last byte still unused.</summary>
        public int BitsLeft;
        /// <summary>Where the first blank sector in the data begins, or -1.</summary>
        public int FirstBlank = -1;
        public string? Problem;
        public int ProblemOffset;
        /// <summary>The problem is that the file ended.</summary>
        public bool RanOut;

        private void Refill()
        {
            while (_bits <= 56 && _blocked is null)
            {
                int p = _next;
                if (p >= _limit)
                {
                    (_blocked, _blockedByEnd) = (StopsEarly, true);
                    break;
                }
                byte b = data[p];
                if (b == 0 && FirstBlank < 0 && (p & (Sector - 1)) == 0 && p + Sector <= data.Length && IsBlank(data, p))
                {
                    FirstBlank = p;
                }
                if (b == 0xFF)
                {
                    // A real FF is followed by a zero to tell it from a marker.
                    if (p + 1 >= _limit)
                    {
                        (_blocked, _blockedByEnd) = (StopsEarly, true);
                        break;
                    }
                    if (data[p + 1] != 0)
                    {
                        _blocked = UnexpectedMarker;
                        break;
                    }
                    _next = p + 2;
                }
                else
                {
                    _next = p + 1;
                }
                _buffer |= (ulong)b << (56 - _bits);
                _bits += 8;
            }
        }

        /// <summary>The next 16 bits without using them; zeros stand in for any that are not there.</summary>
        public int Peek16()
        {
            if (_bits < 16) Refill();
            return (int)(_buffer >> 48);
        }

        public void Skip(int count)
        {
            if (count > _bits)
            {
                Refill();
                if (count > _bits)
                {
                    if (Problem is null)
                    {
                        Problem = _blocked;
                        RanOut = _blockedByEnd;
                        ProblemOffset = _next;
                    }
                    return;
                }
            }
            _buffer <<= count;
            _bits -= count;
            Consumed += count;
        }

        /// <summary>The next <paramref name="size"/> bits as the signed value the format stores in them.</summary>
        public int Receive(int size)
        {
            if (size == 0) return 0;
            if (_bits < size) Refill();
            int value = (int)(_buffer >> (64 - size));
            Skip(size);
            return value < 1 << (size - 1) ? value - (1 << size) + 1 : value;
        }

        public void Fail(string problem)
        {
            if (Problem is null)
            {
                Sync();
                Problem = problem;
                ProblemOffset = Position;
            }
        }

        /// <summary>Works out <see cref="Position"/> and <see cref="BitsLeft"/> from what is still held.</summary>
        public void Sync()
        {
            int p = _next;
            for (int whole = _bits >> 3; whole > 0; whole--)
            {
                // Step back over each whole byte still held: two bytes in the file if it was an FF and its zero.
                p -= p - 2 >= _start && data[p - 1] == 0x00 && data[p - 2] == 0xFF ? 2 : 1;
            }
            Position = p;
            BitsLeft = _bits & 7;
        }

        /// <summary>Steps over the restart marker due here. False, with the problem set, if it is not the one expected.</summary>
        public bool TakeRestart(int number)
        {
            if (Problem is not null) return false;
            Sync();
            int p = Position;
            _buffer = 0;
            _bits = 0;
            _blocked = null;
            _blockedByEnd = false;
            _next = p;
            if (p + 2 > _limit)
            {
                (Problem, RanOut, ProblemOffset) = (StopsEarly, true, _limit);
                return false;
            }
            if (data[p] != 0xFF || data[p + 1] != 0xD0 + number)
            {
                int sector = p / Sector * Sector;
                if (FirstBlank < 0 && sector + Sector <= data.Length && IsBlank(data, sector))
                {
                    FirstBlank = sector;
                }
                Fail("Picture data is not valid (restart marker out of place)");
                return false;
            }
            _next = p + 2;
            return true;
        }
    }
}
