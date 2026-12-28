# Image Processor

A Windows Forms (.NET 10, Windows 10 SDK 19041 or later) desktop app for tidying up a photo library.

## Current features

- Scan a folder (recursively) for images and videos on a background thread, with progress and cancel
- Nikon raw files (`.nef`) are scanned and checked like any other picture. For thumbnails and
  every analysis the app reads the full-size JPEG the camera stores inside the raw file, which
  takes about 30 ms where developing the raw data takes over a second. The raw data itself is
  developed for the readability check and for the full-resolution compare view, which need
  Windows' Raw Image Extension (from the Microsoft Store).
- Every analysis below runs automatically once the scan finishes, cheapest first (Live Photo clips,
  duplicates, similar shots, cropped copies, blur, screenshots, readability, capture dates), with a
  "Step n of 8" progress line and a one-line
  summary at the end. Cancel stops the sequence. Analyse > Run All Analyses (F5) repeats it; the
  individual menu items still re-run one analysis on its own.
- Preview the selected image, decoded via SkiaSharp with EXIF orientation applied
- Preview the selected video as its middle frame with a caption showing duration, size and frame
  rate. Frames come from Windows Media Foundation through the WinRT media editing API, so the
  codecs installed on the machine are used (H.264 built in, HEVC via the Windows extension) and
  nothing extra is bundled. Videos take part in the duplicate check (exact and re-encoded copies), the
  unreadable check and Live Photo detection; blur and screenshot detection are image-only.
- Find duplicates (Analyse > Find Duplicates, Ctrl+D): exact copies by SHA-256; near-duplicates
  by two independent perceptual hashes that must both agree (dHash within 8 bits and a DCT pHash
  within 10), computed for every rotation and mirror image so a flipped selfie or a copy saved
  rotated still matches and is labelled as such ("Similar (mirrored)"). Two files that both carry
  a capture time are never paired when those times differ, down to the sub-second where the
  camera records it: burst shots of a still scene hash alike but are not copies. Results are
  shown as groups in the list. The best copy in each group is highlighted and listed first,
  ranked by camera metadata intact, then pixel count, then an original-looking name (IMG_1234
  beats "IMG_1234 (1)", "Copy of" and "-edited"), then sharpness, then file size. The Quality
  column says why a copy lost and how far it differs from the best.
- Find similar shots (Analyse > Find Similar Shots, Ctrl+Shift+D): photos taken within 30 s of
  each other whose hashes are within 20 bits, i.e. bursts and retakes of the same scene. A
  retake where the camera moved or zoomed is a different enough picture to be left alone. The
  sharpest of each group is highlighted; the rest are tinted purple and left for you to judge,
  so no bulk action removes them. Right-click "Keep this" works on these groups too. Duplicate
  copies are left out so a group never repeats what the duplicate check found. Two cases where
  the capture time cannot vouch for a pair also need the two pictures to show the same
  recognisable spots in the same arrangement (the corner fingerprints of the cropped-copy
  check, at least 10 of them):
  - pictures with no capture time, which are compared with the others in their folder;
  - pictures from a moment that more than 100 pictures claim to share within 30 s. Those
    times were stamped in bulk by some tool, not by a camera, and the hash alone would chain
    unrelated pictures together (1,281 recovered files in one group, in the test library).
