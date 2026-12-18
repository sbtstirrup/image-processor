using ImageProcessor.Imaging;

namespace ImageProcessor.Analysis;

/// <summary>
/// Where one picture sits inside another. A point (x, y) of the crop, in pixels of its work
/// picture, is at (<see cref="Left"/> + x / <see cref="Scale"/>, <see cref="Top"/> + y / <see cref="Scale"/>)
/// in the original's work picture. <see cref="Inliers"/> is how many spots agree on that.
/// </summary>
public sealed record CropFit(double Scale, double Left, double Top, int Inliers);

/// <summary>Works out whether, and where, one picture is a part of another from their <see cref="CropFeature"/>s.</summary>
public static class CropMatcher
{
    /// <summary>
    /// Two fingerprints differing in at most this many of their 128 bits may be the same spot.
    /// Measured on crops of real photos: about 8 in 10 true pairs are within it, and fewer
    /// than 1 in 10,000 pairs of unrelated spots. Used when two pictures are compared with
    /// each other, where the arrangement of the spots weeds out the chance ones.
    /// </summary>
    public const int MaxDescriptorDistance = 16;

    /// <summary>
    /// The stricter limit used when searching a whole library for pictures with spots in
    /// common, where chance likenesses must be rare: 4 in 10 true pairs, 1 in a million
    /// unrelated ones.
    /// </summary>
    public const int SearchDescriptorDistance = 8;

    /// <summary>Width, in pixels of the original's work picture, of the bins the candidate positions are sorted into.</summary>
    private const double Bin = 6;

    /// <summary>A spot counts for a position when it lands within this many pixels of where that position puts it.</summary>
    private const double Tolerance = 2.5;

    private readonly record struct Pairing(int Original, int Crop, int LevelGap);

    /// <summary>
    /// The placement of <paramref name="crop"/> inside <paramref name="original"/> that the
    /// most spots agree on, or null when fewer than three do.
    /// </summary>
    public static CropFit? Estimate(CropFeature[] original, CropFeature[] crop, int maxDistance = MaxDescriptorDistance)
    {
        // A crop shows the scene larger, so its spot is found in the same or a more reduced view.
        var pairings = new List<Pairing>();
        for (int c = 0; c < crop.Length; c++)
        {
            for (int o = 0; o < original.Length; o++)
            {
                if (crop[c].Level >= original[o].Level && CropFeatures.Distance(crop[c], original[o]) <= maxDistance)
                {
                    pairings.Add(new Pairing(o, c, crop[c].Level - original[o].Level));
                }
            }
        }
        return Estimate(original, crop, pairings);
    }

    /// <summary>
    /// The better of the two placements, <paramref name="b"/> inside <paramref name="a"/> or
    /// the other way round, for two pictures that may each show the scene the larger. The
    /// fingerprints are compared once for both.
    /// </summary>
    public static CropFit? EstimateEitherWay(CropFeature[] a, CropFeature[] b, int maxDistance = MaxDescriptorDistance)
    {
        var forward = new List<Pairing>();
        var backward = new List<Pairing>();
        for (int i = 0; i < a.Length; i++)
        {
            for (int j = 0; j < b.Length; j++)
            {
                if (CropFeatures.Distance(a[i], b[j]) > maxDistance) continue;
                if (b[j].Level >= a[i].Level) forward.Add(new Pairing(i, j, b[j].Level - a[i].Level));
                if (a[i].Level >= b[j].Level) backward.Add(new Pairing(j, i, a[i].Level - b[j].Level));
            }
        }
        var first = Estimate(a, b, forward);
        var second = Estimate(b, a, backward);
        return (first?.Inliers ?? 0) >= (second?.Inliers ?? 0) ? first : second;
    }

