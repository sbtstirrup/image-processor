using System.Text.Json;
using ImageProcessor.Analysis;

namespace ImageProcessor;

/// <summary>User-adjustable settings, persisted as JSON under %LocalAppData%\ImageProcessor.</summary>
public sealed class AppSettings
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ImageProcessor", "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>
    /// Images whose sharpest part is blurred by this much or more are flagged as blurry (see
    /// <see cref="Focus.Spread"/>). The setting it replaces, a limit on the sharpness of the
    /// whole frame, was on another scale and is not carried over.
    /// </summary>
    public double BlurLimit { get; set; } = BlurDetector.DefaultLimit;

    /// <summary>Root folder that the moves to the upload folder sort files into, by year and month.</summary>
    public string UploadFolder { get; set; } = @"C:\Photos_Ready_To_Upload";

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions) ?? new AppSettings();
            }
        }
        catch (Exception)
        {
            // Corrupt or unreadable settings: fall back to defaults rather than failing to start.
        }
        return new AppSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
    }
}
