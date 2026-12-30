using ImageProcessor.Imaging;
using SkiaSharp;

namespace ImageProcessor.Analysis;

/// <summary>
/// How blurred the sharpest part of a picture is, whatever the rest of it looks like.
/// <paramref name="Spread"/> is how many pixels (of a <see cref="FocusMeasure.DecodeSize"/> px
/// decode) the edges in the crispest part of the frame are spread over: a little over 2 for a
/// picture in focus, rising with blur. It is NaN when the picture has too little in it to
/// tell: a black frame, a plain wall, an empty sky. <paramref name="Parts"/> is how many parts
/// of the picture could be judged.
/// </summary>
public readonly record struct Focus(double Spread, int Parts)
{
    /// <summary>False when there was too little in the picture to judge.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Known => !double.IsNaN(Spread);

    /// <summary>The value for a picture that could not be judged.</summary>
    public static Focus Unknown => new(double.NaN, 0);
}

/// <summary>A square of the picture, <see cref="FocusMeasure.Cell"/> x 2 on a side with its corner at (X, Y), and how many pixels its edges are spread over.</summary>
public readonly record struct FocusSquare(double Spread, int X, int Y);

/// <summary>
/// Tells a picture that is blurred all over from one that is merely soft in places.
/// <para>
/// The variance of the Laplacian over the whole frame cannot: a portrait with the background
/// thrown out of focus is mostly blur by area, and scores like a shot the camera never
/// focused at all. It also follows what the picture is of, so a sharp photograph of something
/// plain scores low. What separates blur from both is the width of the edges in the sharpest
/// part of the picture: focus puts crisp edges somewhere, and blur all over leaves none.
/// </para>
/// <para>
/// At each point on an edge the width is the distance over which the brightness climbs from a
/// tenth of the step across it to nine tenths. For a blur that is 2.5 times its sigma and for
/// a smear it is most of the smear's length, whatever the contrast. The frame is cut into
/// overlapping squares, and a square is as sharp as the crisper quarter of its edges, the
/// stronger edges counting for more.
/// </para>
/// <para>
/// Edges are sorted by the direction they are crossed in, and a square is as sharp as its
/// worst direction: camera shake smears along one line and leaves the edges that run along
/// it perfectly crisp. A square needs edges in <see cref="MinDirections"/> directions to be
/// judged, and a faint edge beside strong ones is not counted, since a smear leaves faint
/// bands with crisp ends. The picture is as sharp as its <see cref="Sharpest"/>-th sharpest
/// square, so that a small subject in focus is enough and one odd square is not.
/// </para>
/// <para>
/// A square can lack the very direction a shake smeared, so each direction is also looked
/// at over the whole picture: one that shows in plenty of squares and is crisp in none of
/// them gives the picture its spread. Asking every square for every direction instead
/// calls sharp pictures of straight-edged things blurred, for their few squares with
/// something in every direction have a soft shadow or a rounded corner in one of them.
/// </para>
/// <para>
/// Squares in the corners do not count: that is where a camera prints the date, in crisp
/// figures, over however blurred a picture.
/// </para>
/// </summary>
public static class FocusMeasure
{
    /// <summary>Longest side to decode to. Blur finer than about a thousandth of the width is not looked for.</summary>
    public const int DecodeSize = 1024;

    /// <summary>How far to either side of an edge point its brightness step is followed, in pixels.</summary>
    public const int Reach = 12;

    /// <summary>The spread given to a picture with plenty of contrast and no edge anywhere: blurred beyond measuring.</summary>
    public const double Beyond = 2 * Reach;

    /// <summary>
    /// Brightness step, in levels of 255, an edge needs to be measured. Sensor noise and
    /// JPEG blocks make steps too, but small ones.
    /// </summary>
    public const double MinStep = 20;

    /// <summary>A reversal of brightness this small does not end an edge: it is noise on the slope.</summary>
    public const double Ripple = 1.5;

    /// <summary>Side of a cell; a square is two cells by two, and squares overlap by a cell.</summary>
    public const int Cell = 32;

    /// <summary>Edge points a square needs in a direction for that direction to count.</summary>
    public const int MinPoints = 12;

    /// <summary>
    /// An edge counts in its square only if its step is at least this share of the square's
    /// strong steps (the one at <see cref="StrongRank"/> of them all, smallest first). A
    /// smear turns every fine line it crosses into a faint band with crisp ends, and those
    /// ends, a fraction of the height of anything else there, must not pass for edges.
    /// </summary>
    public const double StrongShare = 1.0 / 3;