- Find cropped copies (Analyse > Find Cropped Copies, Ctrl+Shift+C): pictures that are a part of
  another picture, whether or not the crop was resized or re-saved afterwards. A hash of the
  whole picture does not survive a crop, so this works from recognisable spots: corners found
  in each picture at several sizes, each with a 128-bit fingerprint of its surroundings. Two
  pictures are a pair when enough spots of one turn up in the other in the same arrangement,
  the area that arrangement marks out lies inside the other picture and covers at most 95% of
  it, and the two then agree pixel for pixel over that area. If both record a capture time
  the times must be the same, so a retake from closer in is not taken for a crop; without that
  check the pixels must agree more closely. Pictures with the same pixel size are never paired.
  The wider picture is treated as the original and highlighted, and its crops are flagged for
  you to judge: the crop may be the framing you wanted, so no bulk action removes either. On
  test crops cut from real photos and hidden among the library's 17,000 pictures, 84 of the 85
  keeping 60% or more of each side were found, about 9 in 10 at 45%, and few below that. The
  first run decodes every picture (about 90 s for 17,000); the spots are then kept in
  `%LocalAppData%\ImageProcessor\crop-features.bin` and later runs take about 10 s.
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
  the way the preview does and flags the ones that fail, with a reason (HEIC with no Windows codec,
  empty, truncated, corrupt, not an image; for videos, not a recognised container, sound with no
  picture, or a codec Media Foundation cannot decode). Flagged rows are greyed. Selecting an
  unreadable file also shows the reason in the status bar. A video has one frame, from its
  middle, decoded directly by a Media Foundation source reader. An image that the duplicate or
  blur check has already decoded completely is not decoded again, so in Run All this step only
  has the videos and the damaged images left to look at.
- Find hidden damage (Analyse > Find Hidden Damage (Thorough), Ctrl+Shift+H): a decoder asked for
  a picture whose file runs on into blank space or part of some other file draws that as a grey
  band or coloured noise and reports success, so the unreadable check passes it. This check reads
  the data of every JPEG the way the format defines it, without decoding to pixels, and flags
  the ones that break its rules part-way down: a code that is not in the picture's own tables, a
  block of more than 64 values, a marker in the middle of a block, a restart marker out of place,
  or a 512-byte sector of zeros that the picture does not read through to its end. What it finds
  joins the unreadable files, in the list and in the Unreadable tab. It reads every file whole, so
  it is not part of Run All: a few minutes for 27,500 pictures (48 GB) the first time, and
  remembered per file after that. On that library it found 78 damaged pictures, all of them files
  a recovery tool had brought back, where the unreadable check had found one; none of the other
  27,500 was flagged. Pictures stored in passes (progressive) are not checked.
- Restore damaged pictures (File > Restore Damaged Pictures, Ctrl+R): works out what is wrong with
  each unreadable picture and what can be got back, and shows that in a dialog with a preview of
  each restored copy; tick the ones to restore (Select all and Select none tick or untick
  the lot, as does Ctrl+A). Real picture data is copied as stored, never
  decoded and compressed again. Only the whole-frame copy fills in what is missing, and only
  from the small preview the camera stored in the same file.
  - A file that stops early, or runs on into blank or foreign data, keeps the rows of the picture
    above the fault, at full size. The picture data is copied, not decoded and compressed again,
    so nothing is lost in the saving, and the camera's metadata stays with it. Files from a
    recovery tool go wrong on a disk-cluster boundary and the format's rules break a little
    after that, so the sound part is taken to end at the 4 KB boundary before the fault.
  - A picture stored in passes is ended where its data goes wrong, which leaves the whole frame
    with the detail of the passes that survived.
  - The preview the camera stored in the metadata (160 x 120 to 640 x 480) sits at the start of
    the file and is usually intact: a small copy of the whole scene, with the capture date copied
    in. It is offered first when less than half of the real picture is sound, and as the other
    choice otherwise.
  - The whole frame (`name_rebuilt.jpg`): the sound part, then every later stretch of real
    picture data put back where it belongs, and the rest filled in from the camera's preview,
    enlarged, so blurred. A blank gap in the middle of a file does not end the picture: the data
    after it cannot be read from the gap's edge (each code's meaning depends on where the last
    one ended), but readings begun at different bits fall into step with the real one within a
    few blocks, and from there it is sound. Where it belongs is known outright when it runs to
    the picture's end mark; otherwise it is slid over the preview to the place it fits, and
    left out if no place stands out. Its brightness and colour, stored as differences from
    blocks that are gone, are set from the preview too; pictures with restart markers store
    them afresh at each marker and come back exact. A recovered file can also run on into part
    of another picture from the same camera, which reads just as well: data that looks nothing
    like the preview where it would go is left out. On 18 recovered files with real gaps this
    put back 8% to 83% of the frame. Checked against the truth (60 sound photos from five
    cameras, each damaged three ways): of 240 stretches after a gap, 206 went back exactly, 14
    went back up to five rows of blocks out, all with a 160 x 120 preview, which cannot tell
    one row from the next (the choice then says the position is approximate), and 20 were left
    out. It is the first choice whenever it can be made.
  - A file whose start is blank has lost the tables its data is read with; nothing is offered.
  Every copy is decoded completely before it is written, and is not written if that fails. Copies
  go beside the damaged files as `name_restored.jpg`, `name_rebuilt.jpg` or `name_preview.jpg` and are added to the
  list; the damaged files are left as they were unless you tick the box to move each to the
  Recycle Bin once its copy is written.
