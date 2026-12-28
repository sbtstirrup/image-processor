using SkiaSharp;

namespace ImageProcessor.Imaging;

/// <summary>
/// How a damaged picture can be put back together at its full size: which stretches of real
/// picture data go where, and what is left to fill in. Made by
/// <see cref="JpegInspector.PlanRebuild"/>, carried out by <see cref="JpegInspector.Rebuild"/>.
/// A picture is a sequence of units (blocks of 8 x 8 to 16 x 16 pixels), row after row.
/// </summary>
public sealed class JpegRebuildPlan
{
    public required JpegPicture Picture { get; init; }
    /// <summary>The camera's small copy of the picture, used as the guide and for filling in; null if there is none.</summary>
    public JpegPicture? Preview { get; init; }
    public int TotalUnits { get; init; }
    /// <summary>Units of real picture from the start of the file to the fault.</summary>
    public int SoundUnits { get; init; }
    /// <summary>Units of real picture found after a gap and put back in place.</summary>
    public int RecoveredUnits { get; init; }
    /// <summary>How many separate stretches <see cref="RecoveredUnits"/> came from.</summary>
    public int RecoveredRuns { get; init; }
    /// <summary>The recovered data's overall brightness and colour could only be guessed (no preview to take them from).</summary>
    public bool ToneGuessed { get; init; }
    /// <summary>Some recovered data may sit a row or two of blocks from its true place (the preview is too small to tell).</summary>
    public bool PlacementApproximate { get; init; }
    public int FilledUnits => TotalUnits - SoundUnits - RecoveredUnits;
    public double RealFraction => TotalUnits > 0 ? (double)(SoundUnits + RecoveredUnits) / TotalUnits : 0;
    public double RecoveredFraction => TotalUnits > 0 ? (double)RecoveredUnits / TotalUnits : 0;

    internal IReadOnlyList<object> Runs { get; init; } = [];

    public override string ToString() =>
        $"{TotalUnits} units: {SoundUnits} sound, {RecoveredUnits} recovered in {RecoveredRuns} run(s), {FilledUnits} filled; " + string.Join("; ", Runs);
}

public static partial class JpegInspector
{
    /// <summary>How well a recovered stretch must match the preview, 0 to 1, to be put anywhere.</summary>
    private const double MinMatch = 0.6;

    /// <summary>Units left out after readings from different starting points first agree.</summary>
    private const int SettleUnits = 16;

    /// <summary>How much better the best place for recovered data must fit the preview than any other.</summary>
    private const double StandsOut = 0.01;

    private sealed record Layout(Component[] Components, Huffman?[] Dc, Huffman?[] Ac, int[][] Quant, int UnitsAcross, int UnitRows, int RestartInterval)
    {
        public int Total => UnitsAcross * UnitRows;
        public bool Single => Components.Length == 1;
        public int HMax => Single ? 1 : Components.Max(c => c.H);
        public int VMax => Single ? 1 : Components.Max(c => c.V);

        /// <summary>The component of each block of a unit, in stored order.</summary>
        public int[] BlockComponents { get; } = Components.Length == 1
            ? [0]
            : [.. Components.SelectMany((c, i) => Enumerable.Repeat(i, c.H * c.V))];

        /// <summary>The step of the flat (DC) value of component <paramref name="c"/>.</summary>
        public int DcStep(int c) => Quant[Components[c].Tq] is { } q ? Math.Max(1, q[0]) : 1;
    }

    /// <summary>One reading of a stretch of picture data, unit by unit.</summary>
    private sealed class Trace
    {
        public int Count;
        /// <summary>Where each unit starts, as a byte offset and the bits left of the byte before.</summary>
        public readonly List<int> Pos = [];
        public readonly List<byte> BitsLeft = [];
        /// <summary>Bits in each unit.</summary>
        public readonly List<int> Bits = [];
        /// <summary>The running flat value of every component after each unit.</summary>
        public readonly List<int> Pred = [];
        /// <summary>The mean flat value of each unit's brightness blocks.</summary>
        public readonly List<float> Luma = [];
        /// <summary>The running flat values before the first unit.</summary>
        public int[] Initial = [];
        /// <summary>The picture's end mark follows the last unit.</summary>
        public bool ReachedEnd;
        /// <summary>Read to the limit with no rule broken.</summary>
        public bool Clean;
        /// <summary>Why the reading stopped, for diagnosis.</summary>
        public string Stopped = "";

        public long Key(int unit) => (long)Pos[unit] * 8 - BitsLeft[unit];
    }

    /// <summary>A stretch of real picture data and where it goes in the rebuilt picture.</summary>
    private sealed class Run
    {
        public required Trace Trace;
        /// <summary>The first unit of the trace that is used.</summary>
        public int From;
        public int Count;
        /// <summary>The unit of the picture that the first used unit is.</summary>
        public int FirstUnit;
        /// <summary>Added to the trace's running flat values to give the true ones.</summary>
        public int[] Offset = [];
        /// <summary>With restart markers, FirstUnit is known to be Residue more than a multiple of Modulus.</summary>
        public int Modulus = 1, Residue;
        /// <summary>The preview could not tell this place from the rows beside it.</summary>
        public bool Approximate;
        /// <summary>How well it fitted the preview, for diagnosis.</summary>
        public string Note = "";

