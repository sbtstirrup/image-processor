using System.Diagnostics;
using ImageProcessor.GroundTruth;
using ImageProcessor.Imaging;
using SkiaSharp;

// Measures the rebuilding of damaged pictures against the truth.
//
// Each sound photograph given is damaged in each of the ways in Scenario.All, rebuilt, and the
// result compared with the photograph it was made from: is every stretch of recovered data back
// where it came from, and how close are the pixels. The photographs are only read; nothing is
// written unless --save is given.
//
//   dotnet run -c Release --project tests/ImageProcessor.GroundTruth -- <folders or files> [--take N] [--save folder] [--only text]
//
// With --copies it measures something else, the closer look the duplicate check takes at two
// pictures (see Copies): copies made from each photograph must pass it, and edits of it and
// its neighbours in time must not.
//
// With --blur it measures the blur check (see Blur): pictures made from each photograph with
// the background blurred must not be called blurry, and ones blurred all over must.
//
// With --filing it measures the move of a selection to the upload folder (see Filing): in a
// folder made from the photographs, every selected file must be filed where the move of
// everything would file it, and only what was selected may move.
//
// With --shots it measures the closer look the similar-shot check takes at a shot and the
// sharpest of its group (see Shots): a second take made from each photograph must pass it, and
// one in which something changed must not.
//
// Exit code 1 if anything that must never happen did: a rebuilt file that does not read, the
// sound part changed, or recovered data put in the wrong place without saying it may be.

var inputs = new List<string>();
int take = int.MaxValue;
string? save = null, only = null;
bool copies = false, blur = false, filing = false, shots = false;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--take") take = int.Parse(args[++i]);
    else if (args[i] == "--save") save = args[++i];
    else if (args[i] == "--only") only = args[++i];
    else if (args[i] == "--copies") copies = true;
    else if (args[i] == "--blur") blur = true;
    else if (args[i] == "--filing") filing = true;
    else if (args[i] == "--shots") shots = true;
    else inputs.Add(args[i]);
}
if (inputs.Count == 0)
{
    Console.WriteLine("Give one or more folders or files of sound JPEG photographs. Options: --take N (photos per folder, spread evenly), --save folder (keep the rebuilt copies), --only text (just the kinds of damage whose name has the text in it).");
    return 2;
}
if (save is not null) Directory.CreateDirectory(save);

var files = new List<string>();
var everything = new List<string>(); // before --take: the copies check looks for neighbours in time among all of them
foreach (string input in inputs)
{
    if (!Directory.Exists(input))
    {
        files.Add(input);
        everything.Add(input);
        continue;
    }
    var found = Directory.EnumerateFiles(input).Where(p => Path.GetExtension(p).ToLowerInvariant() is ".jpg" or ".jpeg").Order(StringComparer.OrdinalIgnoreCase).ToList();
    int step = Math.Max(1, found.Count / Math.Max(1, take));
    files.AddRange(found.Where((_, i) => i % step == 0).Take(take));
    everything.AddRange(found);
}

if (copies)
{
    return Copies.Run(files, everything);
}
if (blur)
{
    return Blur.Run(files);
}
if (shots)
{
    return Shots.Run(files, everything);
}
if (filing)
{
    return Filing.Run(files);
}

