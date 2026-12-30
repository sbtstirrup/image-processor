using ImageProcessor.Imaging;
using SkiaSharp;

namespace ImageProcessor.Analysis;

/// <summary>
/// A picture, or a part of one, reduced to a square grid of brightness whatever its shape,
/// for comparing two shots of one scene. Two exposures are never the same cell for cell the
/// way a copy is (see <see cref="PictureLook"/>): the camera moves a little between them and
/// the light is metered afresh. So the comparison first slides one picture over the other to
/// where they agree best, and then asks of each part of the frame whether it shows the same
/// thing.
/// </summary>
public sealed class ShotLook
{
    /// <summary>The grid a whole picture is reduced to.</summary>
    public const int Size = 256;

    /// <summary>A whole picture is cut into this many blocks each way.</summary>
    public const int BlocksAcross = 16;

    /// <summary>Longest side a whole picture is decoded to: several pixels to a cell.</summary>
    public const int DecodeSize = 1024;

    /// <summary>The coarsest grid one shot is looked for in the other on.</summary>
    private const int CoarseSize = 32;

    /// <summary>Furthest, in cells of the coarsest grid, that one shot is looked for from the other: an eighth of the frame.</summary>
    private const int CoarseReach = 4;

    /// <summary>
    /// Furthest, in cells, that a block may sit from where the slide of the whole frame puts
    /// it: a turn of the camera or a step forward moves the edges more than the middle.
    /// </summary>
    private const int LocalReach = 3;

    private readonly int _size;
    private readonly int _blocksAcross;

    /// <summary>The grid at full size, softened, then halved down to <see cref="CoarseSize"/>.</summary>
    private readonly float[][] _levels;

    /// <summary>The full grid moved half a cell right, half a cell down, and both: made when first compared against.</summary>
    private float[][]? _halfSteps;

    private ShotLook(float[] luma, int size, int blocksAcross, double aspect, int width, int height, bool soften)
    {
        _size = size;
        _blocksAcross = blocksAcross;
        Aspect = aspect;
        Width = width;
        Height = height;
        var levels = new List<float[]> { soften ? Soften(luma, size) : luma };
        for (; size > CoarseSize; size /= 2)
        {
            levels.Add(Halve(levels[^1], size));
        }
        _levels = [.. levels];
    }

    private int Block => _size / _blocksAcross;

    /// <summary>Width over height, the way up the picture is shown.</summary>
    public double Aspect { get; }

    /// <summary>The picture's own size in pixels, as stored.</summary>
    public int Width { get; }

    public int Height { get; }

    public long PixelCount => (long)Width * Height;

    /// <summary>Null if the file cannot be decoded, or is not all there.</summary>
    public static ShotLook? Read(string path, CancellationToken cancellationToken = default)
    {
        using var decoded = ImageDecoder.Decode(path, DecodeSize, out bool complete, cancellationToken);
        // A raw file is seen through its preview, which is never "complete": that is no fault here.
        bool whole = complete || RawPreview.IsRaw(path);
        return whole ? From(decoded, ImageDecoder.GetInfo(path) is { } info ? (info.Width, info.Height) : null) : null;
    }

    /// <summary>
    /// The look of a picture already decoded. <paramref name="size"/> must be
    /// <see cref="CoarseSize"/> times a power of two, and a multiple of <paramref name="blocksAcross"/>.
    /// <paramref name="soften"/> is for a whole frame; a face is compared as it is, since an eye
    /// that closed is itself a detail only a cell or two high.
    /// </summary>
    public static ShotLook? From(SKBitmap? decoded, (int Width, int Height)? stored = null, int size = Size, int blocksAcross = BlocksAcross, bool soften = true)
    {
        if (decoded is null || decoded.Width < CoarseSize || decoded.Height < CoarseSize)
        {
            return null;
        }
        var luma = GrayImage.FromBitmap(decoded);
        return new ShotLook(luma.Resize(size, size).Pixels, size, blocksAcross, (double)decoded.Width / decoded.Height, stored?.Width ?? decoded.Width, stored?.Height ?? decoded.Height, soften);
    }

