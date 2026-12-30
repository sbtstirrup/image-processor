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
  beats a plain name, which beats the bare number a file-recovery tool gives, which beats
  "IMG_1234 (1)", "Copy of", "-edited" and the "_rebuilt", "_restored" and "_preview" copies
  Restore Damaged Pictures writes), then sharpness, then file size. The Quality column says
  why a copy lost and how far it differs from the best.
- A closer look at every duplicate. The hashes work on a 32 x 32 grey grid, which is coarse
  enough to pass two frames of a burst taken in the same second. So each image in a group is
  also compared with the group's best copy on a 128 x 128 grid of brightness and colour, and
  its label says what that found:
  - "Exact duplicate" (the same bytes) or "Same picture, pixel for pixel" (the files differ
    only outside the picture: metadata, or padding after the end);
  - "Looks the same": the same picture saved again, smaller or more compressed. The average
    difference, the worst sixteenth-by-sixteenth block and the worst single cell must all be
    within about what JPEG quality 40 or a quarter-size copy produce, the colour must agree,
    and the shape must be the same. A dim or flat picture is held to proportionally tighter
    limits, down to a quarter, because two frames of a nearly black scene differ by very
    little in absolute terms. A copy at another size is compared after a slight softening,
    which takes out what the resizing put in;
  - "Same camera file, damaged or repaired": the two JPEGs start with the same 64 KB of
    compressed picture data, which two exposures never do, but do not show the same thing
    all over;
  - "Similar" for everything else: a crop, an edit, another frame, a raw file beside its
    JPEG (a raw file is only ever seen through its preview). These want a person's eye.
  Measured on 160 photographs: of 960 copies made from them 819 were recognised (118 of the
  141 that were not are of dim or flat pictures), and of 2,240 edits (4% brighter, 6% warmer,
  grey, 2 to 3% cropped, a caption, a small patch) none passed. Across the whole 30,000-file
  library, 1,714 pairs of photographs taken up to ten seconds apart that the hashes would
  pair were all told apart. A retouch smaller than about 1% of the width can slip through.
- Matching pairs: a duplicate group of exactly two files whose lesser one can go without
  anybody looking. That is so when the second file is the same bytes or pixels as the
  first; when it looks the same, is no larger in pixels and is not the only one of the two
  carrying the camera's metadata; or when it shares the first one's picture data, is named
  as a repair ("_rebuilt", "_restored", "_preview") while the first is not, is no larger,
  and the first passes the thorough damage check, so that the first is the undamaged
  picture the repair approximates. Groups of three or more, and pairs that differ in any
  other way, are never matching pairs.