var results = new List<Result>();
var failures = new List<string>();
var notSound = new List<string>();
var clock = Stopwatch.StartNew();
int photos = 0;
var earlier = new Dictionary<(int, int), List<(byte[] Data, float[] Tiny)>>(); // sound photographs so far, by size
var limits = new List<string>();
var letIn = new List<string>(); // another picture's data taken for this one's
int foreignCases = 0;
int alikeCases = 0;
foreach (string path in files)
{
    byte[] original;
    try { original = File.ReadAllBytes(path); } catch (IOException) { continue; }
    var sound = JpegInspector.Inspect(original);
    if (sound is not { Complete: true, Walked: true } || original.Length < 600_000 || JpegInspector.UnitStarts(original, sound) is not { } truth)
    {
        continue; // not a sound photograph of a kind that is rebuilt
    }
    if (!JpegInspector.MatchPreview(original, sound, Guide(original, sound)).Complete)
    {
        notSound.Add(Path.GetFileName(path)); // or the check is wrong about it: look at the picture
        continue;
    }
    photos++;
    string name = Path.GetFileName(path);
    var exif = ExifReader.Read(path);
    string camera = $"{exif?.Make} {exif?.Model}".Trim() is { Length: > 0 } c ? c : "(camera not named)";
    using var before = SKBitmap.Decode(original);

    // The other picture whose data gets mixed in: from the same camera if there has been one,
    // and of the last few, the one least like this picture. Part of a second shot of the same
    // scene cannot be told from the first by anything here, so where even the least alike is
    // alike, what goes wrong with its data is listed as a limit, not as a failure.
    if (!earlier.TryGetValue((sound.Width, sound.Height), out var same)) earlier[(sound.Width, sound.Height)] = same = [];
    float[] tiny = Tiny(before);
    var donor = same.Count > 0 ? same.MinBy(s => Alike(s.Tiny, tiny))
        : earlier.Values.SelectMany(l => l).LastOrDefault();
    byte[] other = donor.Data ?? [.. original.AsSpan(0, sound.Offset + 2), .. original.AsSpan(original.Length / 2)];
    // Alike as a whole, or in the bottom quarter, where another picture's end lands.
    bool alike = donor.Tiny is not null && (Alike(donor.Tiny, tiny) >= 0.5 || Alike(donor.Tiny[(18 * 32)..], tiny[(18 * 32)..]) >= 0.5);
    same.Add((original, tiny));
    if (same.Count > 6) same.RemoveAt(0);

    foreach (var scenario in Scenario.All.Where(s => only is null || s.Name.Contains(only, StringComparison.OrdinalIgnoreCase)))
    {
        // The same damage every time for the same photograph, so a result can be reproduced.
        var rng = new Random(name.Aggregate(17, (h, ch) => unchecked(h * 31 + ch)) + scenario.Name.Length);
        string label = $"{name} [{scenario.Name}]";
        bool foreign = scenario.Name.Contains("another");
        bool excused = alike && foreign;
        var faults = excused ? limits : foreign ? letIn : failures;
        if (excused) alikeCases++;
        if (foreign) foreignCases++;
        try
        {
            byte[] damaged = scenario.Damage(original, rng, other);
            var picture = JpegInspector.Inspect(damaged);
            var preview = picture is null ? null : Guide(damaged, picture);
            if (picture is not null) picture = JpegInspector.MatchPreview(damaged, picture, preview);
            if (picture is null || picture.Complete)
            {
                faults.Add($"{label}: the damage was not noticed");
                continue;
            }
            var plan = JpegInspector.PlanRebuild(damaged, picture, preview);
            if (plan is null)
            {
                failures.Add($"{label}: no plan was made");
                continue;
            }
            byte[]? rebuilt = JpegInspector.Rebuild(damaged, plan);
            if (rebuilt is null || JpegInspector.Inspect(rebuilt) is not { Complete: true })
            {
                failures.Add($"{label}: the rebuilt file {(rebuilt is null ? "could not be made" : "does not read")}  {plan}");
                continue;
            }
            using var after = SKBitmap.Decode(rebuilt);
            if (after is null || after.Width != before.Width || after.Height != before.Height)
            {
                failures.Add($"{label}: the rebuilt file does not decode at the picture's size");
                continue;
            }
            if (save is not null) File.WriteAllBytes(Path.Combine(save, $"{Path.GetFileNameWithoutExtension(name)} {scenario.Name}.jpg"), rebuilt);

            var result = new Result(camera, scenario, preview is null ? "none" : $"{preview.Width}x{preview.Height}");
            foreach (var part in plan.Parts.Where(p => p.Recovered))
            {
                int belongs = truth.GetValueOrDefault(part.StartBit, -1);
                int off = part.FirstUnit - belongs, rows = (int)Math.Round(off / (double)plan.UnitsAcross);
                var placing = belongs < 0 ? Placing.NotOnAUnit
                    : off == 0 ? Placing.Exact
                    : part.Approximate ? Placing.Approximate
                    : Placing.Wrong;
                result.Placings.Add(placing);
                if (placing == Placing.Approximate) result.RowsOut.Add(Math.Abs(rows) + (off - rows * plan.UnitsAcross != 0 ? 0.5 : 0));
                if (placing is Placing.Wrong or Placing.NotOnAUnit)
                {
                    (belongs < 0 ? faults : failures).Add($"{label}: recovered data from byte {part.StartBit / 8:N0} ({part.Count} units) put at unit {part.FirstUnit}, belongs at {belongs}, and not said to be approximate  {plan}");
                }
            }
            for (int i = plan.Parts.Count(p => p.Recovered); i < scenario.Runs; i++) result.Placings.Add(Placing.LeftOut);

            Compare(before, after, plan, result);
            if (result.Sound.Pixels > 0 && result.Sound.Close < 0.99)
            {
                faults.Add($"{label}: the sound part changed ({result.Sound.Close:P1} of its pixels within 4 levels)");
            }
            results.Add(result);
        }
        catch (Exception ex)
        {
            failures.Add($"{label}: {ex.GetType().Name}: {ex.Message}");
        }
    }
    if (photos % 10 == 0) Console.Error.WriteLine($"{photos} photographs, {clock.Elapsed.TotalSeconds:N0} s");
}