    /// <summary>
    /// The grid with each cell spread over its neighbours (1 4 6 4 1 each way). What is finer
    /// than a cell or two is grain, focus and the exact place the camera stood, none of which
    /// two takes share; what is left is what the picture shows.
    /// </summary>
    private static float[] Soften(float[] cells, int size)
    {
        var across = new float[cells.Length];
        var result = new float[cells.Length];
        for (int y = 0; y < size; y++)
        {
            int row = y * size;
            for (int x = 0; x < size; x++)
            {
                across[row + x] = (cells[row + Math.Max(x - 2, 0)] + 4 * cells[row + Math.Max(x - 1, 0)] + 6 * cells[row + x]
                    + 4 * cells[row + Math.Min(x + 1, size - 1)] + cells[row + Math.Min(x + 2, size - 1)]) / 16;
            }
        }
        for (int y = 0; y < size; y++)
        {
            int up2 = Math.Max(y - 2, 0) * size, up1 = Math.Max(y - 1, 0) * size, row = y * size;
            int down1 = Math.Min(y + 1, size - 1) * size, down2 = Math.Min(y + 2, size - 1) * size;
            for (int x = 0; x < size; x++)
            {
                result[row + x] = (across[up2 + x] + 4 * across[up1 + x] + 6 * across[row + x] + 4 * across[down1 + x] + across[down2 + x]) / 16;
            }
        }
        return result;
    }

    private float[][] HalfSteps()
    {
        if (_halfSteps is { } made)
        {
            return made;
        }
        var cells = _levels[0];
        int size = _size;
        float[] right = new float[cells.Length], down = new float[cells.Length], both = new float[cells.Length];
        for (int y = 0; y < size; y++)
        {
            int row = y * size, next = Math.Min(y + 1, size - 1) * size;
            for (int x = 0; x < size; x++)
            {
                int beside = Math.Min(x + 1, size - 1);
                right[row + x] = (cells[row + x] + cells[row + beside]) / 2;
                down[row + x] = (cells[row + x] + cells[next + x]) / 2;
                both[row + x] = (cells[row + x] + cells[row + beside] + cells[next + x] + cells[next + beside]) / 4;
            }
        }
        // Looks are compared from several threads at once; making it twice does no harm.
        return _halfSteps = [right, down, both];
    }

    private static float[] Halve(float[] cells, int size)
    {
        int half = size / 2;
        var result = new float[half * half];
        for (int y = 0; y < half; y++)
        {
            for (int x = 0; x < half; x++)
            {
                int i = 2 * y * size + 2 * x;
                result[y * half + x] = (cells[i] + cells[i + 1] + cells[i + size] + cells[i + size + 1]) / 4;
            }
        }
        return result;
    }