    public const double StrongRank = 0.9;

    /// <summary>Directions, of the four, a square needs edges in to be judged.</summary>
    public const int MinDirections = 3;

    /// <summary>
    /// The share of the picture's squares a direction must show in for it to be judged over
    /// the whole picture. Below that it is a direction the picture has little of, such as
    /// the ends of the waves on a calm sea, not one a shake has smeared.
    /// </summary>
    public const double DirectionShare = 0.10;

    /// <summary>The share of a direction's edges, crispest first and weighted by their step, at which its width is read.</summary>
    public const double CrispShare = 0.25;

    /// <summary>Which square, counted from the sharpest, gives the picture's spread.</summary>
    public const int Sharpest = 3;

    /// <summary>
    /// The share of the picture's squares that must be judged for it to be judged: a sky or
    /// a snowfield has a few soft edges and nothing else, and is not out of focus.
    /// </summary>
    public const double MinJudged = 0.014;

    /// <summary>
    /// Brightness range (5th to 95th percentile, in levels) from which a picture with next to
    /// no edges is taken to be blurred away rather than plain.
    /// </summary>
    public const double BlurredAwayContrast = 100;

    /// <summary>Edge points no wider than <see cref="CrispWidth"/> that show a picture has something sharp in it.</summary>
    public const int CrispPoints = 100;

    public const double CrispWidth = 4;

    /// <summary>
    /// How far a corner reaches along the edge the date runs along, and away from it, as
    /// shares of the frame. A square that reaches into a corner at all is left out.
    /// </summary>
    public const double CornerAlong = 0.42, CornerDeep = 0.12;

    private static readonly (int X, int Y)[] Axes = [(1, 0), (0, 1), (1, 1), (1, -1)];

    /// <summary>The focus of the picture at <paramref name="path"/>; null if it cannot be decoded.</summary>
    public static Focus? Measure(string path, CancellationToken cancellationToken = default)
    {
        using var bitmap = ImageDecoder.Decode(path, DecodeSize, cancellationToken);
        return bitmap is null ? null : Measure(bitmap);
    }

    public static Focus Measure(SKBitmap bitmap) => Measure(GrayImage.FromBitmap(bitmap));

    public static Focus Measure(GrayImage image)
    {
        var squares = Squares(image, out int possible, out int crisp, out var directions);
        if (possible == 0)
        {
            return Focus.Unknown;
        }
        if (squares.Count >= Math.Max(Sharpest, (int)Math.Ceiling(possible * MinJudged)))
        {
            // The sharpest squares, unless there is a direction that is crisp in none: a shake.
            double spread = squares[Sharpest - 1].Spread;
            foreach (var widths in directions)
            {
                if (widths.Count >= Math.Max(Sharpest, (int)Math.Ceiling(possible * DirectionShare)))
                {
                    widths.Sort();
                    spread = Math.Max(spread, widths[Sharpest - 1]);
                }
            }
            return new Focus(Shown(spread), squares.Count);
        }

        // Next to nothing to judge by. A dark or plain picture is left alone; one with light
        // and shade all over it and still no edge has had them blurred away.
        if (crisp < CrispPoints && Contrast(image) >= BlurredAwayContrast)
        {
            return new Focus(squares.Count >= Sharpest ? Shown(squares[Sharpest - 1].Spread) : Beyond, squares.Count);
        }
        return Focus.Unknown;
    }

    /// <summary>To a tenth of a pixel, which is how it is shown, so that what is shown is what a limit is compared with.</summary>
    private static double Shown(double spread) => Math.Round(spread, 1);

    /// <summary>Every square of the picture that can be judged, sharpest first.</summary>
    public static List<FocusSquare> Squares(GrayImage image) => Squares(image, out _, out _, out _);