- Find similar shots (Analyse > Find Similar Shots, Ctrl+Shift+D): photos taken within 30 s of
  each other whose hashes are within 20 bits, i.e. bursts and retakes of the same scene. A
  retake where the camera moved or zoomed is a different enough picture to be left alone. The
  sharpest of each group is highlighted; the rest are tinted purple and left for you to judge,
  so no bulk action removes them unless the closer look below finds them the same. Right-click
  "Keep this" works on these groups too. Duplicate
  copies are left out so a group never repeats what the duplicate check found. Two cases where
  the capture time cannot vouch for a pair also need the two pictures to show the same
  recognisable spots in the same arrangement (the corner fingerprints of the cropped-copy
  check, at least 10 of them):
  - pictures with no capture time, which are compared with the others in their folder;
  - pictures from a moment that more than 100 pictures claim to share within 30 s. Those
    times were stamped in bulk by some tool, not by a camera, and the hash alone would chain
    unrelated pictures together (1,281 recovered files in one group, in the test library).
  Each shot in a group is then compared with the sharpest more closely, to say whether it shows
  anything the sharpest does not. The list and the Similar Shots tab give the answer for every
  shot: "same shot", or what keeps it from being one ("something moved", "a face changed",
  "framed differently", "lit differently", "too plain to compare", "another size or shape").
  A shot is the same when all of this holds:
  - the two are the same shape and the other has no more than a tenth more pixels;
  - laid over each other where they fit best, the frame has moved by no more than 5% of its
    width or height, and the brightness differs by no more than 8 levels of 255;
  - the frame is cut into 16 x 16 parts and each part with something in it is looked for in
    the other shot within a little over 1% of where it should be. No more than two parts (under
    1% of the picture) may show something else: enough for somebody walking past far off, not
    for a hand or a head that moved. At least an eighth of the parts must have something in
    them, so two black frames are not called the same;
  - every face Windows' face detector finds in either shot is compared again on its own, from
    a larger decode, cut into 8 x 8 parts. This is what sees a blink or a changed mouth, which
    is far too small to show in the whole frame. And where a face was found, no part of the
    frame at all may show something else, because the detector misses faces that are turned,
    tilted or half hidden, and one it misses in both shots is only seen by the frame.
  A group in which every other shot is the same as the sharpest is a matching group, and the
  only kind a bulk command acts on (see the Matching Shots tab). The check is strict on
  purpose, since what it passes can go unseen. In three years of the test library (8,074
  files, 442 groups of similar shots) it found 47 matching groups, about one in ten: most
  bursts of people really are different moments. Made from 200 photographs, none of 1,034
  changed takes passed (the frame moved by a tenth, zoomed, mirrored, much brighter, something
  a fifth of the width put in, a face covered across the eyes), and 975 of 1,080 unchanged
  retakes did (saved again, moved by up to 3%, a touch brighter or softer). What it cannot
  see: a change of expression on a face the detector did not find in either shot, and anything
  smaller than about 1% of a picture with no face in it. Of the faces looked at by eye in the
  test library, the twelve that had blinked or changed expression were all refused, and four in ten
  of those holding the same expression were refused with them. The check added 12 s to a year
  of 2,671 files with 377 shots to compare, and its answers are stored with
  the other measurements. If Windows offers no face detector, nothing is called the same.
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
- Find blurry images (Analyse > Find Blurry Images, Ctrl+B): flags the pictures that are blurred
  all over, and only those. A portrait with its background thrown out of focus is not blurry,
  and nor is a sharp picture of something plain; a picture is blurry when even its sharpest
  part is.
  - Each picture is reduced to 1024 px. At every point on an edge the check measures the
    distance over which the brightness climbs from a tenth of the step across the edge to
    nine tenths: a little over 2 px in focus, 2.5 times the sigma of a blur, most of the
    length of a smear, and the same whatever the contrast.
  - The frame is cut into overlapping 64 px squares. A square is as sharp as the crisper
    quarter of its edges (the stronger edges counting for more), in the worst of the
    directions an edge can be crossed in: camera shake smears along one line and leaves the
    edges that run along it crisp. A square needs edges in three of the four directions to
    be judged, and a faint edge beside strong ones is not counted, because a smear leaves
    faint bands with crisp ends.
  - The picture's blur is that of its third-sharpest square, so a small subject in focus is
    enough and one odd square is not. Squares in the corners are left out: that is where a
    camera prints the date, in crisp figures, over however blurred a picture.
  - A square can lack the very direction a shake smeared, so each direction is also looked
    at over the whole picture: one that shows in a tenth of the squares or more and is crisp
    in none of them makes the picture blurry. (Asking every square for all four directions
    instead calls sharp pictures of straight-edged things blurred: a box, a plank, a boat on
    the sea. Their few squares with something in every direction have a soft shadow or a
    rounded corner in one of them.)
  - A picture with too little in it to judge (a black frame, an empty sky, a snowfield) is
    not called blurry; the status line says how many there were. The exception is a picture
    with plenty of light and shade and still no edge anywhere, which has been blurred away.
  - Pictures with a blur at or over the threshold are flagged and tinted red. The threshold
    is 5 to begin with: edges twice as wide as focus gives. Analyse > Blur Threshold changes
    it (about 4 is slightly soft, 8 badly blurred) and saves it to
    `%LocalAppData%\ImageProcessor\settings.json`.
  Measured on 191 photographs in focus, with copies of each altered in memory: with the
  background blurred and a subject a fifth, a twelfth or a thirtieth of the frame left
  sharp, none of 515 was called blurry; blurred all over by half of one per cent of the
  longer side or more, with or without a date printed in the corner, all 570 that could be
  judged were. A straight shake of 2.5% of the longer side was caught 562 times in 573 and one
  of 1.2% 468 times; one of 0.6% is left alone as slightly soft. On the 32,000-picture
  library the check flags 881 pictures. The whole-frame score it replaces flagged 2,427,
  of which 1,783 are no longer flagged (backgrounds out of focus, plain subjects, dark
  frames), and missed 237 that are flagged now (shaken pictures with enough grain or
  texture to score well). What it cannot tell is a subject that is soft by nature: cloud,
  mist or smooth water filling the frame reads as blur.
  The whole-frame score, the variance of the Laplacian on a 512 px decode, is still taken
  and shown as "sharpness". It depends on what the picture is of, so it only ranks versions
  of the same picture: the copies in a duplicate group, the frames of a burst.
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
  it is not part of Run All, and is remembered per file after the first time. On a library of
  27,658 JPEGs (48 GB) it found 78 damaged pictures this way, all of them files a recovery tool
  had brought back, where the unreadable check had found one. Pictures stored in passes
  (progressive) are not checked.
  A recovered file can also hold part of another picture from the same camera, which breaks no
  rule at all: it reads soundly and shows as a band of the wrong picture. So a picture that reads
  soundly is also compared, in bands of four rows of blocks, with the small preview the camera
  stored in the same file, and is faulted where it stops matching: straight after a band that
  matches, bands that look nothing like the preview, most of the rest of the picture like that,
  and none matching again (data from another file pushes everything after it out of place, so
  the picture does not come back). The rule is that strict to keep sound pictures from being
  faulted. On the same library it faults two, both really damaged, that every other check
  passed; a looser rule faulted 23 sound ones as well (a preview with a blank part, a date
  stamped on the picture but not its preview, fine texture that a 160 x 120 preview cannot
  show), and comparing brightness with the preview faulted 469.
