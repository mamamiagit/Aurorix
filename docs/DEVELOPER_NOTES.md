# Aurora Asset Studio

A minimal WinForms + C# tool for reading/replacing the cover art (`GC{TitleId}.asset`) inside
an Aurora dashboard `GameData` folder, similar to the "Boxart/Cover" tab of Aurora Asset Editor.

## What's here

- `AssetFormat/AssetEnums.cs` — `AssetType`, `TextureFormat`, `TextureEndian` per the Aurora
  0.7b.2 asset spec.
- `AssetFormat/AssetPackEntry.cs` — one of the 25 fixed image slots in a header; handles the
  bit-packed GPU texture-fetch fields (width/height/format/endian).
- `AssetFormat/AssetFile.cs` — loads/saves a whole `.asset` file (2048-byte header + image data
  blob), and exposes `GetImage(AssetType)` / `ReplaceImage(AssetType, Bitmap)`.
- `AssetFormat/Bc3Codec.cs` — hand-written BC3 (DXT5) encoder/decoder, no external dependency.
- `AssetFormat/ImageIO.cs` — loads image files (including WebP/GIF, via SkiaSharp) into a
  Bitmap for use everywhere else in the app.
- `AssetFormat/XboxUnityClient.cs` — talks to XboxUnity.net's free, no-signup cover/icon/title
  lookup endpoints (see "Online Assets" and "Game browser" below).
- `Forms/SplashForm.cs` — startup screen: checks internet connectivity against a few
  high-uptime endpoints (not just one, so a single blocked/slow domain doesn't cause a false
  "offline" reading) and shows a short welcome before the main window opens. Has a Retry button
  if the check fails.
- `Forms/MainForm.cs` — the UI, with a shared GameData folder + Title ID header, and tabs for:
  - **Boxart/Cover** — load and replace `GC{TitleId}.asset` from a local image file. Replacing
    saves immediately - there's no separate Save button.
  - **Background** — same, for `BK{TitleId}.asset`.
  - **Icon/Banner** — same, for `GL{TitleId}.asset` (separate Icon and Banner slots; click
    whichever preview you want, then Replace applies to that one).
  - **Screenshots** — same, for `SS{TitleId}.asset`, with a dropdown to pick which of the 20
    screenshot slots you're viewing/replacing.
  - **Online Assets** — search XboxUnity.net for cover art by Title ID and browse results as a
    large slideshow (Prev/Next through full-size covers, not small thumbnails), then click
    "Use this cover" to save your pick. Also has a button to fetch + save just the icon.

## Format, in short

- Header is 2048 bytes: magic (`RXEA`), version, total image-data length, a bitflag of which of
  the 25 possible image types are present, and a fixed 25-entry array (one slot per type: Icon,
  Banner, Boxart, Slot, Background, Screenshot1-20).
- **Every multi-byte number in the header is big-endian.** The Xbox 360 is a big-endian PowerPC
  machine, so all `uint32` fields (magic, lengths, flags, and everything inside each pack entry)
  are stored most-significant-byte-first - the opposite of a Windows PC's native little-endian.
  `AssetFormat/BigEndianIO.cs` handles this explicitly; every header field read/write goes
  through `ReadUInt32BE`/`WriteUInt32BE` rather than the default `BinaryReader`/`BinaryWriter`
  methods, which assume little-endian and would silently produce garbage otherwise.
- Each entry says where its image bytes start/end in the data blob that follows the header, plus
  a texture description (width, height, pixel format, byte-swap mode) the Xbox 360 GPU reads
  directly.
- Aurora-authored files use **BC3/DXT5** compression with the `ENDIAN_8_IN_16` byte swap, which
  is what `ReplaceImage` writes.
- `GC{TitleId}.asset` only ever has the `Boxart` slot populated, so replacing cover art is just:
  decode/skip the old Boxart entry's bytes, BC3-encode the new image, patch the length/offset
  fields (and shift any later entries in the blob), rewrite the file.

## Building

```
dotnet restore
dotnet build -c Release
```

BC3 (DXT5) compression is hand-implemented in `AssetFormat/Bc3Codec.cs`, so there's no external
dependency for that. The one real NuGet dependency is **SkiaSharp**, used only for decoding
WebP/GIF (formats Windows' built-in image support can't read) - it's a long-established,
widely-used library, picked specifically to avoid a repeat of the earlier API-drift issue.
`dotnet restore` needs network access to pull it down the first time.