        public override string ToString() => $"units {FirstUnit}..{FirstUnit + Count - 1} from byte {Trace.Pos[From]} (skipped {From}) offsets [{string.Join(",", Offset)}]{(Approximate ? " approximately" : "")}{Note}, stopped: {Trace.Stopped}";
    }

    /// <summary>
    /// Works out how the picture can be rebuilt at full size, or null if it cannot be (not read
    /// block by block, or complete already).
    /// <para>
    /// The data from the start of the file to the fault is used as it is. After a blank
    /// stretch, real picture data often resumes; three things about it are not known, and each
    /// is worked out from what is there:
    /// </para>
    /// <list type="bullet">
    /// <item>Where a unit starts. The codes re-align themselves within a few units from any
    /// starting point, so several starting points are read and the stretch is trusted from
    /// where they agree. Data that is not this picture's breaks the format's rules and is dropped.</item>
    /// <item>Where in the picture it belongs. If the picture's end mark follows it, it is the
    /// end of the picture. Otherwise it is slid over the camera's preview to where its
    /// brightness pattern fits best, and left out if nowhere fits well.</item>
    /// <item>Its overall brightness and colour, which each block stores only as a difference
    /// from the block before. The preview at that place gives them.</item>
    /// </list>
    /// </summary>
    public static JpegRebuildPlan? PlanRebuild(byte[] data, JpegPicture picture, JpegPicture? preview)
    {
        if (picture.Layout is not Layout layout || picture.Complete || !layout.BlockComponents.Contains(0))
        {
            return null;
        }

        int total = layout.Total;
        var runs = new List<Run>();
        var sound = Read(data, layout, picture.DataStart, picture.SoundEnd, phase: 0, nextRestart: 0, total);
        int placed = 0;
        if (sound.Count > 0)
        {
            runs.Add(new Run { Trace = sound, Count = sound.Count, Offset = new int[layout.Components.Length] });
            placed = sound.Count;
        }
        int soundUnits = placed;

        Guide? guide = preview is null ? null : Guide.Create(data, preview, picture, layout);

        foreach (var (resume, limit) in ResumePoints(data, picture.SoundEnd))
        {
            if (placed >= total)
            {
                break;
            }
            if (FindRun(data, layout, resume, limit, total) is { } run && Place(run, layout, guide, placed, total, runs.Count > 0 ? runs[0] : null))
            {
                runs.Add(run);
                placed = run.FirstUnit + run.Count;
            }
        }

        return new JpegRebuildPlan
        {
            Picture = picture,
            Preview = guide is null ? null : preview,
            TotalUnits = total,
            SoundUnits = soundUnits,
            RecoveredUnits = runs.Skip(soundUnits > 0 ? 1 : 0).Sum(r => r.Count),
            RecoveredRuns = runs.Count - (soundUnits > 0 ? 1 : 0),
            PlacementApproximate = runs.Any(r => r.Approximate),
            ToneGuessed = guide is null && layout.RestartInterval == 0 && runs.Count > (soundUnits > 0 ? 1 : 0),
            Runs = runs,
        };
    }

    /// <summary>The places after the fault where picture data may resume: the end of each blank stretch, with where the next begins.</summary>
    private static List<(int Resume, int Limit)> ResumePoints(byte[] data, int from)
    {
        var ends = new List<int>();
        var starts = new List<int>();
        bool inBlank = false;
        for (int s = Math.Max(0, from) / Sector * Sector; s + Sector <= data.Length; s += Sector)
        {
            bool blank = IsBlank(data, s);
            if (blank && !inBlank) starts.Add(s);
            if (!blank && inBlank) ends.Add(s);
            inBlank = blank;
        }
        var points = new List<(int, int)>();
        foreach (int end in ends)
        {
            int next = starts.FirstOrDefault(s => s > end, data.Length);
            if (next - end >= Cluster)
            {
                points.Add((end, next));
            }
        }
        return points;
    }

