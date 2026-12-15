using System.Globalization;
using System.Text.Json;
using ImageProcessor.Imaging;
using ImageProcessor.Scanning;
using Windows.Storage;

namespace ImageProcessor.Organising;

/// <summary>
/// Finds when a photo or video was taken. Tries, in order: EXIF DateTimeOriginal
/// (JPEG), a Google Takeout JSON sidecar next to the file, then the Windows
/// property system (image DateTaken, video DateEncoded). File timestamps are
/// deliberately not used: an export sets them to the export time.
/// </summary>
public enum CaptureDateSource
{
    None,
    Exif,
    Sidecar,
    WindowsProperty,
}

/// <summary>A file's capture date and where it was read from; no date and <see cref="CaptureDateSource.None"/> when nothing records one.</summary>
public sealed record ResolvedDate(DateTime? Date, CaptureDateSource Source);

public static class CaptureDate
{
    /// <summary>Google Takeout sidecar name suffixes, including the truncated variants it produces for long names.</summary>
    public static readonly string[] SidecarSuffixes = [".supplemental-metadata.json", ".supplemental-metadat.json", ".suppl.json", ".json"];

    /// <summary>Windows reports a missing date as 1601-01-01 (a zero FILETIME); anything before photography is treated as absent.</summary>
    private const int EarliestPlausibleYear = 1900;

    /// <summary>
    /// Capture time from the file itself only (EXIF with sub-second precision where the camera wrote it,
    /// else a Takeout sidecar), synchronously and cheaply. Null when neither is present.
    /// </summary>
    public static DateTime? GetFromMetadata(ImageFile file)
    {
        if (!file.IsVideo)
        {
            var exif = ExifReader.Read(file.Path);
            if (ParseExif(exif?.DateTimeOriginal) is { } taken)
            {
                if (exif?.SubSecTimeOriginal is { Length: > 0 } fraction && double.TryParse("0." + fraction.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
                {
                    taken = taken.AddMilliseconds(Math.Round(seconds * 1000));
                }
                return taken;
            }
        }
        return ReadSidecar(file.Path);
    }

    /// <summary><see cref="GetFromMetadata"/>, from the cache when the file is unchanged since it was last read.</summary>
    public static DateTime? GetFromMetadataCached(ImageFile file) =>
        Analysis.AnalysisCache.Shared.GetOrCompute(file, Analysis.AnalysisCache.CaptureTime, () => GetFromMetadata(file));

    public static async Task<DateTime?> GetAsync(ImageFile file) => (await ResolveAsync(file)).Date;

    /// <summary>The capture date from the first source that has one, and which source that was.</summary>
    public static async Task<ResolvedDate> ResolveAsync(ImageFile file)
    {
        if (!file.IsVideo)
        {
            if (ParseExif(ExifReader.Read(file.Path)?.DateTimeOriginal) is { } exif)
            {
                return new ResolvedDate(exif, CaptureDateSource.Exif);
            }
        }

        if (ReadSidecar(file.Path) is { } sidecar)
        {
            return new ResolvedDate(sidecar, CaptureDateSource.Sidecar);
        }

        return await ReadWindowsPropertyAsync(file) is { } property
            ? new ResolvedDate(property, CaptureDateSource.WindowsProperty)
            : new ResolvedDate(null, CaptureDateSource.None);
    }

    /// <summary>EXIF dates look like "2018:04:20 16:47:21".</summary>
    public static DateTime? ParseExif(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        return DateTime.TryParseExact(text.Trim(), "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var date) && date.Year > 1
            ? date
            : null;
    }

    /// <summary>Reads photoTakenTime.timestamp (Unix seconds) from a Takeout sidecar, if one exists.</summary>
    public static DateTime? ReadSidecar(string path)
    {
        foreach (var suffix in SidecarSuffixes)
        {
            var sidecar = path + suffix;
            if (!File.Exists(sidecar))
            {
                continue;
            }
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllBytes(sidecar));
                if (document.RootElement.TryGetProperty("photoTakenTime", out var taken)
                    && taken.TryGetProperty("timestamp", out var stamp)
                    && long.TryParse(stamp.GetString(), out var seconds))
                {
                    return DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime;
                }
            }
            catch (Exception)
            {
                // Malformed sidecar: fall through to the next source.
            }
        }
        return null;
    }

    private static async Task<DateTime?> ReadWindowsPropertyAsync(ImageFile file)
    {
        try
        {
            var storageFile = await StorageFile.GetFileFromPathAsync(file.Path);
            if (file.IsVideo)
            {
                var props = await storageFile.Properties.RetrievePropertiesAsync(["System.Media.DateEncoded"]);
                return props.TryGetValue("System.Media.DateEncoded", out var value) && value is DateTimeOffset encoded && encoded.Year >= EarliestPlausibleYear
                    ? encoded.LocalDateTime
                    : null;
            }

            var image = await storageFile.Properties.GetImagePropertiesAsync();
            return image.DateTaken.Year >= EarliestPlausibleYear ? image.DateTaken.LocalDateTime : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
