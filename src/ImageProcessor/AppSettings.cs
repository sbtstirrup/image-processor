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

    /// <summary>Images with a sharpness score below this are flagged as blurry.</summary>
    public double BlurThreshold { get; set; } = BlurDetector.DefaultThreshold;

    /// <summary>Root folder that "Move Remaining Files to Upload Folder" sorts files into, by year and month.</summary>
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