    /// <summary>Reads units from <paramref name="start"/> until the limit, the picture's end, or a broken rule.</summary>
    private static Trace Read(byte[] data, Layout layout, int start, int limit, int phase, int nextRestart, int maxUnits)
    {
        var trace = new Trace();
        var bits = new BitReader(data, start, limit);
        var blocks = layout.BlockComponents;
        var components = layout.Components;
        var pred = new int[components.Length];
        int interval = layout.RestartInterval;

        // Starting part-way through a unit: finish it first.
        for (int b = phase; phase > 0 && b < blocks.Length && bits.Problem is null; b++)
        {
            var c = components[blocks[b]];
            ReadBlock(ref bits, ref pred[blocks[b]], layout.Dc[c.Dc]!, layout.Ac[c.Ac]!);
        }

        trace.Initial = (int[])pred.Clone();

        int restarts = 0;
        while (bits.Problem is null && trace.Count < maxUnits)
        {
            if (interval > 0 && trace.Count > 0 && trace.Count % interval == 0)
            {
                if (!bits.TakeRestart((nextRestart + restarts++) & 7)) break;
                Array.Clear(pred);
            }
            bits.Sync();
            int pos = bits.Position;
            if (pos + 1 < data.Length && data[pos] == 0xFF && data[pos + 1] == 0xD9)
            {
                trace.ReachedEnd = true;
                break;
            }
            int bitsLeft = bits.BitsLeft;
            long consumed = bits.Consumed;
            float luma = 0;
            int lumaBlocks = 0;
            for (int b = 0; b < blocks.Length && bits.Problem is null; b++)
            {
                var c = components[blocks[b]];
                ReadBlock(ref bits, ref pred[blocks[b]], layout.Dc[c.Dc]!, layout.Ac[c.Ac]!);
                if (blocks[b] == 0)
                {
                    luma += pred[0];
                    lumaBlocks++;
                }
            }
            if (bits.Problem is not null) break;

            trace.Pos.Add(pos);
            trace.BitsLeft.Add((byte)bitsLeft);
            trace.Bits.Add((int)(bits.Consumed - consumed));
            trace.Pred.AddRange(pred);
            trace.Luma.Add(luma / lumaBlocks);
            trace.Count++;
        }

        bits.Sync();
        trace.Clean = bits.Problem is null || bits.RanOut;
        trace.Stopped = trace.ReachedEnd ? "end mark" : bits.Problem is null ? "all units read" : $"{bits.Problem} at {bits.ProblemOffset}";
        if (!trace.Clean)
        {
            // A rule was broken: the bad data began at the cluster boundary before that.
            int boundary = bits.ProblemOffset / Cluster * Cluster;
            while (trace.Count > 0 && trace.Pos[trace.Count - 1] >= boundary) trace.Count--;
            if (trace.Count > 0) trace.Count--; // the unit that straddles the boundary
        }
        return trace;
    }

    /// <summary>The real picture data that resumes at <paramref name="resume"/>, read from where its units can be trusted.</summary>
    private static Run? FindRun(byte[] data, Layout layout, int resume, int limit, int total)
    {
        int minimum = Math.Max(16, layout.UnitsAcross / 4);
        int interval = layout.RestartInterval;
        if (interval > 0)
        {
            // Restart markers say exactly where a unit starts, and the flat values start afresh there.
            int tried = 0;
            for (int p = resume; p + 1 < limit && tried < 4; p++)
            {
                if (data[p] == 0xFF && data[p + 1] is >= 0xD0 and <= 0xD7)
                {
                    tried++;
                    int number = data[p + 1] - 0xD0;
                    var trace = Read(data, layout, p + 2, limit, 0, number + 1, total);
                    if (trace.Count >= minimum)
                    {
                        // The marker's number says which interval follows, counting in eights.
                        return new Run { Trace = trace, Count = trace.Count, Offset = new int[layout.Components.Length], Modulus = interval * 8, Residue = ((number + 1) & 7) * interval };
                    }
                }
            }
            return null;
        }

        // No markers: try every block of a unit as the one the data resumes in, from the first few bytes.
        Trace? best = null;
        int bestStart = 0;
        for (int start = resume; start < resume + 24 && start < limit && best?.Clean != true; start++)
        {
            for (int phase = 0; phase < layout.BlockComponents.Length; phase++)
            {
                var trace = Read(data, layout, start, limit, phase, 0, total);
                if (trace.Count > (best?.Count ?? 0))
                {
                    (best, bestStart) = (trace, start);
                    if (trace.Clean) break;
                }
            }
        }
        if (best is null || best.Count < minimum)
        {
            return null;
        }

        // Any starting point falls into step with the real units after a while. Readings from
        // other starting points join this one as they do; it is trusted a little after the last
        // of five has, since readings can also agree for a unit or two while all are still astray.
        var keys = new Dictionary<long, int>(best.Count);
        for (int i = 0; i < best.Count; i++) keys[best.Key(i)] = i;
        var joins = new List<int>();
        for (int start = bestStart + 1; start < bestStart + 40 && start < limit && joins.Count < 5; start++)
        {
            for (int phase = 0; phase < layout.BlockComponents.Length && joins.Count < 5; phase++)
            {
                var other = Read(data, layout, start, limit, phase, 0, Math.Min(total, 4096));
                for (int i = 0; i < other.Count; i++)
                {
                    if (keys.TryGetValue(other.Key(i), out int at))
                    {
                        joins.Add(at);
                        break;
                    }
                }
            }
        }
        int from = joins.Count > 0 ? joins.Max() + SettleUnits : Math.Min(best.Count, layout.UnitsAcross);
        return best.Count - from >= minimum
            ? new Run { Trace = best, From = from, Count = best.Count - from, Offset = new int[layout.Components.Length] }
            : null;
    }

