using System.Runtime.InteropServices.WindowsRuntime;
using SkiaSharp;
using Windows.Graphics.Imaging;
using Windows.Media.FaceAnalysis;

namespace ImageProcessor.Imaging;

/// <summary>
/// Finds the faces in a picture with the detector built into Windows
/// (<see cref="FaceDetector"/>), so nothing is bundled. It finds faces turned towards the
/// camera; one in profile, very small or half hidden is often missed.
/// </summary>
public static class FaceFinder
{
    /// <summary>One detector per thread: nothing says a detector may be used from two at once.</summary>
    private static readonly ThreadLocal<FaceDetector?> Detector = new(Create);

    /// <summary>False where Windows has no face detector, or it cannot be started.</summary>
    public static bool Available => Detector.Value is not null;

    private static FaceDetector? Create()
    {
        try
        {
            return FaceDetector.IsSupported && FaceDetector.IsBitmapPixelFormatSupported(BitmapPixelFormat.Gray8)
                ? Task.Run(async () => await FaceDetector.CreateAsync()).GetAwaiter().GetResult()
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The faces in <paramref name="bitmap"/>, as rectangles in its pixels, or null if they
    /// could not be looked for.
    /// </summary>
    public static IReadOnlyList<SKRectI>? Find(SKBitmap bitmap)
    {
        if (Detector.Value is not { } detector)
        {
            return null;
        }
        try
        {
            var gray = GrayImage.FromBitmap(bitmap);
            var bytes = new byte[gray.Pixels.Length];
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] = (byte)Math.Clamp(gray.Pixels[i] + 0.5f, 0, 255);
            }
            using var software = SoftwareBitmap.CreateCopyFromBuffer(bytes.AsBuffer(), BitmapPixelFormat.Gray8, gray.Width, gray.Height);
            var faces = Task.Run(async () => await detector.DetectFacesAsync(software)).GetAwaiter().GetResult();
            return faces.Select(f => SKRectI.Create((int)f.FaceBox.X, (int)f.FaceBox.Y, (int)f.FaceBox.Width, (int)f.FaceBox.Height)).ToList();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