- Restore damaged pictures (File > Restore Damaged Pictures, Ctrl+R): works out what is wrong with
  each unreadable picture and what can be got back, and shows that in a dialog with a preview of
  each restored copy; tick the ones to restore (Select all and Select none tick or untick
  the lot, as does Ctrl+A). Real picture data is copied as stored, never
  decoded and compressed again. Only the whole-frame copy fills in what is missing, and only
  from the small preview the camera stored in the same file. A box under the preview tints
  what is not simply the start of the file: orange where it was filled in, blue where real
  picture data was put back from after a gap. While the copies are written, a window shows each
  picture as it is done, the damaged file as a viewer draws it on the left and the restored copy
  on the right; when all are done, Previous and Next go back through them (the latest hundred),
  with the same tint.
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
    of another picture from the same camera, or of some other file, where a gap would be. The
    file is searched cluster by cluster after the fault for data that reads as this kind of
    picture, and what is found is put back only where it matches the preview: in brightness
    and in colour, more closely the shorter it is, row by row at its edges, and not across a
    jump in level, which is where two files' data join. The sound part of a damaged picture is
    held to the same test, and ends where it stops matching. What is filled in is brought to
    the level of the real rows beside it, since a preview is rarely quite as bright as its
    picture and the difference shows as a band. On 18 recovered files with real gaps this put
    back 8% to 83% of the frame. It is the first choice whenever it can be made.
    Checked against the truth with the test project (see Building): 59 sound photographs from
    five cameras, each damaged eight ways on cluster boundaries, 470 damaged copies. Of 241
    stretches of picture after a blank gap, 214 went back exactly where they belong, 16 up to
    four rows of blocks out (all with a 160 x 120 preview, or only a few rows long; the
    choice then says the position is approximate), 11 were left out, and none went back in the
    wrong place unannounced. What went back was the same as the original to within 4 levels in
    every pixel, in the typical case. With clusters of other data where the gap would be
    (random bytes, another file's start, part of another picture, another picture's end), in
    11 of 177 copies some of the other picture was taken for this one or the damage was
    missed, one stretch marked approximate went back 78 rows from its place, and where the other picture is a second shot of the same scene nothing here can
    tell them apart.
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
- Blurry tab: the same thumbnail view for every image at or over the blur threshold, in a
  400 x 400 px box, blurriest first, with the blur under each. It follows the threshold, so
  changing it under Analyse > Blur Threshold adds or removes thumbnails. In the Files tab the
  Quality column gives each picture's blur beside its sharpness.
- Duplicates tab: the same thumbnail view with one section per duplicate group. The best copy
  comes first with a green frame; each label says how the file relates to it (exact duplicate,
  looks the same, similar, mirrored) and gives its relative path. Duplicate videos show their
  middle frame. F10, F11, F12 and Shift+Delete work on the selected thumbnail's group.
- Matching Pairs tab: only the matching pairs, one section each, headed by why the pair is one.
  The file that stays has the green frame and is labelled "Keep", the other "Lesser", both
  with their size in pixels and bytes. Repaired copies come first, then the pairs that look
  the same, then the identical ones, so the pairs worth a glance are at the top. File > Move
  Lesser Copy of Each Matching Pair to Recycle Bin clears the tab in one go; F9 to F12 work
  on a selected pair as in the Duplicates tab.