    /// <summary>
    /// How <paramref name="other"/> differs from this shot. The two are slid over each other
    /// to where they agree best; each block of this one is then looked for in the other
    /// within a few cells of where that puts it.
    /// </summary>
    public ShotDifference CompareTo(ShotLook other)
    {
        if (other._size != _size || other._blocksAcross != _blocksAcross)
        {
            throw new ArgumentException("The two looks must be on the same grid.", nameof(other));
        }

        // Where the other shot sits: found on the coarsest grid, then refined on each finer one.
        int dx = 0, dy = 0;
        for (int level = _levels.Length - 1; level >= 0; level--)
        {
            int size = _size >> level;
            int reach = level == _levels.Length - 1 ? CoarseReach : 1;
            dx *= 2;
            dy *= 2;
            double best = double.NegativeInfinity;
            int bestX = dx, bestY = dy;
            for (int sy = dy - reach; sy <= dy + reach; sy++)
            {
                for (int sx = dx - reach; sx <= dx + reach; sx++)
                {
                    double r = Likeness(_levels[level], other._levels[level], size, 0, 0, size, size, sx, sy, out _, out _, out _, out _);
                    // Of two places as good as each other, the nearer: a plain frame fits anywhere.
                    r -= 1e-6 * (Math.Abs(sx) + Math.Abs(sy));
                    if (r > best)
                    {
                        best = r;
                        bestX = sx;
                        bestY = sy;
                    }
                }
            }
            dx = bestX;
            dy = bestY;
        }

        var mine = _levels[0];
        var theirs = other._levels[0];
        var halfSteps = other.HalfSteps();
        Likeness(mine, theirs, _size, 0, 0, _size, _size, dx, dy, out double meanMine, out double meanTheirs, out _, out _);
        double level0 = meanTheirs - meanMine;

        var blocks = new float[_blocksAcross * _blocksAcross];
        double plainGap = 0;
        int judged = 0, detailed = 0;
        for (int by = 0; by < _blocksAcross; by++)
        {
            for (int bx = 0; bx < _blocksAcross; bx++)
            {
                int left = bx * Block, top = by * Block;
                blocks[by * _blocksAcross + bx] = float.NaN;
                if (left + dx < 0 || top + dy < 0 || left + dx + Block > _size || top + dy + Block > _size)
                {
                    continue; // slid off the edge of the other shot
                }
                judged++;
                Likeness(mine, theirs, _size, left, top, Block, Block, dx, dy, out double a, out double b, out double va, out double vb);
                if (Math.Max(va, vb) < ShotDifference.DetailVariance)
                {
                    // Nothing to see in either: only the level can differ.
                    plainGap = Math.Max(plainGap, Math.Abs(b - a - level0));
                    continue;
                }
                detailed++;
                double best = -1;
                for (int ly = -LocalReach; ly <= LocalReach; ly++)
                {
                    for (int lx = -LocalReach; lx <= LocalReach; lx++)
                    {
                        int sx = dx + lx, sy = dy + ly;
                        if (left + sx < 0 || top + sy < 0 || left + sx + Block > _size || top + sy + Block > _size)
                        {
                            continue;
                        }
                        best = Math.Max(best, Likeness(mine, theirs, _size, left, top, Block, Block, sx, sy, out _, out _, out _, out _));
                        // And half a cell further each way: the camera does not move by whole cells.
                        foreach (var step in halfSteps)
                        {
                            if (left + sx + Block < _size && top + sy + Block < _size)
                            {
                                best = Math.Max(best, Likeness(mine, step, _size, left, top, Block, Block, sx, sy, out _, out _, out _, out _));
                            }
                        }
                    }
                }
                blocks[by * _blocksAcross + bx] = (float)best;
            }
        }

        return new ShotDifference(dx / (double)_size, dy / (double)_size, level0, plainGap, judged, detailed, blocks, Math.Abs(Aspect / other.Aspect - 1));
    }

    /// <summary>
    /// The correlation of a rectangle of <paramref name="a"/> with the same rectangle of
    /// <paramref name="b"/> moved by (<paramref name="dx"/>, <paramref name="dy"/>), over the
    /// part of it that lies inside both. Zero when either side has nothing in it.
    /// </summary>
    private static double Likeness(float[] a, float[] b, int size, int left, int top, int width, int height, int dx, int dy,
        out double meanA, out double meanB, out double varianceA, out double varianceB)
    {
        int x0 = Math.Max(left, -dx), x1 = Math.Min(left + width, size - dx);
        int y0 = Math.Max(top, -dy), y1 = Math.Min(top + height, size - dy);
        meanA = meanB = varianceA = varianceB = 0;
        int n = (x1 - x0) * (y1 - y0);
        if (x1 <= x0 || y1 <= y0)
        {
            return 0;
        }
        double sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0;
        for (int y = y0; y < y1; y++)
        {
            int ia = y * size + x0, ib = (y + dy) * size + x0 + dx;
            for (int x = x0; x < x1; x++, ia++, ib++)
            {
                double va = a[ia], vb = b[ib];
                sa += va;
                sb += vb;
                saa += va * va;
                sbb += vb * vb;
                sab += va * vb;
            }
        }
        meanA = sa / n;
        meanB = sb / n;
        varianceA = Math.Max(0, saa / n - meanA * meanA);
        varianceB = Math.Max(0, sbb / n - meanB * meanB);
        return varianceA <= 1e-6 || varianceB <= 1e-6 ? 0 : (sab / n - meanA * meanB) / Math.Sqrt(varianceA * varianceB);
    }
}