    private static CropFit? Estimate(CropFeature[] original, CropFeature[] crop, List<Pairing> pairings)
    {
        if (pairings.Count < 3)
        {
            return null;
        }

        // Each pairing says where the crop's corner would be; the true position collects the most votes.
        var votes = new Dictionary<(int Gap, int X, int Y), int>();
        foreach (var p in pairings)
        {
            double scale = CropFeatures.ScaleOf(p.LevelGap);
            var key = (p.LevelGap, (int)Math.Floor((original[p.Original].X - crop[p.Crop].X / scale) / Bin), (int)Math.Floor((original[p.Original].Y - crop[p.Crop].Y / scale) / Bin));
            votes[key] = votes.GetValueOrDefault(key) + 1;
        }
        (int Gap, int X, int Y) top = default;
        int most = 0;
        foreach (var (key, _) in votes)
        {
            int total = 0;
            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    total += votes.GetValueOrDefault((key.Gap, key.X + dx, key.Y + dy));
                }
            }
            if (total > most)
            {
                most = total;
                top = key;
            }
        }

        double inverse = 1 / CropFeatures.ScaleOf(top.Gap), left = (top.X + 0.5) * Bin, topEdge = (top.Y + 0.5) * Bin;
        int inliers = 0;
        for (int round = 0; round < 4; round++)
        {
            // The first round takes in everything near the winning bin; later ones tighten.
            double tolerance = round == 0 ? Bin * 1.5 : Tolerance;
            var usedOriginal = new HashSet<int>();
            var usedCrop = new HashSet<int>();
            double sumO = 0, sumC = 0, sumOx = 0, sumOy = 0, sumCx = 0, sumCy = 0;
            var chosen = new List<Pairing>();
            foreach (var p in pairings)
            {
                if (Math.Abs(p.LevelGap - top.Gap) > 1)
                {
                    continue;
                }
                double ex = left + crop[p.Crop].X * inverse - original[p.Original].X, ey = topEdge + crop[p.Crop].Y * inverse - original[p.Original].Y;
                if (ex * ex + ey * ey <= tolerance * tolerance && usedOriginal.Add(p.Original) && usedCrop.Add(p.Crop))
                {
                    chosen.Add(p);
                    sumOx += original[p.Original].X;
                    sumOy += original[p.Original].Y;
                    sumCx += crop[p.Crop].X;
                    sumCy += crop[p.Crop].Y;
                }
            }
            inliers = chosen.Count;
            if (inliers < 3)
            {
                return null;
            }

            // Least squares for original = left/top + crop x inverse.
            double meanOx = sumOx / inliers, meanOy = sumOy / inliers, meanCx = sumCx / inliers, meanCy = sumCy / inliers;
            foreach (var p in chosen)
            {
                double cx = crop[p.Crop].X - meanCx, cy = crop[p.Crop].Y - meanCy;
                sumO += cx * (original[p.Original].X - meanOx) + cy * (original[p.Original].Y - meanOy);
                sumC += cx * cx + cy * cy;
            }
            if (sumC < 1 || sumO <= 0)
            {
                return null;
            }
            inverse = sumO / sumC;
            left = meanOx - inverse * meanCx;
            topEdge = meanOy - inverse * meanCy;
        }
        return new CropFit(1 / inverse, left, topEdge, inliers);
    }

    /// <summary>
    /// How alike the crop and the part of the original it is placed on are, 1 for the same
    /// picture. The placement is nudged by up to a pixel each way and the best result kept,
    /// since it is only known to about that.
    /// </summary>
    public static double Correlation(GrayImage original, GrayImage crop, CropFit fit)
    {
        double width = crop.Width / fit.Scale, height = crop.Height / fit.Scale;
        double longest = Math.Max(width, height);
        double grid = Math.Clamp(longest, 16, 64) / longest;
        int columns = Math.Max(4, (int)Math.Round(width * grid)), rows = Math.Max(4, (int)Math.Round(height * grid));
        var small = crop.Resize(columns, rows);
        double best = -1;
        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                best = Math.Max(best, small.Correlation(original.Resample(fit.Left + dx, fit.Top + dy, width, height, columns, rows)));
            }
        }
        return best;
    }
}
