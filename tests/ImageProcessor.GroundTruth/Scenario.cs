namespace ImageProcessor.GroundTruth;

/// <summary>
/// One way of damaging a sound photograph, as recovered files are found damaged: on 4 KB
/// cluster boundaries. <see cref="Runs"/> is how many stretches of picture data are left
/// after the first gap, each of which a rebuild should put back. The donor is another sound
/// photograph, for the clusters of other files that recovered files have in them.
/// </summary>
public sealed record Scenario(string Name, int Runs, Func<byte[], Random, byte[], byte[]> Damage)
{
    private const int Cluster = 4096;

    public static readonly IReadOnlyList<Scenario> All =
    [
        new("hole", 1, (data, rng, _) =>
        {
            var (a, b) = Stretch(rng);
            return Blank(data, a, b);
        }),
        new("two holes", 2, (data, rng, _) =>
        {
            var (a, b) = Stretch(rng);
            return Blank(Blank(data, a, b), b + 0.08, b + 0.14);
        }),
        new("hole, cut short", 1, (data, rng, _) =>
        {
            var (a, b) = Stretch(rng);
            return Cut(Blank(data, a, b), Math.Min(0.97, b + 0.2));
        }),
        new("cut short", 0, (data, rng, _) => Cut(data, 0.3 + rng.NextDouble() * 0.5)),
        // Clusters of something that is not a picture, where a hole would be.
        new("other data", 1, (data, rng, _) =>
        {
            var (a, b) = Stretch(rng);
            var junk = new byte[data.Length];
            rng.NextBytes(junk);
            return Overwrite(data, a, b, junk, 0);
        }),
        // The start of another picture's file (its header and metadata), where a hole would be.
        new("another file's start", 1, (data, rng, donor) =>
        {
            var (a, b) = Stretch(rng);
            return Overwrite(data, a, b, donor, 0);
        }),
        // Part of another picture's data, which may read just as well as this one's.
        new("another picture's data", 1, (data, rng, donor) =>
        {
            var (a, b) = Stretch(rng);
            return Overwrite(data, a, b, donor, Boundary(donor, 0.4));
        }),
        // A hole, and then the end of another picture in place of this one's.
        new("hole, another picture's end", 1, (data, rng, donor) =>
        {
            var (a, b) = Stretch(rng);
            int keep = Boundary(data, Math.Min(0.9, b + 0.2)), tail = Math.Min(donor.Length, Boundary(data, 0.08) + donor.Length % Cluster);
            return [.. Blank(data, a, b).AsSpan(0, keep), .. donor.AsSpan(donor.Length - tail)];
        }),
    ];

    /// <summary>Where a hole starts and ends, as fractions of the file.</summary>
    private static (double From, double To) Stretch(Random rng)
    {
        double a = 0.15 + rng.NextDouble() * 0.4;
        return (a, a + 0.05 + rng.NextDouble() * 0.2);
    }

    public static int Boundary(byte[] data, double fraction) => Math.Min(data.Length, (int)(data.Length * fraction / Cluster) * Cluster);

    public static byte[] Blank(byte[] data, double from, double to)
    {
        var copy = (byte[])data.Clone();
        int a = Boundary(data, from), b = Boundary(data, to);
        if (b > a) Array.Clear(copy, a, b - a);
        return copy;
    }

    /// <summary>Replaces a stretch with the donor's bytes from <paramref name="donorFrom"/> on, as far as they go.</summary>
    public static byte[] Overwrite(byte[] data, double from, double to, byte[] donor, int donorFrom)
    {
        var copy = (byte[])data.Clone();
        int a = Boundary(data, from), b = Boundary(data, to);
        int length = Math.Max(0, Math.Min(b - a, donor.Length - donorFrom));
        donor.AsSpan(donorFrom, length).CopyTo(copy.AsSpan(a));
        return copy;
    }

    public static byte[] Cut(byte[] data, double at) => data[..Boundary(data, at)];
}
