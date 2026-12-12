# Image Processor

A Windows Forms (.NET 10) desktop app for tidying up a photo library.

## Planned features

- Scan a folder (recursively) for images
- Detect duplicate photos
- Detect and remove blurry images
- Identify screenshots so they can be removed

## Building

```
dotnet build
dotnet run --project src/ImageProcessor
```

## Layout

- `src/ImageProcessor/Program.cs` - application entry point
- `src/ImageProcessor/MainForm.cs` - main window logic (folder scan, preview)
- `src/ImageProcessor/MainForm.Designer.cs` - main window layout