/// <summary>
/// What separates two shots of a scene. <paramref name="ShiftX"/> and <paramref name="ShiftY"/>
/// say how far the frame moved between them, as a share of its width and height;
/// <paramref name="Level"/> how much brighter the second is, in levels of 255.
/// <paramref name="Blocks"/> holds, for each block of the frame with something in it, how
/// like the same block of the other shot it is: 1 the same, 0 unrelated (NaN for a plain block,
/// or one the move put off the edge). <paramref name="PlainGap"/> is the largest change of
/// level among the plain ones, over and above <paramref name="Level"/>.
/// </summary>
public sealed record ShotDifference(double ShiftX, double ShiftY, double Level, double PlainGap, int Judged, int Detailed, float[] Blocks, double ShapeGap)
{
    /// <summary>Brightness variance (levels squared) from which a block counts as having something in it.</summary>
    public const double DetailVariance = 16;

    /// <summary>The larger of the two moves.</summary>
    public double Shift => Math.Max(Math.Abs(ShiftX), Math.Abs(ShiftY));

    /// <summary>The likeness of the block least like its counterpart; 1 when no block has anything in it.</summary>
    public double Lowest
    {
        get
        {
            double lowest = 1;
            foreach (float block in Blocks)
            {
                if (!float.IsNaN(block) && block < lowest)
                {
                    lowest = block;
                }
            }
            return lowest;
        }
    }

    /// <summary>How many blocks are less like their counterpart than <paramref name="likeness"/>.</summary>
    public int Below(double likeness) => Blocks.Count(b => !float.IsNaN(b) && b < likeness);
}

/// <summary>What keeps a shot from being the same as the sharpest of its group, in the order it is looked for.</summary>
public enum ShotGap
{
    /// <summary>Nothing: the same framing, the same light, and nothing in it has moved.</summary>
    None,
    /// <summary>Not compared: one of the two could not be decoded, or there is no way of looking for faces.</summary>
    NotCompared,
    /// <summary>A different shape, or more pixels than the shot it would give way to.</summary>
    Size,
    /// <summary>The frame moved by more than <see cref="ShotComparer.MaxShift"/>.</summary>
    Framing,
    /// <summary>Too little in the picture to tell whether anything changed.</summary>
    Plain,
    /// <summary>Brighter or darker, all over or in a plain part.</summary>
    Light,
    /// <summary>Some part of the frame shows something else: somebody or something moved.</summary>
    Moved,
    /// <summary>A face looks different close up: a blink, a turn of the head, another expression.</summary>
    Face,
}

/// <summary>
/// The outcome of comparing a shot with the sharpest of its group. <paramref name="Shift"/>
/// is how far the frame moved, as a share of the frame; <paramref name="Likeness"/> that of
/// the part of the frame least like its counterpart; <paramref name="Faces"/> how many faces
/// were looked at close up and <paramref name="FaceLikeness"/> that of the part of a face
/// least like its counterpart. The measures are null where the comparison did not get that far.
/// </summary>
public sealed record ShotVerdict(ShotGap Gap, double? Shift = null, double? Likeness = null, int Faces = 0, double? FaceLikeness = null)
{
    public bool Same => Gap == ShotGap.None;

    /// <summary>A few words for the list, for a shot that is not the sharpest of its group.</summary>
    public string Describe() => Gap switch
    {
        ShotGap.None => Faces > 0 ? $"same shot, {(Faces == 1 ? "the face" : $"all {Faces} faces")} too" : "same shot",
        ShotGap.NotCompared => "not compared",
        ShotGap.Size => "another size or shape",
        ShotGap.Framing => Shift is { } shift ? $"framed differently (moved {shift:P0})" : "framed differently",
        ShotGap.Plain => "too plain to compare",
        ShotGap.Light => "lit differently",
        ShotGap.Moved => "something moved",
        ShotGap.Face => "a face changed",
        _ => "",
    };

    /// <summary>What was measured, for a shot found to be the same: how far the frame moved and how many faces were looked at.</summary>
    public string Detail()
    {
        var parts = new List<string>(2);
        if (Shift is { } shift)
        {
            parts.Add(shift < 0.005 ? "frame did not move" : $"frame moved {shift:P0}");
        }
        if (Faces > 0)
        {
            parts.Add(Faces == 1 ? "1 face the same" : $"{Faces} faces the same");
        }
        return string.Join(", ", parts);
    }
}

