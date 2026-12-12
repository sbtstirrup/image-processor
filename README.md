# Image Processor

A Windows Forms (.NET 10) desktop app for tidying up a photo library.

## Current features

- Scan a folder (recursively) for images on a background thread, with progress and cancel
- Preview the selected image, decoded via SkiaSharp with EXIF orientation applied
- Find duplicates (Analyse > Find Duplicates, Ctrl+D): exact copies by SHA-256, near-duplicates by
  perceptual hash (dHash, distance <= 8). Results are shown as groups in the list, with a
  "Show only duplicates" filter. The best copy in each group is highlighted and listed first,
  ranked by pixel count, then sharpness (variance of Laplacian), then file size.
- Find blurry images (Analyse > Find Blurry Images, Ctrl+B): variance of the Laplacian on a 512 px
  grayscale decode. Images below the threshold (default 100, adjustable via Analyse > Blur Threshold,
  saved to `%LocalAppData%\ImageProcessor\settings.json`) are flagged and tinted red. The score is
  content-dependent, so flat subjects such as plain walls can score low while being sharp.
- Find screenshots (Analyse > Find Screenshots, Ctrl+Shift+S): combines pixel flatness (fraction
  of identical neighbouring pixels, which camera noise keeps near zero), hard-edge density (crisp
  text and UI chrome), the absence of camera EXIF, and common screen dimensions. Flagged files are
  tinted blue. Filtered app selfies (e.g. Snapchat saves) are not flagged; photos with blown-out
  flat backgrounds are excluded by the hard-edge requirement.
- Find unreadable images (Analyse > Find Unreadable Images, Ctrl+U): tries to decode every file
  the way the preview does and flags the ones that fail, with a reason (HEIC or TIFF not supported,
  empty, truncated, corrupt, not an image). Flagged rows are greyed. Selecting an unreadable file
  also shows the reason in the status bar.
- "Show only flagged" hides files with no issue once an analysis has run.
- Delete key (or File > Move to Recycle Bin) sends the selected image to the Recycle Bin, updates
  any duplicate/blur results (a group left with one member is dissolved, the best copy is re-picked)
  and selects the next image, so you can step through flagged files quickly.
- The window opens maximised with the preview taking the right third.

## Planned features

- Identify screenshots so they can be removed

## Building

```
dotnet build
dotnet run --project src/ImageProcessor
```

Pass a folder path as the first argument to open it on startup:

```
dotnet run --project src/ImageProcessor -- "C:\Photos"
```

## Layout

- `src/ImageProcessor/Program.cs` - application entry point
- `src/ImageProcessor/MainForm.cs` - main window logic (folder scan, preview)
- `src/ImageProcessor/MainForm.Designer.cs` - main window layout
- `src/ImageProcessor/Scanning/FolderScanner.cs` - background recursive file enumeration, reported in batches
- `src/ImageProcessor/Imaging/ImageDecoder.cs` - SkiaSharp decoding (downscaled, orientation-corrected) and GDI+ conversion
- `src/ImageProcessor/Analysis/PerceptualHash.cs` - 64-bit dHash and Hamming distance
- `src/ImageProcessor/Analysis/ImageQuality.cs` - resolution + sharpness + size ranking used to pick the best copy
- `src/ImageProcessor/Analysis/DuplicateFinder.cs` - parallel hashing, union-find grouping, quality ranking, `DuplicateReport` model
- `src/ImageProcessor/Analysis/BlurDetector.cs` - per-file sharpness scores, `BlurReport` model
- `src/ImageProcessor/Analysis/ScreenshotDetector.cs` - flatness/hard-edge/EXIF/dimension features and the screenshot rule
- `src/ImageProcessor/Analysis/ReadabilityChecker.cs` - decode probe with failure reasons, `ReadabilityReport` model
- `src/ImageProcessor/Imaging/ExifReader.cs` - minimal JPEG EXIF reader (make, model, software, exposure, date)
- `src/ImageProcessor/AppSettings.cs` - persisted settings (blur threshold)
- `src/ImageProcessor/BlurThresholdDialog.cs` - dialog for adjusting the blur threshold

## Dependencies

- [SkiaSharp](https://github.com/mono/SkiaSharp) (MIT) for image decoding and pixel access. Decodes JPEG, PNG, GIF, BMP and WebP; TIFF and HEIC files are listed but cannot be previewed or analysed yet.