    /// <summary>
    /// The squares that can be judged, sharpest first, with how many there could have been,
    /// how many crisp edge points the picture has, and for each direction the width of the
    /// edges crossed that way in every square that has enough of them.
    /// </summary>
    private static List<FocusSquare> Squares(GrayImage image, out int possible, out int crisp, out List<double>[] directionWidths)
    {
        int width = image.Width, height = image.Height;
        var result = new List<FocusSquare>();
        directionWidths = [[], [], [], []];
        int across = width / Cell, down = height / Cell;
        possible = 0;
        crisp = 0;
        if (across < 2 || down < 2)
        {
            return result;
        }

        var cells = new List<(float Width, float Rise)>?[across * down * Axes.Length];
        int crispFound = 0;
        Edges(image, (x, y, axis, edgeWidth, rise) =>
        {
            if (edgeWidth <= CrispWidth)
            {
                crispFound++;
            }
            int cx = x / Cell, cy = y / Cell;
            if (cx < across && cy < down)
            {
                (cells[(cy * across + cx) * Axes.Length + axis] ??= []).Add((edgeWidth, rise));
            }
        });
        crisp = crispFound;

        var buffer = new List<(float Width, float Rise)>();
        var rises = new List<float>();
        for (int cy = 0; cy + 1 < down; cy++)
        {
            for (int cx = 0; cx + 1 < across; cx++)
            {
                if (InCorner(cx * Cell, cy * Cell, width, height))
                {
                    continue;
                }
                possible++;

                // Only the stronger edges of the square count: those with a step of at least
                // StrongShare of its strong ones.
                rises.Clear();
                for (int axis = 0; axis < Axes.Length; axis++)
                {
                    for (int k = 0; k < 4; k++)
                    {
                        if (cells[((cy + k / 2) * across + cx + k % 2) * Axes.Length + axis] is { } list)
                        {
                            foreach (var edge in list)
                            {
                                rises.Add(edge.Rise);
                            }
                        }
                    }
                }
                if (rises.Count < MinPoints * MinDirections)
                {
                    continue;
                }
                rises.Sort();
                float least = Math.Max((float)MinStep, rises[(int)(rises.Count * StrongRank)] * (float)StrongShare);

                double worst = 0;
                int directions = 0;
                for (int axis = 0; axis < Axes.Length; axis++)
                {
                    buffer.Clear();
                    double total = 0;
                    for (int k = 0; k < 4; k++)
                    {
                        if (cells[((cy + k / 2) * across + cx + k % 2) * Axes.Length + axis] is { } list)
                        {
                            foreach (var edge in list)
                            {
                                if (edge.Rise >= least)
                                {
                                    buffer.Add(edge);
                                    total += edge.Rise;
                                }
                            }
                        }
                    }
                    if (buffer.Count < MinPoints)
                    {
                        continue;
                    }
                    directions++;

                    buffer.Sort((a, b) => a.Width.CompareTo(b.Width));
                    double sum = 0;
                    foreach (var edge in buffer)
                    {
                        sum += edge.Rise;
                        if (sum >= total * CrispShare)
                        {
                            worst = Math.Max(worst, edge.Width);
                            directionWidths[axis].Add(edge.Width);
                            break;
                        }
                    }
                }
                if (directions >= MinDirections)
                {
                    result.Add(new FocusSquare(worst, cx * Cell, cy * Cell));
                }
            }
        }
        result.Sort((a, b) => a.Spread.CompareTo(b.Spread));
        return result;
    }

    /// <summary>
    /// True for a square, given by its top left corner, that reaches into one of the four
    /// corners of the frame, where a date is printed along either edge.
    /// </summary>
    private static bool InCorner(int x, int y, int width, int height)
    {
        const int Side = 2 * Cell;
        double u = Math.Min(x, width - x - Side) / (double)width, v = Math.Min(y, height - y - Side) / (double)height;
        return (u < CornerAlong && v < CornerDeep) || (u < CornerDeep && v < CornerAlong);
    }

    /// <summary>The brightness range of the picture, from its 5th percentile to its 95th.</summary>
    private static double Contrast(GrayImage image)
    {
        var histogram = new int[256];
        foreach (float value in image.Pixels)
        {
            histogram[Math.Clamp((int)value, 0, 255)]++;
        }
        int low = 0, high = 255, count = image.Pixels.Length;
        for (int sum = 0; low < 255 && (sum += histogram[low]) < count * 0.05; low++)
        {
        }
        for (int sum = 0; high > 0 && (sum += histogram[high]) < count * 0.05; high--)
        {
        }
        return high - low;
    }