- Find Live Photo clips (Analyse > Find Live Photo Clips, Ctrl+L): videos of 5 s or less that sit
  next to a still image with the same base name are flagged as that photo's Live Photo clip, tinted
  amber. Pairing also goes by Apple's content identifier, which an iPhone writes into both the
  clip's movie header and the still's EXIF MakerNote: a clip is matched to the JPEG or HEIC
  carrying the same identifier anywhere under the folder, whatever either file is now called
  (the Live Photo Clips tab then shows the photo's path beside the clip), and a same-name photo
  carrying a different identifier is not treated as the clip's still. A same-name photo with no
  identifier (edited, or stripped of metadata) is still paired on its name.
  A short clip with no photo is an orphan of one of two kinds. If its movie header carries
  the metadata Apple writes only into a Live Photo's clip (the content identifier and still-image
  time), it is a confirmed Live Photo clip whose photo is gone, whatever its name or folder.
  Without that metadata it is reported as a clip that may be an ordinary video, and only when
  the folder points that way: a Google Takeout export (recognised by its JSON sidecars) where the
  clip has no sidecar of its own, or a folder where most short camera-named clips are paired.
  Re-encoding (by a messaging app, say) strips the metadata, so its absence is not proof. File >
  Move Live Photo Clips to Recycle Bin removes every clip whose photo is still present, after
  confirmation.
- Check capture dates (Analyse > Find Date Problems, also part of Run All): reads each file's
  date the way the move to the upload folder will, and flags the ones it cannot file with
  confidence, in four kinds: no date at all (would go to "Undated"); no date of its own but
  datable from neighbouring camera numbers; an implausible date (before 1995, the sign of a
  camera clock never set, or in the future); and a file already in a Year\Month folder for a
  different month than it was taken. A Live Photo clip takes its photo's date. The Date Problems
  tab shows them by kind, and the move dialog counts them among the files still flagged.
- Duplicate videos are found beyond exact copies: two videos are grouped when their lengths
  agree (within half a second, or 2% for long ones) and the frames at 20%, 50% and 80% of the
  way through look the same, so a copy that was resized, re-encoded or sent through a messaging
  app is matched to its original. Blank frames are ignored, and at least two frames with
  something in them must agree. The larger frame size ranks as the best copy. Two Live Photo
  clips that carry different content identifiers are never matched, however alike they look.
- Screenshots tab: every file flagged as a screenshot shown as a thumbnail up to 300 x 500 px, loaded in the
  background the first time the tab is opened. Select several with Ctrl or Shift click (Ctrl+A
  for all) and press Delete to move them to the Recycle Bin; one file goes straight away, several
  ask first. Double-click a thumbnail to open it in the Files tab at full size.
- Blurry tab: the same thumbnail view for every image below the blur threshold, in a 400 x 400 px
  box, blurriest first, with the sharpness score under each. It follows the threshold, so
  changing it under Analyse > Blur Threshold adds or removes thumbnails.