/// <summary>
/// Decides whether a shot shows the same thing as the sharpest of its group, so that keeping
/// the sharpest loses nothing: the frame has hardly moved, the light is the same, next to no
/// part of the frame shows something else, and each face in it looks the same close up. The
/// limits were set by looking at pairs from the test library either side of them.
/// </summary>
public static class ShotComparer
{
    /// <summary>The furthest the frame may have moved, as a share of its width or height.</summary>
    public const double MaxShift = 0.05;

    /// <summary>
    /// The least a block of the frame may be like its counterpart. Retakes of buildings and
    /// of people holding a pose stay above it, where the camera's movement and fine texture
    /// (leaves, gravel) are all that differ; a hand or a head that moved falls well below.
    /// </summary>
    public const double MinLikeness = 0.7;

    /// <summary>
    /// How many of the 256 blocks of the frame may fall below that: under one per cent of the
    /// picture. In the test library the pairs with one or two were somebody walking far off, a
    /// car passing, the feet of a crowd; with more, a pose, a hand or a head.
    /// </summary>
    public const int MaxPartsMoved = 2;

    /// <summary>
    /// How many may where a face was found in either shot. The detector misses faces that are
    /// turned, tilted or half hidden, and one it misses in both shots is only seen by the frame
    /// as a whole: so with anybody in the picture, no part of it may differ.
    /// </summary>
    public const int MaxPartsMovedWithFaces = 0;

    /// <summary>The most one shot may be brighter than the other, in levels of 255.</summary>
    public const double MaxLevel = 8;

    /// <summary>The most a plain part of the frame may change in level beyond that.</summary>
    public const double MaxPlainGap = 12;

    /// <summary>The share of the frame that must have something in it for the comparison to mean anything.</summary>
    public const double MinDetailShare = 0.125;

    /// <summary>How many more pixels the other shot may have: a much larger picture is not given up for a smaller one.</summary>
    public const double MaxLargerBy = 1.1;

    /// <summary>Longest side the pictures are decoded to for looking at faces.</summary>
    public const int FaceDecodeSize = 2048;

    /// <summary>The grid a face is reduced to, and the blocks it is cut into each way: an eye is about two blocks wide.</summary>
    public const int FaceSize = 128, FaceBlocksAcross = 8;

    /// <summary>
    /// The least a block of a face may be like its counterpart. Of the faces looked at in the
    /// test library, the twelve whose eyes or mouth had changed measured 0.67 to 0.77, and those
    /// holding the same expression 0.52 to 0.97, six in ten of them above this.
    /// </summary>
    public const double MinFaceLikeness = 0.82;

    /// <summary>A face smaller than this, in pixels of the decoded picture, is too small to judge an expression by.</summary>
    public const int MinFacePixels = 48;

    /// <summary>What the frame as a whole says, before any face is looked at.</summary>
    public static ShotGap JudgeFrame(ShotLook best, ShotLook other, ShotDifference difference)
    {
        if (difference.ShapeGap > LookDifference.MaxShapeGap || other.PixelCount > best.PixelCount * MaxLargerBy)
        {
            return ShotGap.Size;
        }
        if (difference.Detailed < difference.Judged * MinDetailShare)
        {
            return ShotGap.Plain;
        }
        // Before the move of the frame is held against it: where the two show different
        // things, the place they agree best is no measure of how far the camera moved.
        if (difference.Below(MinLikeness) > MaxPartsMoved)
        {
            return ShotGap.Moved;
        }
        if (difference.Shift > MaxShift)
        {
            return ShotGap.Framing;
        }
        return Math.Abs(difference.Level) > MaxLevel || difference.PlainGap > MaxPlainGap ? ShotGap.Light : ShotGap.None;
    }

    /// <summary>
    /// The likeness of the part of a face least like its counterpart, from the comparison of
    /// the detector's two boxes. The blocks in the corners of the box are left out: a face is
    /// an oval, and what is behind it there moves against it as the camera does.
    /// </summary>
    public static double FaceLikeness(ShotDifference face)
    {
        int across = (int)Math.Round(Math.Sqrt(face.Blocks.Length));
        double middle = (across - 1) / 2.0, radius = across / 2.0;
        double lowest = 1;
        for (int i = 0; i < face.Blocks.Length; i++)
        {
            double x = (i % across - middle) / radius, y = (i / across - middle) / radius;
            if (x * x + y * y <= 1 && !float.IsNaN(face.Blocks[i]))
            {
                lowest = Math.Min(lowest, face.Blocks[i]);
            }
        }
        return lowest;
    }
}