- Similar Shots tab: the same thumbnail view with one section per similar-shot group, so a burst
  can be compared side by side. The sharpest of each group comes first with a green frame. With
  one thumbnail selected, F10 keeps only that one of its group, F12 keeps the whole group and
  Shift+Delete removes the whole group, as in the Files tab. Each label says what the closer
  look made of the shot, and a matching group says so in its heading.
- Matching Shots tab: only the similar-shot groups in which every other shot is the same as
  the sharpest, one section each. The sharpest has the green frame and is labelled "Keep"; the
  others are labelled "Same shot" with what was measured (how far the frame moved, how many
  faces were compared). File > Move Sharpest of Each Matching Group to Upload Folder, Rest to
  Recycle Bin deals with all of them at once: the usual move dialog shows where the sharpest
  shots will be filed and how many other shots (and how many megabytes) then go to the Recycle
  Bin, and nothing happens until Move is pressed. A group whose sharpest shot could not be
  moved is left whole, and cancelling part way leaves the remaining shots where they are. F9
  to F12 and Shift+Delete work on a selected thumbnail's group as in the Similar Shots tab:
  F11 on a lesser shot takes it out and leaves the rest matching, while keeping or removing the
  sharpest dissolves the match, since the others were only ever compared with it.
- Cropped Copies tab: one section per original, which comes first with a green frame, followed
  by its crops from the widest to the tightest; each crop's label says how much of the original
  it shows. F9, F10, F11, F12 and Shift+Delete work on the selected thumbnail's group here too.
- Live Photo Clips tab: the same thumbnail view for every Live Photo clip whose photo is still
  present, shown as its middle frame with the duration. The photos themselves are not listed, so
  nothing here removes one.
- Orphaned Clips tab: the same view for short clips with no photo, in two sections: Live Photo
  clips confirmed by their metadata, and clips that may be ordinary videos and want a look before
  they go.
- In the Duplicates, Matching Pairs, Similar Shots, Matching Shots and Cropped Copies tabs, Ctrl+Shift+A (File > Select All But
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
  time, sharpness, focus, screenshot signals, readability, clip duration) are stored in
  `%LocalAppData%\ImageProcessor\analysis-cache.json.gz` and reused while the file's path, size
  and modified time are unchanged, so re-running an analysis on a folder seen before only
  measures new or changed files. Grouping is redone each run from the stored measurements. Files
  moved to the upload folder keep their measurements; files that have gone are dropped the next
  time their folder is opened. Analyse > Clear Stored Analysis Results starts afresh, and also
  removes the cropped-copy check's own file.