- Duplicates tab: the same thumbnail view with one section per duplicate group. The best copy
  comes first with a green frame; each label says how the file relates to it (exact duplicate,
  similar, mirrored) and gives its relative path. Duplicate videos show their middle frame. F10,
  F11, F12 and Shift+Delete work on the selected thumbnail's group.
- Similar Shots tab: the same thumbnail view with one section per similar-shot group, so a burst
  can be compared side by side. The sharpest of each group comes first with a green frame. With
  one thumbnail selected, F10 keeps only that one of its group, F12 keeps the whole group and
  Shift+Delete removes the whole group, as in the Files tab.
- Cropped Copies tab: one section per original, which comes first with a green frame, followed
  by its crops from the widest to the tightest; each crop's label says how much of the original
  it shows. F9, F10, F11, F12 and Shift+Delete work on the selected thumbnail's group here too.
- Live Photo Clips tab: the same thumbnail view for every Live Photo clip whose photo is still
  present, shown as its middle frame with the duration. The photos themselves are not listed, so
  nothing here removes one.
- Orphaned Clips tab: the same view for short clips with no photo, in two sections: Live Photo
  clips confirmed by their metadata, and clips that may be ordinary videos and want a look before
  they go.
- In the Duplicates, Similar Shots and Cropped Copies tabs, Ctrl+Shift+A (File > Select All But
  Best of Each Group) selects every thumbnail except the green-framed best copy, sharpest shot
  or original of each group, so Delete clears the rest in one go after the usual confirmation.
- Compare view (F9, or File > Compare Group Side by Side): opens the selected file's duplicate,
  similar-shot or cropped-copy group as full-resolution pictures side by side, up to eight. Zooming (wheel,
  +/-) and panning (drag) move every picture to the same part of the frame, so the same detail
  can be checked across shots; double-click or 1 shows actual pixels, 0 fits. Left/Right picks a
  picture, Delete marks it for the Recycle Bin and Enter moves the marked ones; F10 keeps only
  the picked one, F12 keeps all, Shift+Delete removes all, Esc cancels. Nothing is moved until
  the view closes.
- Largest Files tab: the 100 biggest files in the folder, images and videos together, largest
  first with the size under each. It needs no analysis, so it fills as soon as the folder is
  scanned, and Delete works as in the other tabs.
- Unreadable tab: the same thumbnail view for every file the readability check flagged, in one
  section per reason (empty file, decode failed and so on). Most show "No preview" in a smaller
  240 x 240 px box; any the preview decoder can still open show a picture.
- Analysis results are remembered between sessions. Each file's measurements (hashes, capture
  time, sharpness, screenshot signals, readability, clip duration) are stored in
  `%LocalAppData%\ImageProcessor\analysis-cache.json.gz` and reused while the file's path, size
  and modified time are unchanged, so re-running an analysis on a folder seen before only
  measures new or changed files. Grouping is redone each run from the stored measurements. Files
  moved to the upload folder keep their measurements; files that have gone are dropped the next
  time their folder is opened. Analyse > Clear Stored Analysis Results starts afresh, and also
  removes the cropped-copy check's own file.
- "Show only flagged" hides files with no issue once an analysis has run.
- Bulk removal from the File menu, each after a confirmation showing count and size: Move Duplicate
  Copies (every non-best member of every group), Move Live Photo Clips (clips whose photo is still
  present), Move Orphaned Live Photo Clips (only those confirmed by their metadata; the
  may-be-videos are left for the Orphaned Clips tab), Move HEIC Files That Have a JPEG (a HEIC
  with a JPEG of the same name beside it or, once Find Duplicates has run, a JPEG in its
  duplicate group; HEICs with no JPEG are left alone), Move All HEIC Files (every `.heic` and
  `.heif` file, with a warning of how many have no JPEG). Right-click a file in a duplicate or similar-shot
  group for "Keep this, move the others", which overrides the automatic choice. F10 (or File >
  Keep This, Move Rest of Group to Recycle Bin) does the same from the keyboard: the others go
  to the Recycle Bin straight away, with no confirmation, and the next file in the list is
  selected.