    /// <summary>Decides which unit of the picture the run starts at and what its true flat values are. False if it cannot be placed.</summary>
    private static bool Place(Run run, Layout layout, Guide? guide, int placed, int total, Run? sound)
    {
        var trace = run.Trace;
        int interval = layout.RestartInterval;
        int modulus = run.Modulus, residue = run.Residue;

        int first;
        if (trace.ReachedEnd)
        {
            first = total - run.Count;
            if (first < placed || first % modulus != residue % modulus)
            {
                return false;
            }
            // A recovered file can hold the end of another picture from the same camera instead.
            if (guide is not null && Slide(run, layout, guide, 0, total, judgeAt: first) < 0)
            {
                return false;
            }
        }
        else if (guide is null || run.Count > total - placed)
        {
            return false;
        }
        else
        {
            first = Slide(run, layout, guide, placed, total);
            if (first < 0)
            {
                return false;
            }
        }
        run.FirstUnit = first;

        if (interval > 0)
        {
            return true; // flat values start afresh at each marker: nothing to work out
        }

        int components = layout.Components.Length;
        for (int c = 0; c < components; c++)
        {
            var differences = new List<float>(run.Count);
            if (guide is not null)
            {
                float toSteps = 8f / layout.DcStep(c);
                var plane = c == 0 ? guide.Y : c == 1 ? guide.Cb : guide.Cr;
                for (int i = 0; i < run.Count; i++)
                {
                    float own = c == 0 ? trace.Luma[run.From + i] : trace.Pred[(run.From + i) * components + c];
                    differences.Add((plane[first + i] - 128) * toSteps - own);
                }
            }
            else
            {
                // No preview: assume the run is as bright and as coloured, on average, as the sound part.
                float target = 0;
                if (sound is not null)
                {
                    for (int i = 0; i < sound.Count; i++) target += sound.Trace.Pred[i * components + c];
                    target /= sound.Count;
                }
                float own = 0;
                for (int i = 0; i < run.Count; i++) own += trace.Pred[(run.From + i) * components + c];
                differences.Add(target - own / run.Count);
            }
            differences.Sort();
            run.Offset[c] = (int)MathF.Round(differences[differences.Count / 2]);
        }
        return true;
    }