Console.WriteLine($"{photos} sound photographs, {results.Count} damaged copies rebuilt in {clock.Elapsed.TotalSeconds:N0} s");
Console.WriteLine();
Console.WriteLine("Stretches of picture data after a gap, by camera and preview size:");
Console.WriteLine($"  {"camera",-44} {"preview",-9} {"exact",6} {"approx",7} {"left out",9} {"WRONG",6}   rows out when approximate (median, most)");
foreach (var group in results.GroupBy(r => (r.Camera, r.Preview)).OrderBy(g => g.Key.Camera).ThenBy(g => g.Key.Preview))
{
    var placings = group.SelectMany(r => r.Placings).ToList();
    if (placings.Count == 0) continue;
    var out_ = group.SelectMany(r => r.RowsOut).Order().ToList();
    Console.WriteLine($"  {Short(group.Key.Camera, 44),-44} {group.Key.Preview,-9} {placings.Count(p => p == Placing.Exact),6} {placings.Count(p => p == Placing.Approximate),7} {placings.Count(p => p == Placing.LeftOut),9} {placings.Count(p => p is Placing.Wrong or Placing.NotOnAUnit),6}   {(out_.Count > 0 ? $"{out_[out_.Count / 2]:0.#}, {out_[^1]:0.#}" : "")}");
}
var all = results.SelectMany(r => r.Placings).ToList();
Console.WriteLine($"  {"all",-44} {"",-9} {all.Count(p => p == Placing.Exact),6} {all.Count(p => p == Placing.Approximate),7} {all.Count(p => p == Placing.LeftOut),9} {all.Count(p => p is Placing.Wrong or Placing.NotOnAUnit),6}");

Console.WriteLine();
Console.WriteLine("The same, by kind of damage, with how close the pixels of what was put back are to the original:");
Console.WriteLine($"  {"damage",-30} {"exact",6} {"approx",7} {"left out",9} {"WRONG",6}   {"recovered: median",18} {"lowest",8}   rows out when approximate");
foreach (var group in results.GroupBy(r => r.Scenario.Name))
{
    var placings = group.SelectMany(r => r.Placings).ToList();
    var recovered = group.Where(r => r.Recovered.Pixels > 0).Select(r => r.Recovered.Close).Order().ToList();
    Console.WriteLine($"  {group.Key,-30} {placings.Count(p => p == Placing.Exact),6} {placings.Count(p => p == Placing.Approximate),7} {placings.Count(p => p == Placing.LeftOut),9} {placings.Count(p => p is Placing.Wrong or Placing.NotOnAUnit),6}   {(recovered.Count > 0 ? recovered[recovered.Count / 2].ToString("P1") : ""),18} {(recovered.Count > 0 ? recovered[0].ToString("P1") : ""),8}   {string.Join(" ", group.SelectMany(r => r.RowsOut).Order().Select(v => v.ToString("0.#")))}");
}
Console.WriteLine();
Console.WriteLine("Pixels within 4 levels of the original (median over the damaged copies), by camera and preview size:");
Console.WriteLine($"  {"camera",-44} {"preview",-9} {"sound",7} {"recovered",10} {"filled in",10} {"whole",7}");
foreach (var group in results.GroupBy(r => (r.Camera, r.Preview)).OrderBy(g => g.Key.Camera).ThenBy(g => g.Key.Preview))
{
    Console.WriteLine($"  {Short(group.Key.Camera, 44),-44} {group.Key.Preview,-9} {Median(group, r => r.Sound),7} {Median(group, r => r.Recovered),10} {Median(group, r => r.Filled),10} {Median(group, r => r.Whole),7}");
}

Console.WriteLine();
if (notSound.Count > 0)
{
    Console.WriteLine($"{notSound.Count} photograph(s) read soundly but do not match their own preview all the way down, and were left out: {string.Join(", ", notSound)}");
    Console.WriteLine();
}
if (foreignCases > 0)
{
    Console.WriteLine($"Of {foreignCases} damaged copies with part of another picture in them, in {letIn.Count} some of the other picture was taken for this one, or the damage missed:");
    foreach (string one in letIn) Console.WriteLine("  " + one);
    Console.WriteLine();
}
if (alikeCases > 0)
{
    Console.WriteLine($"In {alikeCases} damaged copies the other picture mixed in was of much the same scene, which nothing here can tell apart. What went wrong in those ({limits.Count}):");
    foreach (string limit in limits) Console.WriteLine("  " + limit);
    Console.WriteLine();
}
if (failures.Count == 0)
{
    Console.WriteLine("Nothing that must never happen did.");
    return 0;
}
Console.WriteLine($"{failures.Count} FAILURE(S):");
foreach (string failure in failures) Console.WriteLine("  " + failure);
return 1;

// The camera's preview of the picture, chosen as the app chooses it.
static JpegPicture? Guide(byte[] data, JpegPicture picture) =>
    JpegInspector.FindEmbedded(data, picture).FirstOrDefault(p => p.Complete && p.Ended && p.Pixels < picture.Pixels && Math.Min(p.Width, p.Height) >= 96);

// A picture as 32 x 24 levels of grey, and how alike two of those are (1 the same, 0 unrelated).
static float[] Tiny(SKBitmap picture)
{
    using var small = picture.Resize(new SKImageInfo(32, 24, SKColorType.Gray8), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
    return [.. small.GetPixelSpan().ToArray().Select(v => (float)v)];
}

static double Alike(float[] a, float[] b)
{
    double ma = a.Average(), mb = b.Average(), sab = 0, saa = 0, sbb = 0;
    for (int i = 0; i < a.Length; i++)
    {
        sab += (a[i] - ma) * (b[i] - mb); saa += (a[i] - ma) * (a[i] - ma); sbb += (b[i] - mb) * (b[i] - mb);
    }
    return saa > 0 && sbb > 0 ? sab / Math.Sqrt(saa * sbb) : 1;
}

static string Short(string text, int length) => text.Length <= length ? text : text[..length];

static string Median(IEnumerable<Result> group, Func<Result, Region> region)
{
    var values = group.Select(region).Where(r => r.Pixels > 0).Select(r => r.Close).Order().ToList();
    return values.Count == 0 ? "" : values[values.Count / 2].ToString("P1");
}

// How close the rebuilt picture is to the original, separately for the part that was sound,
// the parts put back after a gap, and the parts filled in.
static void Compare(SKBitmap before, SKBitmap after, JpegRebuildPlan plan, Result result)
{
    int units = plan.TotalUnits;
    var kind = new byte[units]; // 0 filled in, 1 sound, 2 recovered
    foreach (var part in plan.Parts)
    {
        Array.Fill(kind, (byte)(part.Recovered ? 2 : 1), part.FirstUnit, Math.Min(part.Count, units - part.FirstUnit));
    }
    var pixels = new long[3];
    var close = new long[3];
    var a = before.GetPixelSpan();
    var b = after.GetPixelSpan();
    int width = before.Width, height = before.Height, bpp = before.BytesPerPixel, stride = before.RowBytes;
    for (int y = 0; y < height; y++)
    {
        int row = y / plan.UnitHeight * plan.UnitsAcross;
        for (int x = 0; x < width; x++)
        {
            int unit = row + x / plan.UnitWidth;
            if (unit >= units) continue;
            int at = y * stride + x * bpp;
            int difference = Math.Max(Math.Abs(a[at] - b[at]), Math.Max(Math.Abs(a[at + 1] - b[at + 1]), Math.Abs(a[at + 2] - b[at + 2])));
            pixels[kind[unit]]++;
            if (difference <= 4) close[kind[unit]]++;
        }
    }
    result.Filled = new Region(pixels[0], close[0]);
    result.Sound = new Region(pixels[1], close[1]);
    result.Recovered = new Region(pixels[2], close[2]);
    result.Whole = new Region(pixels.Sum(), close.Sum());
}

enum Placing { Exact, Approximate, LeftOut, Wrong, NotOnAUnit }

readonly record struct Region(long Pixels, long CloseCount)
{
    public double Close => Pixels > 0 ? (double)CloseCount / Pixels : 0;
}

sealed class Result(string camera, Scenario scenario, string preview)
{
    public string Camera => camera;
    public Scenario Scenario => scenario;
    public string Preview => preview;
    public List<Placing> Placings { get; } = [];
    /// <summary>For each stretch placed approximately, how many rows of units it is out.</summary>
    public List<double> RowsOut { get; } = [];
    public Region Sound, Recovered, Filled, Whole;
}