- F11 (or File > Keep This One, Leave Rest in Group, also on the right-click menu) keeps the
  selected file and takes it out of its group: it is no longer flagged, nothing is moved, and
  the rest of the group stays as it was, so you can pick out the shots worth keeping one at a
  time and then deal with what is left. A group left with a single member is dissolved. Like
  F12, the decision lasts until the folder is rescanned or the analysis is run again.
- F12 (or File > Keep All in Group, also on the right-click menu) keeps every member of the
  selected file's duplicate or similar-shot group: the group is dissolved so its files are no
  longer flagged, nothing is moved, and the next file in the list is selected. The decision
  lasts until the folder is rescanned or the analysis is run again.
- Shift+Delete (or File > Move Whole Group to Recycle Bin, also on the right-click menu) removes
  every member of the selected file's duplicate or similar-shot group, best copy included, for
  when none of them is worth keeping. They go to the Recycle Bin straight away, with no
  confirmation, and the next file in the list is selected.
- The summary after the automatic run states the potential savings: the total size of everything
  flagged, broken down by category, each file counted once. After a bulk removal the remaining
  potential savings are shown.
- Click a column header to sort (size and date sort largest or newest first; click again to flip).
- File > Move Remaining Files to Upload Folder (Ctrl+Shift+U) moves everything still listed into
  `<upload folder>\YYYY\MM\` using the capture date (EXIF DateTimeOriginal, then a Takeout JSON
  sidecar, then the Windows DateTaken or DateEncoded property; file timestamps are never used).
  Live Photo clips take their photo's date. A file with no date of its own but a camera-style
  name (IMG_3864) is placed by its nearest dated neighbour in the same number sequence, within 50
  numbers; this covers app saves such as Snapchat that strip EXIF. Anything still undated goes to
  `Undated`. Takeout JSON sidecars move along with their file. A dialog
  shows the per-year breakdown, warns if flagged files are still listed, and lets you change the
  destination (default `C:\Photos_Ready_To_Upload`, remembered in settings). Name clashes get a
  numeric suffix; files already in place are skipped.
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
- `src/ImageProcessor/CompareForm.cs` - side-by-side compare view for a group, with zoom and pan shared across the pictures
- `src/ImageProcessor/Imaging/WicDecoder.cs` - Windows Imaging Component fallback decoder for HEIC/HEIF, TIFF and camera raw
- `src/ImageProcessor/Imaging/RawPreview.cs` - finds the JPEG stored inside a Nikon raw file
- `src/ImageProcessor/ThumbnailGallery.cs` - owner-drawn, multi-select thumbnail grid used by the Screenshots and Blurry tabs
- `src/ImageProcessor/Scanning/FolderScanner.cs` - background recursive file enumeration, reported in batches
- `src/ImageProcessor/Imaging/ImageDecoder.cs` - SkiaSharp decoding (downscaled, orientation-corrected) and GDI+ conversion
- `src/ImageProcessor/Analysis/AnalysisCache.cs` - per-file measurement cache on disk, keyed by path, size and modified time
- `src/ImageProcessor/Analysis/PerceptualHash.cs` - 64-bit dHash and Hamming distance
- `src/ImageProcessor/Analysis/ImageSignature.cs` - dHash + DCT pHash under all eight rotations/mirrors, and their comparison
- `src/ImageProcessor/Analysis/VideoSignature.cs` - a video's length and the perceptual hashes of three of its frames, for near-duplicate matching
- `src/ImageProcessor/Analysis/ImageQuality.cs` - EXIF, resolution, name, sharpness and size ranking used to pick the best copy
- `src/ImageProcessor/Analysis/DuplicateFinder.cs` - parallel hashing, capture-time veto, union-find grouping, quality ranking, `DuplicateReport` model
- `src/ImageProcessor/Analysis/SimilarShotFinder.cs` - burst/retake grouping by capture time and hash distance, with shared spots where the time cannot be trusted, `SimilarShotReport` model
- `src/ImageProcessor/Analysis/CroppedCopyFinder.cs` - cropped-copy search across the library and its checks, `CroppedCopyReport` model
- `src/ImageProcessor/Analysis/CropFeatures.cs` - corner spots with 128-bit fingerprints, found at several sizes of a picture
- `src/ImageProcessor/Analysis/CropMatcher.cs` - where one picture sits inside another, from their spots, and how well the pixels agree there
- `src/ImageProcessor/Analysis/CropFeatureStore.cs` - on-disk store of every picture's spots
- `src/ImageProcessor/Imaging/GrayImage.cs` - brightness-only image with area resampling, blur and correlation
- `src/ImageProcessor/Analysis/BlurDetector.cs` - per-file sharpness scores, `BlurReport` model
- `src/ImageProcessor/Analysis/ScreenshotDetector.cs` - flatness/hard-edge/EXIF/dimension features and the screenshot rule
- `src/ImageProcessor/Analysis/ReadabilityChecker.cs` - decode probe with failure reasons, `ReadabilityReport` model
- `src/ImageProcessor/Imaging/JpegInspector.cs` - reads a JPEG's structure and data without decoding it: how many rows are sound, embedded previews, and a copy cut down to the sound rows
- `src/ImageProcessor/Imaging/JpegInspector.Rebuild.cs` - the whole frame of a damaged JPEG: finds the picture data after a gap, places it, and fills the rest from the preview
- `src/ImageProcessor/Analysis/DamageAnalyser.cs` - what is wrong with a damaged picture, the ways of restoring it, and the thorough check for hidden damage
- `src/ImageProcessor/RestoreDialog.cs` - choosing which damaged pictures to restore and how, with a preview of each
- `src/ImageProcessor/Analysis/DateChecker.cs` - capture-date check: missing, inferred, implausible and misfiled dates, `DateReport` model
- `src/ImageProcessor/Analysis/LivePhotoDetector.cs` - Live Photo companion clip matching by content identifier, name, duration and Takeout sidecars
- `src/ImageProcessor/Analysis/LivePhotoIdentifier.cs` - reads the content identifier from a clip's QuickTime metadata and a still's Apple MakerNote
- `src/ImageProcessor/Imaging/ExifReader.cs` - minimal JPEG EXIF reader (make, model, software, exposure, date, sub-second)
- `src/ImageProcessor/Imaging/VideoProbe.cs` - can-it-decode test for a video: one frame through a Media Foundation source reader
- `src/ImageProcessor/Imaging/VideoDecoder.cs` - video metadata and single-frame extraction via Windows Media Foundation
- `src/ImageProcessor/Organising/CaptureDate.cs` - capture date from EXIF, Takeout sidecar or Windows properties
- `src/ImageProcessor/Organising/PhotoOrganiser.cs` - plans and executes the Year\Month move
- `src/ImageProcessor/OrganiseDialog.cs` - destination and breakdown confirmation
- `src/ImageProcessor/AppSettings.cs` - persisted settings (blur threshold, upload folder)
- `src/ImageProcessor/BlurThresholdDialog.cs` - dialog for adjusting the blur threshold

## Dependencies

- [SkiaSharp](https://github.com/mono/SkiaSharp) (MIT) for image decoding and pixel access. Decodes JPEG, PNG, GIF, BMP and WebP.
- Windows Media Foundation (built into Windows 10/11) for video, via the `Windows.Media.Editing` WinRT API. Opens MP4, M4V, MOV, AVI, WMV and MKV subject to the codecs installed.