    /// <summary>
    /// Finds where the run fits the preview: the unit it starts at, or -1 if no place stands out.
    /// <para>
    /// The run itself says which column it starts in, when the picture's left and right edges
    /// differ: reading along it, the jump from the end of one row to the start of the next
    /// comes round at the same place every row. That leaves only the row to find, which is as
    /// well, because a picture shifted by one unit sideways fits a small preview nearly as
    /// well as it does in its true place.
    /// </para>
    /// </summary>
    private static int Slide(Run run, Layout layout, Guide guide, int placed, int total, int judgeAt = -1)
    {
        var trace = run.Trace;
        int across = layout.UnitsAcross, count = run.Count, channels = layout.Components.Length >= 3 ? 3 : 1;

        // The run's own values, in the preview's terms (0 to 255, give or take a constant).
        var own = new float[channels][];
        for (int c = 0; c < channels; c++)
        {
            own[c] = new float[count];
            float scale = layout.DcStep(c) / 8f;
            for (int i = 0; i < count; i++)
            {
                own[c][i] = (c == 0 ? trace.Luma[run.From + i] : trace.Pred[(run.From + i) * layout.Components.Length + c]) * scale;
            }
        }

        // Which columns the run may start in. A strong upright edge in the picture makes a
        // jump every row too, so every column with a jump near the largest is kept, and the
        // fit to the preview decides between them.
        HashSet<int>? columns = null;
        if (count >= across * 3)
        {
            var jump = new float[across];
            var rows = new int[across];
            for (int i = 1; i < count; i++)
            {
                jump[i % across] += Math.Abs(own[0][i] - own[0][i - 1]);
                rows[i % across]++;
            }
            for (int p = 0; p < across; p++) jump[p] /= Math.Max(1, rows[p]);
            var sorted = (float[])jump.Clone();
            Array.Sort(sorted);
            float largest = sorted[^1], typical = sorted[across / 2];
            var strong = Enumerable.Range(0, across).Where(p => jump[p] >= 0.6f * largest && jump[p] > 2.5f * typical).ToList();
            if (strong.Count is > 0 and <= 6)
            {
                // The run's unit p starts a row, so its first unit is this far along one.
                columns = [.. strong.Select(p => (across - p) % across)];
            }
        }

        var planes = new[] { guide.Y, guide.Cb, guide.Cr };
        double Fit(int k, int step)
        {
            double fit = 0, weight = 0;
            for (int c = 0; c < channels; c++)
            {
                double sa = 0, sg = 0, saa = 0, sgg = 0, sag = 0;
                int n = 0;
                var a = own[c];
                var g = planes[c];
                for (int i = 0; i < count; i += step, n++)
                {
                    double x = a[i], y = g[k + i];
                    sa += x; sg += y; saa += x * x; sgg += y * y; sag += x * y;
                }
                double va = saa - sa * sa / n, vg = sgg - sg * sg / n;
                if (va > n && vg > n) // a channel that is flat says nothing
                {
                    double w = c == 0 ? 2 : 1;
                    fit += w * (sag - sa * sg / n) / Math.Sqrt(va * vg);
                    weight += w;
                }
            }
            return weight > 0 ? fit / weight : -1;
        }

        // A recovered file can run on from this picture into part of another taken with the same
        // camera, which reads just as well. Whether a stretch of the run is this picture at all:
        // its brightness must follow the preview's there, unless both are too plain to tell (a
        // spread under 8 levels).
        bool Belongs(int k, int from, int length, double atLeast)
        {
            double sa = 0, sg = 0, saa = 0, sgg = 0, sag = 0;
            for (int i = from; i < from + length; i++)
            {
                double x = own[0][i], y = guide.Y[k + i];
                sa += x; sg += y; saa += x * x; sgg += y * y; sag += x * y;
            }
            double va = saa / length - sa * sa / length / length, vg = sgg / length - sg * sg / length / length;
            if (va < 64 && vg < 64)
            {
                return true;
            }
            return va > 1 && vg > 1 && (sag / length - sa * sg / length / length) / Math.Sqrt(va * vg) >= atLeast;
        }

        if (judgeAt >= 0)
        {
            return Belongs(judgeAt, 0, count, MinMatch) ? judgeAt : -1;
        }

        // Rows at the end that are not this picture are dropped, and two more with them, since
        // the join can fall inside a pair of rows that still passes.
        void TrimEnd(int k)
        {
            int pair = 2 * across, kept = count;
            while (kept > 4 * pair && !Belongs(k, kept - pair, pair, 0.3))
            {
                kept -= pair;
            }
            if (kept < count)
            {
                run.Count = kept - pair;
                run.Trace.ReachedEnd = false;
            }
        }

        var candidates = new List<(int Unit, double Fit)>();
        int coarse = Math.Max(1, count / 1500);
        for (int k = placed; k + count <= total; k++)
        {
            if (k % run.Modulus == run.Residue % run.Modulus && (columns is null || columns.Contains(k % across)))
            {
                candidates.Add((k, Fit(k, coarse)));
            }
        }
        if (candidates.Count == 0)
        {
            return -1;
        }

        // The best few by the quick measure are measured again in full.
        var finalists = candidates.OrderByDescending(c => c.Fit).Take(32).Select(c => (c.Unit, Fit: Fit(c.Unit, 1))).OrderByDescending(c => c.Fit).ToList();
        var best = finalists[0];
        if (best.Fit < MinMatch)
        {
            return -1;
        }

        // It must stand out. From every other place, when restart markers leave only places far
        // apart to choose from. Otherwise from every place that is not close by: the best fit is
        // taken, and the position is called approximate if a small preview cannot tell one row
        // of units from the next (measured against the truth, a 160 x 120 preview of an 8
        // megapixel picture was mostly a row or two out, and up to six).
        bool Beside((int Unit, double Fit) c) => Math.Abs(c.Unit - best.Unit) <= 2;
        bool Near((int Unit, double Fit) c)
        {
            int rows = (int)Math.Round((c.Unit - best.Unit) / (double)across);
            return Math.Abs(rows) <= 3 && Math.Abs(c.Unit - best.Unit - rows * across) <= 2;
        }
        double other = finalists.Where(c => !Beside(c)).Select(c => c.Fit).DefaultIfEmpty(-1).Max();
        double far = Math.Max(
            finalists.Where(c => !Near(c)).Select(c => c.Fit).DefaultIfEmpty(-1).Max(),
            candidates.Where(c => !Near(c)).Select(c => c.Fit).DefaultIfEmpty(-1).Max());
        run.Note = $", fit {best.Fit:F3} (next {other:F3}, elsewhere {far:F3})";
        bool distinct = best.Fit - other >= StandsOut;
        if (run.Modulus > 1 ? !distinct : best.Fit - far < StandsOut)
        {
            return -1;
        }
        run.Approximate = run.Modulus == 1 && (!distinct || guide.RowsPerUnitRow < 0.75);
        TrimEnd(best.Unit);
        return best.Unit;
    }