/// <summary>
/// A picture to be decoded with its longest side at most the size asked for, the way up it
/// is shown. Gives null if it will not decode or is not all there.
/// </summary>
public delegate SKBitmap? ShotSource(int maxDimension);

/// <summary>
/// The sharpest shot of a group, read once, for the others to be compared with
/// (<see cref="Judge(string)"/>). The larger decode and the faces in it are only made if a
/// shot gets as far as having its faces looked at.
/// </summary>
public sealed class ShotReference : IDisposable
{
    private readonly ShotSource _source;
    private readonly Func<(int Width, int Height)?> _stored;
    private readonly CancellationToken _cancellationToken;
    private ShotLook? _look;
    private bool _lookRead;
    private SKBitmap? _large;
    private bool _largeRead;
    private IReadOnlyList<SKRectI>? _faces;

    public ShotReference(string path, CancellationToken cancellationToken = default)
        : this(FromFile(path, cancellationToken), () => StoredSize(path))
    {
        _cancellationToken = cancellationToken;
    }

    /// <summary>For a picture that is not a file. <paramref name="stored"/> gives its own size in pixels, if that is not the size it decodes to.</summary>
    public ShotReference(ShotSource source, Func<(int Width, int Height)?>? stored = null)
    {
        _source = source;
        _stored = stored ?? (() => null);
    }

    /// <summary>A file, which counts as all there when it decodes completely. A raw file is seen through its preview, which never says so.</summary>
    public static ShotSource FromFile(string path, CancellationToken cancellationToken = default) => maxDimension =>
    {
        var bitmap = ImageDecoder.Decode(path, maxDimension, out bool complete, cancellationToken);
        if (complete || RawPreview.IsRaw(path))
        {
            return bitmap;
        }
        bitmap?.Dispose();
        return null;
    };

    /// <summary>A picture held in memory in a format SkiaSharp reads.</summary>
    public static ShotSource FromBytes(byte[] encoded) => maxDimension =>
    {
        var bitmap = ImageDecoder.Decode(encoded, maxDimension, out bool complete);
        if (complete)
        {
            return bitmap;
        }
        bitmap?.Dispose();
        return null;
    };

    private static (int Width, int Height)? StoredSize(string path) => ImageDecoder.GetInfo(path) is { } info ? (info.Width, info.Height) : null;

    /// <summary>How the file at <paramref name="otherPath"/> compares with this shot. Never throws for a file that will not read.</summary>
    public ShotVerdict Judge(string otherPath) => Judge(FromFile(otherPath, _cancellationToken), () => StoredSize(otherPath));