    /// <summary>
    /// Finds every edge point in the picture and reports where it is, which of the four
    /// directions the edge is crossed in there (across, down and the two diagonals), how many
    /// pixels the edge is spread over and the brightness step across it.
    /// </summary>
    private static void Edges(GrayImage image, Action<int, int, int, float, float> found)
    {
        int width = image.Width, height = image.Height;

        // A light smoothing first, so that a single noisy pixel is not an edge.
        var source = image.Pixels;
        var p = new float[source.Length];
        var row = new float[source.Length];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                row[i] = (source[y * width + Math.Max(x - 1, 0)] + 2 * source[i] + source[y * width + Math.Min(x + 1, width - 1)]) / 4;
            }
        }
        for (int y = 0; y < height; y++)
        {
            int above = Math.Max(y - 1, 0) * width, below = Math.Min(y + 1, height - 1) * width;
            for (int x = 0; x < width; x++)
            {
                p[y * width + x] = (row[above + x] + 2 * row[y * width + x] + row[below + x]) / 4;
            }
        }

        const float Diagonal = 1.41421356f;
        Span<float> slope = stackalloc float[4];
        Span<float> profile = stackalloc float[2 * Reach + 1];
        for (int y = 2; y < height - 2; y++)
        {
            for (int x = 2; x < width - 2; x++)
            {
                int i = y * width + x;
                slope[0] = (p[i + 1] - p[i - 1]) / 2;
                slope[1] = (p[i + width] - p[i - width]) / 2;
                slope[2] = (p[i + width + 1] - p[i - width - 1]) / (2 * Diagonal);
                slope[3] = (p[i - width + 1] - p[i + width - 1]) / (2 * Diagonal);

                int axis = 0;
                for (int a = 1; a < 4; a++)
                {
                    if (Math.Abs(slope[a]) > Math.Abs(slope[axis]))
                    {
                        axis = a;
                    }
                }
                float steepness = Math.Abs(slope[axis]);
                if (steepness * 2 * Reach < MinStep)
                {
                    continue; // too gentle to add up to a step within reach
                }

                // Only the steepest point of each crossing counts.
                var (dx, dy) = Axes[axis];
                int step = dy * width + dx;
                float length = dx != 0 && dy != 0 ? Diagonal : 1;
                float ahead = Math.Abs(p[i + 2 * step] - p[i]) / (2 * length);
                float behind = Math.Abs(p[i] - p[i - 2 * step]) / (2 * length);
                if (steepness < ahead || steepness <= behind)
                {
                    continue;
                }

                // The brightness along the crossing, turned so that it rises, from where it
                // stops falling behind the point to where it stops rising ahead of it.
                float sign = Math.Sign(slope[axis]);
                int reach = (int)(Reach / length);
                profile[Reach] = p[i] * sign;
                int last = Reach + Follow(p, width, height, x, y, dx, dy, sign, reach, profile, 1);
                int first = Reach - Follow(p, width, height, x, y, -dx, -dy, sign, reach, profile, -1);
                float low = profile[first], rise = profile[last] - low;
                if (rise < MinStep)
                {
                    continue;
                }

                // The width is the distance over which it climbs from a tenth of the step to
                // nine tenths.
                float tenth = low + 0.1f * rise, ninth = low + 0.9f * rise;
                int a10 = first;
                while (profile[a10 + 1] < tenth)
                {
                    a10++;
                }
                int a90 = last;
                while (profile[a90 - 1] > ninth)
                {
                    a90--;
                }
                float from = a10 + (tenth - profile[a10]) / (profile[a10 + 1] - profile[a10]);
                float to = a90 - (profile[a90] - ninth) / (profile[a90] - profile[a90 - 1]);
                found(x, y, axis, Math.Max(to - from, 0.5f) * length, rise);
            }
        }
    }

    /// <summary>
    /// Follows the brightness from a point in one direction for as long as it keeps going the
    /// way it should, writing it into <paramref name="profile"/> outwards from the middle,
    /// and returns how many steps away its furthest value was.
    /// </summary>
    private static int Follow(float[] p, int width, int height, int x, int y, int dx, int dy, float sign, int reach, Span<float> profile, int direction)
    {
        float extreme = profile[Reach];
        int furthest = 0;
        for (int k = 1; k <= reach; k++)
        {
            x += dx;
            y += dy;
            if (x < 0 || y < 0 || x >= width || y >= height)
            {
                break;
            }
            float value = p[y * width + x] * sign;
            profile[Reach + k * direction] = value;
            if ((value - extreme) * direction > 0)
            {
                extreme = value;
                furthest = k;
            }
            else if ((extreme - value) * direction > Ripple)
            {
                break;
            }
        }
        return furthest;
    }
}