    /// <summary>
    /// The rebuilt picture as a JPEG file: the original header, then every unit of the picture
    /// in order. Units of real data are copied bit for bit (the first of each recovered run has
    /// its flat values re-written to carry on from what now precedes it). Units nothing was
    /// found for are filled in from the camera's preview, enlarged, or left grey if there is
    /// none. Null if it cannot be made.
    /// </summary>
    public static byte[]? Rebuild(byte[] data, JpegRebuildPlan plan)
    {
        var picture = plan.Picture;
        if (picture.Layout is not Layout layout || picture.DataStart > data.Length)
        {
            return null;
        }
        var components = layout.Components;
        var blocks = layout.BlockComponents;
        int interval = layout.RestartInterval;
        var filler = Filler.Create(data, plan.Preview, picture, layout);
        if (filler is null)
        {
            return null;
        }

        var output = new BitWriter(data.Length);
        output.Bytes(data.AsSpan(picture.Offset, picture.DataStart - picture.Offset));
        var pred = new int[components.Length];
        int unit = 0;

        void StartUnit()
        {
            if (interval > 0 && unit > 0 && unit % interval == 0)
            {
                output.Marker((byte)(0xD0 + ((unit / interval - 1) & 7)));
                Array.Clear(pred);
            }
        }

        bool FillTo(int end)
        {
            for (; unit < end; unit++)
            {
                StartUnit();
                if (!filler.Write(output, unit, pred)) return false;
            }
            return true;
        }

        foreach (var run in plan.Runs.Cast<Run>().OrderBy(r => r.FirstUnit))
        {
            if (run.FirstUnit < unit || !FillTo(run.FirstUnit))
            {
                return null;
            }
            var trace = run.Trace;
            for (int i = 0; i < run.Count; i++, unit++)
            {
                StartUnit();
                int at = run.From + i;
                var bits = At(data, trace.Pos[at], trace.BitsLeft[at], picture.DataStart);
                if (i > 0 || unit == 0)
                {
                    Copy(ref bits, output, trace.Bits[at]);
                    continue;
                }

                // The first unit of a run: its flat values are stored as differences from units
                // that are not there, so they are written again as differences from what is.
                var before = at == 0 || (interval > 0 && at % interval == 0)
                    ? (int[])(at == 0 ? trace.Initial : new int[components.Length]).Clone()
                    : trace.Pred.GetRange((at - 1) * components.Length, components.Length).ToArray();
                var seen = new bool[components.Length];
                foreach (int c in blocks)
                {
                    var component = components[c];
                    var dc = layout.Dc[component.Dc]!;
                    var whole = bits;   // a reader is a value: this is a second one at the same place
                    int difference = 0;
                    ReadBlock(ref whole, ref difference, dc, layout.Ac[component.Ac]!);
                    var flat = bits;
                    flat.Receive(dc.Decode(ref flat));
                    if (whole.Problem is not null || flat.Problem is not null)
                    {
                        return null;
                    }
                    int total = (int)(whole.Consumed - bits.Consumed), flatBits = (int)(flat.Consumed - bits.Consumed);
                    before[c] += difference;

                    if (seen[c])
                    {
                        Copy(ref bits, output, total);
                    }
                    else
                    {
                        seen[c] = true;
                        if (!WriteFlat(output, dc, before[c] + run.Offset[c] - pred[c])) return null;
                        bits = flat;
                        Copy(ref bits, output, total - flatBits);
                    }
                }
            }
            int last = run.From + run.Count - 1;
            for (int c = 0; c < components.Length; c++)
            {
                pred[c] = trace.Pred[last * components.Length + c] + run.Offset[c];
            }
        }
        if (!FillTo(layout.Total))
        {
            return null;
        }
        output.Marker(0xD9);
        return output.ToArray();
    }

    /// <summary>A reader placed at a unit boundary found earlier.</summary>
    private static BitReader At(byte[] data, int pos, int bitsLeft, int dataStart)
    {
        if (bitsLeft == 0)
        {
            return new BitReader(data, pos);
        }
        // Part of the byte before is still to be read: an FF and its zero count as that one byte.
        int from = pos - 2 >= dataStart && data[pos - 1] == 0x00 && data[pos - 2] == 0xFF ? pos - 2 : pos - 1;
        var bits = new BitReader(data, from);
        bits.Skip(8 - bitsLeft);
        return bits;
    }

    private static void Copy(ref BitReader from, BitWriter to, int count)
    {
        while (count > 0)
        {
            int n = Math.Min(16, count);
            to.Write(from.Peek16() >> (16 - n), n);
            from.Skip(n);
            count -= n;
        }
    }

    /// <summary>Writes a flat-value difference the way the format stores one. False if the table has no code for its size.</summary>
    private static bool WriteFlat(BitWriter output, Huffman table, int difference)
    {
        int magnitude = Math.Abs(difference), size = 0;
        while (magnitude >> size != 0) size++;
        if (size > 11 || !table.TryEncode(size, out int code, out int length))
        {
            return false;
        }
        output.Write(code, length);
        if (size > 0)
        {
            output.Write(difference >= 0 ? difference : difference + (1 << size) - 1, size);
        }
        return true;
    }

    /// <summary>Collects bits into bytes the way picture data is stored: an FF is followed by a zero.</summary>
    private sealed class BitWriter(int capacity)
    {
        private readonly MemoryStream _stream = new(capacity);
        private int _current, _count;

        public void Bytes(ReadOnlySpan<byte> bytes) => _stream.Write(bytes);

        public void Write(int value, int bits)
        {
            for (int i = bits - 1; i >= 0; i--)
            {
                _current = (_current << 1) | ((value >> i) & 1);
                if (++_count == 8)
                {
                    _stream.WriteByte((byte)_current);
                    if (_current == 0xFF) _stream.WriteByte(0);
                    (_current, _count) = (0, 0);
                }
            }
        }

        /// <summary>Fills the byte in progress with ones, as the format requires before a marker, and writes the marker.</summary>
        public void Marker(byte marker)
        {
            if (_count > 0) Write((1 << (8 - _count)) - 1, 8 - _count);
            _stream.WriteByte(0xFF);
            _stream.WriteByte(marker);
        }

        public byte[] ToArray() => _stream.ToArray();
    }

    /// <summary>The camera's preview, sampled at any point of the full-size picture.</summary>
    private sealed class PreviewPixels
    {
        /// <summary>Brightness and the two colour values of each preview pixel, 0 to 255.</summary>
        private readonly float[][] _planes;
        private readonly int _width, _height;
        private readonly float _left, _top, _scaleX, _scaleY;