- "Show only flagged" hides files with no issue once an analysis has run.
- Bulk removal from the File menu, each after a confirmation showing count and size: Move Duplicate
  Copies (every non-best member of every group; the confirmation says how many of them do not
  look the same as the copy being kept), Move Lesser Copy of Each Matching Pair (the second
  file of every matching pair and nothing else, with a count of each kind of pair), Move Live Photo Clips (clips whose photo is still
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
- F8 (or File > Move Selected Files to Upload Folder, also on the right-click menu) moves just
  the selected files there, leaving the rest listed: the rows selected in the Files tab, or the
  thumbnails selected in any other tab. Each file goes where the move of everything would put
  it: a clip selected without its photo still takes the photo's date, and a file with no date
  of its own is still placed by its neighbours in the camera's numbering, selected or not. The
  same dialog shows where the files will go and says how many of them are still flagged. When
  selected photos have Live Photo clips that are not selected, the dialog offers to take the
  clips along; left unticked, a clip stays behind, and the next Live Photo check will list it
  as orphaned. Afterwards the next file in the list is selected. One thing to know: an undated
  file left behind loses the neighbours that were moved, so if those were what dated it, a
  later move files it under `Undated`. The Date Problems tab shows which files are dated that
  way.
- The Files tab takes a selection of several rows: Ctrl or Shift click, or Ctrl+A for all. The
  preview shows the row last clicked, and the status line counts the selection. F8 and Delete
  act on all of it; the group commands (F9 to F12, Shift+Delete) need a single row.
- Delete key (or File > Move to Recycle Bin) sends the selected image to the Recycle Bin, updates
  any duplicate/blur results (a group left with one member is dissolved, the best copy is re-picked)
  and selects the next image, so you can step through flagged files quickly. With several rows
  selected it asks first, as it does for several thumbnails.
- The window opens maximised with the preview taking the right third.

## Planned features

- Identify screenshots so they can be removed

## Building

```
dotnet build
dotnet run --project src/ImageProcessor
```

The rebuilding of damaged pictures is tested against the truth by a console project. Give it
folders of sound photographs: it damages a copy of each in memory in every way it knows (the
folders are only read), rebuilds it, and compares the result with the original, unit by unit
and pixel by pixel. It exits with 1 if anything happened that must never happen: damage not
noticed, a rebuilt file that does not read, a sound part that changed, or real picture data put
back in the wrong place without saying the position is approximate.

```
dotnet run -c Release --project tests/ImageProcessor.GroundTruth -- "C:\Photos\2018" --take 60
```

`--take N` uses the first N sound photographs, `--only text` the kinds of damage whose name
contains the text, and `--save folder` keeps the rebuilt copies to look at.

With `--blur` the same project measures the blur check instead. From each photograph that is
in focus it makes, in memory, pictures with the background blurred and a subject left sharp,
pictures blurred all over by three amounts, pictures shaken along a line by three amounts at
three angles, and pictures with a date printed in the corner, and it adds frames with nothing
in them. It exits with 1 if a picture with something in focus, or nothing in it, was called
blurry, or one blurred all over by half of one per cent or more was not.

```
dotnet run -c Release --project tests/ImageProcessor.GroundTruth -- "C:\Photos\2018" --take 40 --blur
```

With `--copies` the same project measures the duplicate check's closer look instead. From each
photograph it makes copies (saved again at three qualities, half and quarter size, PNG) and
edits (brighter, warmer, grey, cropped, captioned, patched), all in memory, and it searches
all the photographs given for neighbours in time that the hashes would pair. It reports how
many copies were recognised and exits with 1 if any edit or neighbour passed as a copy.

```
dotnet run -c Release --project tests/ImageProcessor.GroundTruth -- "C:\Photos\2018" --take 40 --copies
```

With `--filing` the same project measures the move of a selection to the upload folder
instead. In a temporary folder it makes copies of the dated photographs given, numbered as a
camera numbers them, and adds files with no date of their own (one beside a dated neighbour,
one far from any), a file dated by a Takeout sidecar, a Live Photo clip, and a second file of
the same name in another folder. It plans the move of each file alone, of every third and of
random halves, and carries one selection out. It exits with 1 if any selected file was to be
filed anywhere but where the move of everything would file it, or if anything moved that was
not selected, did not arrive whole, or left its sidecar behind. The folder is removed afterwards.

```
dotnet run -c Release --project tests/ImageProcessor.GroundTruth -- "C:\Photos\2018" --take 24 --filing
```

With `--shots` the same project measures the similar-shot check's closer look instead. From
the middle of each photograph it makes second takes that should pass (saved again, the frame
moved by 1% and 3%, three levels brighter, softer, and all three together) and takes that must
not (the frame moved by 10%, zoomed in by a tenth, mirrored, 30 levels brighter, a chequered
patch a fifth of the width put in, and every face found covered across the eyes), plus one
that marks the limit (a patch a twentieth of the width, which is allowed through where there
is no face). It also runs the similar-shot check over all the photographs given and counts
what the closer look made of the groups. It exits with 1 if a changed take passed. Nothing is
written.

```
dotnet run -c Release --project tests/ImageProcessor.GroundTruth -- "C:\Photos\2018\03" --take 40 --shots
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
- `src/ImageProcessor/Analysis/DuplicateFinder.cs` - parallel hashing, capture-time veto, union-find grouping, quality ranking, matching pairs, `DuplicateReport` model
- `src/ImageProcessor/Analysis/CopyComparer.cs` - the closer look at two pictures the hashes call alike: a 128 x 128 brightness and colour grid, its difference measures and limits, and shared JPEG picture data
- `src/ImageProcessor/Analysis/SimilarShotFinder.cs` - burst/retake grouping by capture time and hash distance, with shared spots where the time cannot be trusted, the closer look at each shot, `SimilarShotReport` model
- `src/ImageProcessor/Analysis/ShotComparer.cs` - the closer look at a shot and the sharpest of its group: a 256 x 256 brightness grid slid to where the two fit, likeness part by part, the limits, and each face compared on its own
- `src/ImageProcessor/Imaging/FaceFinder.cs` - where the faces are in a picture, from the face detector built into Windows
- `src/ImageProcessor/Analysis/CroppedCopyFinder.cs` - cropped-copy search across the library and its checks, `CroppedCopyReport` model
- `src/ImageProcessor/Analysis/CropFeatures.cs` - corner spots with 128-bit fingerprints, found at several sizes of a picture
- `src/ImageProcessor/Analysis/CropMatcher.cs` - where one picture sits inside another, from their spots, and how well the pixels agree there
- `src/ImageProcessor/Analysis/CropFeatureStore.cs` - on-disk store of every picture's spots
- `src/ImageProcessor/Imaging/GrayImage.cs` - brightness-only image with area resampling, blur and correlation
- `src/ImageProcessor/Analysis/BlurDetector.cs` - per-file focus and sharpness, `BlurReport` model
- `src/ImageProcessor/Analysis/FocusMeasure.cs` - how blurred the sharpest part of a picture is: edge widths by direction over overlapping squares
- `src/ImageProcessor/Analysis/ScreenshotDetector.cs` - flatness/hard-edge/EXIF/dimension features and the screenshot rule
- `src/ImageProcessor/Analysis/ReadabilityChecker.cs` - decode probe with failure reasons, `ReadabilityReport` model
- `src/ImageProcessor/Imaging/JpegInspector.cs` - reads a JPEG's structure and data without decoding it: how many rows are sound, embedded previews, and a copy cut down to the sound rows
- `src/ImageProcessor/Imaging/JpegInspector.Rebuild.cs` - the whole frame of a damaged JPEG: finds the picture data after a gap, places it, and fills the rest from the preview
- `src/ImageProcessor/Analysis/DamageAnalyser.cs` - what is wrong with a damaged picture, the ways of restoring it, and the thorough check for hidden damage
- `src/ImageProcessor/RestoreDialog.cs` - choosing which damaged pictures to restore and how, with a preview of each
- `src/ImageProcessor/RestoreProgressDialog.cs` - the damaged file and its restored copy side by side, as each picture is restored
- `tests/ImageProcessor.GroundTruth` - damages sound photographs in known ways and measures what a rebuild gets back; with `--copies`, measures the duplicate check's closer look on copies, edits and neighbours in time; with `--shots`, measures the similar-shot check's closer look on retakes and changed takes; with `--blur`, measures the blur check on pictures blurred in known ways; with `--filing`, measures the move of a selection to the upload folder in a folder made for it
- `src/ImageProcessor/Analysis/DateChecker.cs` - capture-date check: missing, inferred, implausible and misfiled dates, `DateReport` model
- `src/ImageProcessor/Analysis/LivePhotoDetector.cs` - Live Photo companion clip matching by content identifier, name, duration and Takeout sidecars
- `src/ImageProcessor/Analysis/LivePhotoIdentifier.cs` - reads the content identifier from a clip's QuickTime metadata and a still's Apple MakerNote
- `src/ImageProcessor/Imaging/ExifReader.cs` - minimal JPEG EXIF reader (make, model, software, exposure, date, sub-second)
- `src/ImageProcessor/Imaging/VideoProbe.cs` - can-it-decode test for a video: one frame through a Media Foundation source reader
- `src/ImageProcessor/Imaging/VideoDecoder.cs` - video metadata and single-frame extraction via Windows Media Foundation
- `src/ImageProcessor/Organising/CaptureDate.cs` - capture date from EXIF, Takeout sidecar or Windows properties
- `src/ImageProcessor/Organising/PhotoOrganiser.cs` - plans and executes the Year\Month move, of everything listed or of a selection
- `src/ImageProcessor/OrganiseDialog.cs` - destination and breakdown confirmation, and for a selection the offer to take Live Photo clips along
- `src/ImageProcessor/AppSettings.cs` - persisted settings (blur threshold, upload folder)
- `src/ImageProcessor/BlurThresholdDialog.cs` - dialog for adjusting the blur threshold

## Dependencies

- [SkiaSharp](https://github.com/mono/SkiaSharp) (MIT) for image decoding and pixel access. Decodes JPEG, PNG, GIF, BMP and WebP.
- Windows Media Foundation (built into Windows 10/11) for video, via the `Windows.Media.Editing` WinRT API. Opens MP4, M4V, MOV, AVI, WMV and MKV subject to the codecs installed.