Note: the hand-rolled BC3 encoder uses a simple min/max-luminance endpoint selection rather than
an exhaustive best-fit search, so compressed cover art will look correct but not quite as sharp
as what a production-grade encoder (like the one in Aurora Asset Editor itself) would produce.
It's a fine starting point; let me know if you want a higher-quality encoder later.

## Fixed: corrupted cover art on real hardware

If you built an earlier version of this project, covers may have shown up on the actual Xbox as
diagonal streaky/torn corruption. This was a genuine bug (not a wrong-file-format issue) in the
GPU texture descriptor written into each `.asset` entry, found and fixed by checking the code
byte-for-byte against the documented spec:

1. **Pitch was computed wrong.** The spec's formula is `width / 32` (plain division). The code
   was doing a "round up" calculation instead, which wrote the wrong value for any width not
   already a multiple of 32.
2. **A required field was missing.** The texture descriptor has a 2-bit tag that must equal `2`
   ("this is a texture fetch constant"). It was being left at `0`, which likely made the hardware
   treat the whole descriptor as invalid.

Both are fixed in `AssetFormat/AssetPackEntry.cs`. If you're updating from an older build, cover
art written by the old code may need to be re-saved to pick up the fix.

## Settings menu: resize + compression toggles

**Settings → Auto-Resize Cover Art** and **Settings → Use BC3 Compression** are both checkable
and on by default:

- Turning off auto-resize keeps a manually-picked cover at its original dimensions instead of
  fitting it to 900x600.
- Turning off compression stores images as uncompressed RGBA8 instead of BC3 - larger files, but
  skips the lossy block-compression step. Applies to every tab's Replace/drag-drop, not just
  covers.

## View menu: Dark Mode

**View → Dark Mode** re-colors the window - backgrounds, text, buttons, inputs, and the database
grid. It's a straightforward palette swap rather than a fully custom-drawn theme, so a couple of
native Windows chrome bits (like the tab strip itself) stay system-colored.

## Auto-detect GameData folder (USB)

**"Auto-detect (USB)"** next to the GameData folder field scans every connected, ready drive for
the typical Aurora USB layout (`\Apps\Aurora\Data\GameData`) and fills the field in automatically
if found. Falls back to a normal message if nothing matches - you can always browse manually.

## Check Missing Artwork

**"Check Missing Artwork"** scans every game folder and reports which of Boxart, Background, or
Icon are missing or unreadable, in a scrollable report dialog - handy for seeing at a glance which
games still need attention before a batch download.

## Batch Download All Artwork

**"Batch Download All Artwork"** loops through every detected game folder and fetches the best
available cover (official first, then highest-rated) plus the icon from XboxUnity, saving both
automatically. Runs with limited concurrency (3 at a time) to avoid hammering XboxUnity, and
reports how many succeeded/failed at the end. Confirms before starting since it overwrites
existing covers/icons.

## Database tab (content.db editor)

A basic SQLite table browser/editor for `{AuroraRoot}\Data\Databases\content.db` - the database
that holds each game's metadata (title, region, rating, etc.), which is what "DB Browser for
SQLite" is normally used for. This isn't that third-party app embedded (that's a separate GPL
application, not something that can be bundled into this project) - it's a purpose-built
equivalent using `Microsoft.Data.Sqlite` directly:

1. **Load content.db** finds the file relative to your GameData folder (or lets you browse for
   it if that fails), and lists every table.
2. Pick a table from the dropdown to load it into an editable grid.
3. Edit cells directly - nothing is written back until you click **Save Changes**, which updates
   only the rows you actually changed (matched by SQLite's internal `rowid`, kept hidden in the
   grid).

This is a plain table editor, not a full SQL client - no custom queries, joins, or schema editing.

## Multi-source artwork (IGDB, MobyGames, LaunchBox) - not yet wired in

You asked for these as additional artwork sources alongside XboxUnity. I'm holding off on
implementing them in this same pass rather than guessing at their APIs the way I did (and got
wrong) with an image-compression library earlier - IGDB and MobyGames both require creating a
free developer account for an API key, and I haven't yet verified LaunchBox's actual image-access
requirements closely enough to commit to a working integration. Happy to do that properly as a
follow-up if you want - just say which source(s) to prioritize.

## File menu / upload from anywhere