        private PreviewPixels(float[][] planes, int width, int height, int pictureWidth, int pictureHeight)
        {
            (_planes, _width, _height) = (planes, width, height);
            // A preview of another shape holds the picture between black bars.
            double shape = (double)pictureWidth / pictureHeight;
            float usedWidth = width, usedHeight = height;
            if (Math.Abs(shape - (double)width / height) > 0.03 * shape)
            {
                if ((double)width / height > shape) usedWidth = (float)(height * shape);
                else usedHeight = (float)(width / shape);
            }
            _left = (width - usedWidth) / 2;
            _top = (height - usedHeight) / 2;
            _scaleX = usedWidth / pictureWidth;
            _scaleY = usedHeight / pictureHeight;
        }

        public static PreviewPixels? Create(byte[] data, JpegPicture preview, JpegPicture picture)
        {
            if (preview.End > data.Length || preview.End <= preview.Offset)
            {
                return null;
            }
            using var encoded = SKData.CreateCopy(data.AsSpan(preview.Offset, preview.End - preview.Offset));
            using var codec = SKCodec.Create(encoded);
            if (codec is null || codec.Info.Width < 16 || codec.Info.Height < 16)
            {
                return null;
            }
            var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var bitmap = new SKBitmap(info);
            if (codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success)
            {
                return null;
            }
            var bgra = bitmap.Bytes;
            int n = info.Width * info.Height;
            var planes = new[] { new float[n], new float[n], new float[n] };
            for (int i = 0; i < n; i++)
            {
                float b = bgra[i * 4], g = bgra[i * 4 + 1], r = bgra[i * 4 + 2];
                planes[0][i] = 0.299f * r + 0.587f * g + 0.114f * b;
                planes[1][i] = 128 - 0.168736f * r - 0.331264f * g + 0.5f * b;
                planes[2][i] = 128 + 0.5f * r - 0.418688f * g - 0.081312f * b;
            }
            return new PreviewPixels(planes, info.Width, info.Height, picture.Width, picture.Height);
        }

        /// <summary>Brightness (0) or a colour value (1, 2) at a point of the full-size picture.</summary>
        public float Sample(int plane, float x, float y)
        {
            float px = Math.Clamp(_left + x * _scaleX - 0.5f, 0, _width - 1);
            float py = Math.Clamp(_top + y * _scaleY - 0.5f, 0, _height - 1);
            int x0 = (int)px, y0 = (int)py;
            int x1 = Math.Min(x0 + 1, _width - 1), y1 = Math.Min(y0 + 1, _height - 1);
            float fx = px - x0, fy = py - y0;
            var p = _planes[plane];
            float top = p[y0 * _width + x0] * (1 - fx) + p[y0 * _width + x1] * fx;
            float bottom = p[y1 * _width + x0] * (1 - fx) + p[y1 * _width + x1] * fx;
            return top * (1 - fy) + bottom * fy;
        }
    }

    /// <summary>The preview's brightness and colour averaged over each unit of the picture.</summary>
    private sealed class Guide
    {
        public required float[] Y, Cb, Cr;
        /// <summary>How many of the preview's rows of pixels one row of the picture's units covers.</summary>
        public double RowsPerUnitRow;

        public static Guide? Create(byte[] data, JpegPicture preview, JpegPicture picture, Layout layout)
        {
            if (PreviewPixels.Create(data, preview, picture) is not { } pixels)
            {
                return null;
            }
            int width = 8 * layout.HMax, height = 8 * layout.VMax;
            var guide = new Guide
            {
                Y = new float[layout.Total], Cb = new float[layout.Total], Cr = new float[layout.Total],
                RowsPerUnitRow = (double)preview.Height / layout.UnitRows,
            };
            for (int unit = 0; unit < layout.Total; unit++)
            {
                int left = unit % layout.UnitsAcross * width, top = unit / layout.UnitsAcross * height;
                float y = 0, cb = 0, cr = 0;
                for (int j = 0; j < 3; j++)
                {
                    for (int i = 0; i < 3; i++)
                    {
                        float sx = left + (i + 0.5f) * width / 3, sy = top + (j + 0.5f) * height / 3;
                        y += pixels.Sample(0, sx, sy);
                        cb += pixels.Sample(1, sx, sy);
                        cr += pixels.Sample(2, sx, sy);
                    }
                }
                (guide.Y[unit], guide.Cb[unit], guide.Cr[unit]) = (y / 9, cb / 9, cr / 9);
            }
            return guide;
        }
    }

    /// <summary>Makes the units nothing was found for: from the preview, enlarged, or plain grey.</summary>
    private sealed class Filler
    {
        private static readonly int[] ZigZag =
        [
            0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
            35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
        ];
        private static readonly float[] Cosine = MakeCosine();

        private readonly Layout _layout;
        private readonly PreviewPixels? _pixels;
        private readonly float[] _samples = new float[64], _half = new float[64], _values = new float[64];
        private readonly int[] _quantised = new int[64];