    /// <summary>How <paramref name="other"/> compares with this shot.</summary>
    public ShotVerdict Judge(ShotSource other, Func<(int Width, int Height)?>? stored = null)
    {
        try
        {
            if (!_lookRead)
            {
                using var decoded = _source(ShotLook.DecodeSize);
                _look = ShotLook.From(decoded, decoded is null ? null : _stored());
                _lookRead = true;
            }
            using var small = other(ShotLook.DecodeSize);
            if (_look is not { } best || ShotLook.From(small, small is null ? null : stored?.Invoke()) is not { } look)
            {
                return new ShotVerdict(ShotGap.NotCompared);
            }

            var difference = best.CompareTo(look);
            var gap = ShotComparer.JudgeFrame(best, look, difference);
            if (gap != ShotGap.None)
            {
                return new ShotVerdict(gap, difference.Shift, difference.Lowest);
            }

            // The frame passes. A face takes up too little of it for a blink to show, so each
            // one is looked at again on its own.
            if (!_largeRead)
            {
                _large = _source(ShotComparer.FaceDecodeSize);
                _faces = _large is null ? null : FaceFinder.Find(_large);
                _largeRead = true;
            }
            using var large = other(ShotComparer.FaceDecodeSize);
            if (_large is null || _faces is null || large is null || FaceFinder.Find(large) is not { } otherFaces
                || large.Width != _large.Width || large.Height != _large.Height)
            {
                return new ShotVerdict(ShotGap.NotCompared, difference.Shift, difference.Lowest);
            }

            var faces = CompareFaces(_large, _faces, large, otherFaces, difference);
            double likeness = faces.Count == 0 ? 1 : faces.Min(f => f.Likeness);
            var verdict = likeness < ShotComparer.MinFaceLikeness ? ShotGap.Face
                // With people in the picture there may be a face the detector missed, and nothing else would see it change.
                : faces.Count > 0 && difference.Below(ShotComparer.MinLikeness) > ShotComparer.MaxPartsMovedWithFaces ? ShotGap.Moved
                : ShotGap.None;
            return new ShotVerdict(verdict, difference.Shift, difference.Lowest, faces.Count, faces.Count > 0 ? likeness : null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return new ShotVerdict(ShotGap.NotCompared);
        }
    }

    /// <summary>
    /// Compares every face found in either picture with what the other shows in the same
    /// place, which <paramref name="frame"/> gives. The rectangles are in pixels of the two
    /// pictures, which must be the same size.
    /// </summary>
    public static IReadOnlyList<FaceComparison> CompareFaces(SKBitmap best, IReadOnlyList<SKRectI> bestFaces, SKBitmap other, IReadOnlyList<SKRectI> otherFaces, ShotDifference frame)
    {
        int dx = (int)Math.Round(frame.ShiftX * best.Width), dy = (int)Math.Round(frame.ShiftY * best.Height);

        // Where each face is in the sharpest shot. One found in both is looked at once.
        var boxes = new List<SKRectI>(bestFaces);
        foreach (var face in otherFaces)
        {
            var here = SKRectI.Create(face.Left - dx, face.Top - dy, face.Width, face.Height);
            if (!boxes.Any(b => Overlap(b, here) > 0.3))
            {
                boxes.Add(here);
            }
        }

        var results = new List<FaceComparison>(boxes.Count);
        var bounds = SKRectI.Create(0, 0, best.Width, best.Height);
        foreach (var face in boxes)
        {
            // Kept inside both pictures, so the two rectangles stay the same size.
            var mine = SKRectI.Intersect(SKRectI.Intersect(face, bounds), SKRectI.Create(-dx, -dy, best.Width, best.Height));
            var theirs = SKRectI.Create(mine.Left + dx, mine.Top + dy, mine.Width, mine.Height);
            if (mine.Width < ShotComparer.MinFacePixels || mine.Height < ShotComparer.MinFacePixels)
            {
                // There, but too small to tell: not something to pass unseen.
                results.Add(new FaceComparison(mine, theirs, 0, null));
                continue;
            }
            using var partA = new SKBitmap();
            using var partB = new SKBitmap();
            // Copied out: a subset shares the whole picture's rows.
            using var a = best.ExtractSubset(partA, mine) ? partA.Copy() : null;
            using var b = other.ExtractSubset(partB, theirs) ? partB.Copy() : null;
            if (a is null || b is null
                || ShotLook.From(a, null, ShotComparer.FaceSize, ShotComparer.FaceBlocksAcross, soften: false) is not { } first
                || ShotLook.From(b, null, ShotComparer.FaceSize, ShotComparer.FaceBlocksAcross, soften: false) is not { } second)
            {
                results.Add(new FaceComparison(mine, theirs, 0, null));
                continue;
            }
            var difference = first.CompareTo(second);
            results.Add(new FaceComparison(mine, theirs, ShotComparer.FaceLikeness(difference), difference));
        }
        return results;
    }

    /// <summary>The area two rectangles share, as a share of the smaller.</summary>
    private static double Overlap(SKRectI a, SKRectI b)
    {
        var both = SKRectI.Intersect(a, b);
        if (both.Width <= 0 || both.Height <= 0)
        {
            return 0;
        }
        return (double)both.Width * both.Height / Math.Min((double)a.Width * a.Height, (double)b.Width * b.Height);
    }

    public void Dispose() => _large?.Dispose();
}

/// <summary>
/// One face, where it is in each of two shots, and how like each other the two are there:
/// the likeness of the part of the face least like its counterpart, 0 for a face too small to
/// compare. <paramref name="Difference"/> is null when it was not compared.
/// </summary>
public sealed record FaceComparison(SKRectI Place, SKRectI OtherPlace, double Likeness, ShotDifference? Difference);