**File → Upload Image to Current Tab...** (also `Ctrl+O`) opens a file picker and applies the
chosen image to whichever tab is currently active - same result as that tab's own "Replace..."
button, just reachable from one place in the top-left, similar to a standard File menu in other
apps. On the Online Assets tab (which has no image slot of its own to upload into) it just tells
you to use that tab's own Search/Fetch buttons instead.

## Cover art auto-resize

Boxart/Cover images - whether from the file picker, drag-and-drop, or "Use this cover" on Online
Assets - are automatically resized to **900x600**, matching XboxUnity's own "Large" cover art
size (the same size covers already arrive at when fetched through Online Assets). The image is
scaled to fit without stretching/distorting it, then centered on a transparent 900x600 canvas -
so a differently-shaped source image gets letterboxed rather than squashed. Background, Icon,
Banner, and Screenshot images are left at whatever size you provide, since there's no equivalent
confirmed standard size for those.

## Game browser (Title ID by name)

There's no way to get game names from the GameData folder itself - it only has the raw Title ID
in each folder name (`4B4D0800_0000000C`). Click **"Scan GameData for games"** in the header and
the app will:

1. List every folder under GameData that looks like `TitleId_ContentId`.
2. Look up each Title ID's name via XboxUnity's `TitleList.php` (same free, no-signup source
   used for covers/icons).
3. Fill the **Games** dropdown with `"Game Name (TitleID)"`, sorted alphabetically. Picking one
   sets the Title ID field above for every tab.

If a name lookup fails (offline, or XboxUnity doesn't recognize that Title ID) that entry shows
as `"Unknown Title (TitleID)"` instead of being dropped, so you can still select it and work with
it manually. Lookups run with limited concurrency (5 at a time) to avoid hammering the API, so a
folder with many games will take a few seconds.

## Online Assets (cover/icon search)

The "Online Assets" tab hits XboxUnity.net's free, no-account-required endpoints:

- `CoverInfo.php?titleid=...` — lists available covers for a Title ID
- `Cover.php?cid=...&size=...` — downloads a specific cover (small/medium/large)
- `Icon.php?tid=...` — downloads the title's icon

**Heads up:** XboxUnity has a history of intermittent downtime (multiple community reports of it
going down and coming back over the past year), so treat search failures as "try again later,"
not necessarily a bug. There's no free, no-signup source I could verify for *background art* or
*screenshots* by Title ID — those two tabs are local-file-only (browse + replace + save), same
as how you'd do it manually in Aurora Asset Editor. MobyGames has the most complete official
screenshot archive if you're ever open to their free (but signup-required) API key — let me know
if you want that wired in later.

## Drag and drop

Every preview box (Boxart/Cover, Background, Icon, Banner, Screenshots) accepts drag-and-drop —
drop a `.png`/`.jpg`/`.jpeg`/`.bmp`/`.webp`/`.gif` file onto any of them to replace and save that
image immediately, no need to click "Replace..." first. If the relevant asset file hasn't been
loaded yet, dropping an image loads it automatically before applying the replacement.

## No more Save buttons

Replacing an image (via button, drag-drop, or "Use this cover" on the Online Assets tab) now
writes straight to the `.asset` file on disk right away - there's no separate Save step to
forget. The status label next to each Replace button confirms once it's written.

## Known limitations / next steps

- Only handles 2D textures (the only kind Aurora actually stores for cover art).
- No validation that a replacement boxart matches Aurora's expected cover dimensions/aspect
  ratio beyond the built-in 900x600 auto-resize — worth adding if your skin needs something
  different.
- The Database tab is a plain table editor, not a full SQL client (see above).
- IGDB/MobyGames/LaunchBox sources aren't wired in yet (see above).

## Source for the file format

Aurora 0.7b.2 r1655 assets developer documentation (community-maintained, GitHub:
`jrobiche/xbox360-aurora-developer-documentation`).

## Version history

Version numbers read X.Y.Z - X = big revision, Y = smaller features/bug fixes, Z = tiny tweaks.

- **7.5.0** - Fixed wrong colors in image compression where two very different colors meet
  (sharp edges of logos/text could lose one of the colors).
- **7.4.0** - Fixed "SQLite Error 10: disk I/O error" when loading content.db after removing and
  re-inserting the USB drive (the app was reusing a stale connection to the old drive).
- **7.3.0** - Fixed the Database tab's "Save Changes" failing with "Column 'Id' does not belong
  to table ..." (it never worked before this). Saving now also writes only the cells you edited,
  not the whole row.
- **7.2.1 and earlier** - see previous zips.