        private Filler(Layout layout, PreviewPixels? pixels) => (_layout, _pixels) = (layout, pixels);

        public static Filler? Create(byte[] data, JpegPicture? preview, JpegPicture picture, Layout layout)
        {
            PreviewPixels? pixels = null;
            if (preview is not null && (pixels = PreviewPixels.Create(data, preview, picture)) is null)
            {
                return null;
            }
            return new Filler(layout, pixels);
        }

        private static float[] MakeCosine()
        {
            var table = new float[64];
            for (int u = 0; u < 8; u++)
            {
                for (int x = 0; x < 8; x++)
                {
                    table[u * 8 + x] = (float)(Math.Cos((2 * x + 1) * u * Math.PI / 16) * (u == 0 ? Math.Sqrt(0.125) : 0.5));
                }
            }
            return table;
        }

        /// <summary>Writes one filled-in unit, updating the running flat values. False if the picture's tables cannot express it.</summary>
        public bool Write(BitWriter output, int unit, int[] pred)
        {
            var layout = _layout;
            int hMax = layout.HMax, vMax = layout.VMax;
            int left = unit % layout.UnitsAcross * 8 * hMax, top = unit / layout.UnitsAcross * 8 * vMax;
            for (int c = 0; c < layout.Components.Length; c++)
            {
                var component = layout.Components[c];
                int across = layout.Single ? 1 : component.H, down = layout.Single ? 1 : component.V;
                float stepX = (float)hMax / across, stepY = (float)vMax / down;
                var dc = layout.Dc[component.Dc]!;
                var ac = layout.Ac[component.Ac]!;
                var quant = layout.Quant[component.Tq];
                for (int by = 0; by < down; by++)
                {
                    for (int bx = 0; bx < across; bx++)
                    {
                        Array.Clear(_quantised);
                        if (_pixels is not null && quant is not null)
                        {
                            for (int j = 0; j < 8; j++)
                            {
                                for (int i = 0; i < 8; i++)
                                {
                                    _samples[j * 8 + i] = _pixels.Sample(Math.Min(c, 2), left + (bx * 8 + i + 0.5f) * stepX, top + (by * 8 + j + 0.5f) * stepY) - 128;
                                }
                            }
                            Transform(quant);
                        }
                        if (!WriteBlock(output, dc, ac, ref pred[c])) return false;
                    }
                }
            }
            return true;
        }

        /// <summary>The block's samples as the format stores them: frequencies, each divided by the picture's own step for it.</summary>
        private void Transform(int[] quant)
        {
            for (int y = 0; y < 8; y++)
            {
                for (int u = 0; u < 8; u++)
                {
                    float sum = 0;
                    for (int x = 0; x < 8; x++) sum += _samples[y * 8 + x] * Cosine[u * 8 + x];
                    _half[y * 8 + u] = sum;
                }
            }
            for (int u = 0; u < 8; u++)
            {
                for (int v = 0; v < 8; v++)
                {
                    float sum = 0;
                    for (int y = 0; y < 8; y++) sum += _half[y * 8 + u] * Cosine[v * 8 + y];
                    _values[v * 8 + u] = sum;
                }
            }
            for (int i = 0; i < 64; i++)
            {
                int q = (int)MathF.Round(_values[ZigZag[i]] / Math.Max(1, quant[i]));
                _quantised[i] = Math.Clamp(q, i == 0 ? -1023 : -511, i == 0 ? 1023 : 511);
            }
        }

        private bool WriteBlock(BitWriter output, Huffman dc, Huffman ac, ref int pred)
        {
            // A picture's table may have no code for a step as large as the one wanted (from
            // real picture to filling, or after a restart marker): then the largest step it can
            // store is taken, and the blocks that follow make up the rest.
            int step = _quantised[0] - pred;
            for (int size = 11; size >= 0 && !WriteFlat(output, dc, step); size--)
            {
                if (size == 0) return false;
                int most = (1 << (size - 1)) - 1;
                step = Math.Clamp(step, -most, most);
            }
            if (!ac.TryEncode(0x00, out int endCode, out int endLength))
            {
                return false;
            }
            pred += step;

            int last = 63;
            while (last > 0 && _quantised[last] == 0) last--;
            int run = 0;
            for (int i = 1; i <= last; i++)
            {
                int value = _quantised[i];
                if (value == 0)
                {
                    run++;
                    continue;
                }
                int magnitude = Math.Abs(value), size = 0;
                while (magnitude >> size != 0) size++;
                // A value the table has no code for is left out: the block is a little flatter for it.
                if (!ac.TryEncode(((run & 15) << 4) | size, out int code, out int length) || (run > 15 && !ac.TryEncode(0xF0, out _, out _)))
                {
                    run++;
                    continue;
                }
                for (; run > 15; run -= 16)
                {
                    ac.TryEncode(0xF0, out int skipCode, out int skipLength);
                    output.Write(skipCode, skipLength);
                }
                output.Write(code, length);
                output.Write(value >= 0 ? value : value + (1 << size) - 1, size);
                run = 0;
            }
            if (last < 63 || run > 0)
            {
                output.Write(endCode, endLength);
            }
            return true;
        }
    }
}
