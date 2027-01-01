# Aurorix developer notes

Aurorix is a WinForms + C# desktop application for managing artwork and metadata in an Aurora dashboard `GameData` folder on a modded Xbox 360. The application handles multiple artwork files and slots, online artwork providers, game metadata, and Aurora's `content.db` SQLite database.

## Parallel Rust implementation

The Rust rewrite is developed on the separate `rust-rewrite` branch. The existing C# WinForms
application remains the shipping implementation on `main`. Keep the two implementations side by
side during development. Do not merge the Rust rewrite into `main` as a replacement or retire the
C# application until the project owner explicitly decides that the Rust version is ready and
should take over.

## What's here

- `AssetFormat/AssetEnums.cs` — `AssetType`, `TextureFormat`, `TextureEndian` per the Aurora
  0.7b.2 asset spec.
- `AssetFormat/AssetPackEntry.cs` — one of the 25 fixed image slots in a header; handles the
  bit-packed GPU texture-fetch fields (width/height/format/endian).
- `AssetFormat/AssetFile.cs` — loads/saves a whole `.asset` file (2048-byte header + image data
  blob), and exposes image-slot read, replace, and lossless slot-copy operations. When copying
  artwork between installations, copy only the changed slot so other local artwork is preserved.
- `AssetFormat/Bc3Codec.cs` — hand-written BC3 (DXT5) encoder/decoder, no external dependency.
- `AssetFormat/ImageIO.cs` — loads image files (including WebP/GIF, via SkiaSharp) into a
  Bitmap for use everywhere else in the app.
- `AssetFormat/XboxUnityClient.cs`, `X360DbClient.cs`, and `OriginalXboxArtworkClient.cs` — retrieve covers,
  icons, backgrounds, banners, and platform-specific archived screenshots.
- `AssetFormat/OriginalXboxMetadataClient.cs` — downloads, validates, and caches the MobCat
  Title ID database and XBMC4Gamers synopsis workbook.
- `Program.cs` — initializes WinForms and opens `MainForm` directly. On `Shown`, `MainForm`
  starts a silent background refresh of the two offline game-list CSVs. Existing cached lists are
  loaded immediately and retained if refresh fails; artwork and metadata provider requests remain
  user-initiated. UI test mode can inject local fixture provider clients.
- `Forms/MainForm.cs` — the UI, with a shared GameData folder + Title ID header, and tabs for:
  - **Boxart/Cover** — load and replace `GC{TitleId}.asset` from a local image file. Replacing
    saves immediately - there's no separate Save button.
  - **Background** — same, for `BK{TitleId}.asset`.
  - **Icon/Banner** — same, for `GL{TitleId}.asset` (separate Icon and Banner slots; click
    whichever preview you want, then Replace applies to that one).
  - **Screenshots** — same, for `SS{TitleId}.asset`, with a dropdown to pick which of the 20
    screenshot slots you're viewing/replacing.
  - **Online Assets** — search XboxUnity for covers and icons, retrieve backgrounds/banners
    and supplemental metadata from x360db, and retrieve screenshots from the selected console's
    Title ID archive. The tab also previews metadata changes before writing them to content.db.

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

Run these commands from the repository root:

```powershell
dotnet restore Aurorix/Aurorix.csproj
dotnet build Aurorix/Aurorix.csproj -c Release
dotnet build Aurorix.IntegrationTests/Aurorix.IntegrationTests.csproj -c Release
dotnet test tests/Aurorix.Tests/Aurorix.Tests.csproj -c Release
dotnet test tests/Aurorix.UiTests/Aurorix.UiTests.csproj -c Release
```

BC3 (DXT5) compression is hand-implemented in `AssetFormat/Bc3Codec.cs`, so there's no external
dependency for that. The main NuGet dependencies are **Microsoft.Data.Sqlite** for SQLite access and **SkiaSharp**
for image decoding, including WebP and GIF. The Windows native SkiaSharp assets are included
through the matching package. BC3 compression and Xbox 360 asset serialization are implemented
inside Aurorix. `dotnet restore` needs network access to pull the packages down the first time.

Note: the hand-rolled BC3 encoder selects RGB565 color endpoints along a principal axis estimated
from RGB covariance, then assigns each texel to the nearest BC3 palette entry. It does not perform
an exhaustive iterative best-fit search, so image quality can still differ from other encoders.
The six-image test kit was also validated on physical Xbox 360 hardware. All six samples passed on an Xbox 360 Slim Trinity running Aurora 0.7b r1655 and dashboard 2.0.17559.0, using Aurorix Build #879 (commit `a54674a3b2397a1525fa61f89b18de77e55ec996`). BC3 compression was enabled and Auto-Resize Cover Art was disabled. No color shifts, visible compression artifacts, transparency defects, or load failures were observed. See `docs/HARDWARE_VALIDATION_BC3.md` for the recorded results.

## Texture descriptor: corrupted cover art, and the pitch field

Early builds produced covers on the real Xbox with diagonal streaky/torn corruption. The cause
was in the GPU texture descriptor written into each `.asset` entry (`AssetPackEntry.cs`):

1. **A required tag was missing.** Bits 0-1 of fetch constant 0 must equal `2` ("this is a
   texture fetch constant"). They were left at `0`. This is fixed and must stay `2`.
2. **The pitch did not match the data.** The pitch field is the length of one stored row,
   counted in units of 32 texels (for BC3 or uncompressed 32-bit pixels, one unit is 128
   bytes). The header's pitch and the real row layout of the image data must always agree.

How the code handles pitch today: `ComputePitch(width)` rounds up, `(width + 31) / 32`, and the
encoder pads every row out to `pitch * 32` texels. On decode the entry's own pitch from the
file is used, so files written by other tools (including wider padding) read correctly. For a
900-wide cover that is a pitch of 29 (3,712 bytes per BC3 row).

**Open question, needs hardware validation.** The Aurora format documentation describes the pitch
as "width divided by 32", and earlier versions of this file said plain division was the fix.
Plain division gives 28 for a 900-wide cover, i.e. 3,584-byte rows, which cannot hold a
3,600-byte row of BC3 blocks; the independent Aurora Asset Editor project
(`XboxUnity/auroraasseteditor`) rejects such a pitch, and its notes say the original Aurora
library pads rows wider than this (pitch 32 for 900-wide BC3, by our reading of its code, not
verified by running it). The current code is self-consistent, and the project owner reports cover
art working on a real console, but it was not recorded which pitch value that build wrote, and
the value Aurora itself writes has not been confirmed against an Aurora-made `GC{TitleId}.asset`. If you have one, read the pitch from bits 22-30 of the
descriptor's first constant (big-endian) and compare.

If you're updating from a much older build, cover art written by the old code may need to be
re-saved to pick up the fixes.

## Preferences window and themes

The main toolbar's Settings gear and **Settings → Preferences...** open the same dedicated
Preferences dialog. Its sections are General, Appearance, Theme, Artwork, GameData & Database,
Online Services, and Advanced.

- Appearance selects Light or Dark mode. Theme selects a preset or custom accent color; the
  accent is limited to control edges, outlines, and icons, and does not replace neutral selection
  surfaces.
- Artwork controls automatic 900 × 600 cover resizing and BC3/DXT5 compression.
- General includes JSON settings import/export and restore-defaults behavior. Imported settings
  remain staged in the dialog until the user selects OK; Cancel discards them.
- Window geometry and the last selected main tab are persisted only when the user enables the
  remember-window-state option.
- GameData & Database provides backup listing, on-demand backup creation, restore, and retention
  controls. Restore creates a safety backup first; automatic pre-write backups cannot be disabled.
- Advanced provides access to settings/log folders and diagnostics ZIP export.

Settings are stored per Windows user at
`%AppData%\\Aurorix\\settings.json`. Save failures are reported to the user while keeping
the active in-memory preference for the current session. Do not silently revert a setting when
the settings directory is unavailable.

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

Rules to keep: connections are opened with `Pooling=False` (a pooled connection kept pointing at
a removed USB drive and caused "SQLite Error 10: disk I/O error"). `TitleId` in `content.db` is a
decimal integer. The metadata updater does not write `GenreFlag`, whose Aurora bit encoding is not verified.
It can write `LiveRating` when x360db supplies its 0-5 average `user_rating`. It supports
`LiveRaters` when a provider supplies a rating count, but current x360db data has no count
field, so the updater preserves that column rather than inventing a value. Optional rating
columns are detected by name before use.

The Online Assets tab has a metadata writer that fills title info from x360db for the current
game; it shows exactly what will change before anything is written.

**Batch Apply Metadata (All Games)** (tools row, next to Batch Download All Artwork) processes
Title IDs from ContentItems/DvdCache (skipping 0 and NULL), checks the Original Xbox index first,
then uses x360db to fill missing fields. It also imports x360db's average user rating where
available. The review list previews changes across both tables and every matching row, including
duplicate Title IDs. Cancel is the default. Before applying, Aurorix creates a uniquely named
backup beside content.db through SQLite's backup API, then applies the updates in a transaction.
The logic lives in `ContentDbUpdater` (`GetAllTitleIdsHex`, `PreviewBatch`, `ApplyBatch`,
`BackupDatabase`). Only existing rows and non-empty provider values are used. Existing values
that differ from the provider, including names edited by hand, are overwritten only after Apply.

Tests for this code are in `tests/Aurorix.Tests` (xUnit, run with `dotnet test`; the
GitHub Build workflow runs them before publishing).

## Original Xbox metadata source

Original Xbox IDs are checked against MobCat first. x360db is only queried as a supplemental source
when the Original Xbox result is missing description, developer, or release date, or when no
Original Xbox match exists. This preserves OG Xbox title identity while allowing overlapping
marketplace entries to fill gaps.

The provider combines two external datasets:

- MobCat's live SQLite database at `https://www.mobcat.zip/XboxIDs/titleIDs.db`. It reads the
  `TitleIDs` table and uses `Title_ID`, `Full_Name`, and `Publisher`. A Title ID can have
  multiple rows for regional discs, demos, and bonus discs, so the provider groups rows by the
  cleaned `Full_Name` and selects the most frequently represented title. The publisher is
  resolved from the same most-common group.
- The XBMC4Gamers worldwide synopsis workbook, downloaded from its upstream repository. The
  provider searches every worksheet XML file and joins on an exact normalized title name. It
  extracts description/synopsis, developer, release date, and genre when those columns are present.
  Publisher from the workbook takes precedence, with MobCat's publisher as a fallback.

Both files are cached for seven days under
`%LocalAppData%\\Aurorix\\MetadataCache`. They are downloaded at runtime rather than
committed to this repository. The synopsis workbook is title-based rather than Title-ID-based, so the join uses normalized title
matching after removing known region/revision suffixes. Matching rows across worksheets are merged
field by field instead of stopping at the first regional match. If no synopsis row matches, the
provider still returns the MobCat title and publisher but leaves the other fields empty. Empty
source values are never proposed as replacements.

The UI previews every proposed change before writing. The preview includes all matching rows in
both metadata tables, not just the first row for a Title ID. It creates a uniquely named SQLite
backup beside `content.db` before applying changes. The targeted updater writes only matching
Title ID rows and supported metadata columns. Genre is exposed by the
provider but is not written to `GenreFlag`, whose Aurora bit encoding is not verified. x360db's
`user_rating` is written to `LiveRating` as a 0-5 average. The current x360db schema does not
provide the number of ratings, so `LiveRaters` remains unchanged. The Original Xbox synopsis
workbook does not provide either Xbox Live rating field.

The integration smoke test uses Halo: Combat Evolved (Title ID `4D530004`) against the live
upstream databases and verifies title, description, publisher, developer, release date, genre,
plus a temporary `content.db` preview/write/read-back cycle.

## Artwork and metadata sources

- **XboxUnity** (`XboxUnityClient.cs`): covers, icons and the title list. Free, no sign-up, but
  has a history of downtime.
- **x360db** (`X360DbClient.cs`, `xenia-manager.github.io/x360db`): backgrounds, banners, icons
  and per-title metadata (`titles/{TitleID}/info.json`, `titles/{TitleID}/artwork/{type}.{ext}`).
  It has no screenshots.
- **MobCat Original Xbox archive** (`OriginalXboxArtworkClient.cs`): Original Xbox screenshots by exact Title ID.
- **x360db / Xbox Marketplace gallery** (`X360DbClient.cs`): Xbox 360 screenshots by Title ID.
- Not usable: MobyGames (now paid) and ScreenScraper (needs manual approval). LaunchBox has not
  been investigated.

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

## Online Assets

The tab has three sections and one status line:

- **Covers (XboxUnity):** Search Covers, browse, Use this cover.
- **Artwork and info (x360db):** *Get Background, Icon + Banner* downloads all three for the
  current Title ID and saves them (BK file for the background; Icon and Banner share the GL
  file). Each matching GameData folder's existing GL file is loaded and updated separately,
  preserving any other slot already stored there. If x360db has no icon, XboxUnity's icon is used.
  The Title ID and matching folders are captured before downloading so changing the game selector
  during a download cannot redirect the files to a different game.
  x360db **boxart is intentionally not offered** (poor quality); use the XboxUnity covers.
  *Apply Metadata (this game)* writes title info to content.db after showing the changes; the
  all-games version is the Batch Apply Metadata button at the top.
- **Screenshots:** Get Screenshots retrieves archived images for the selected console and Title ID. No third-party screenshot catalogue credentials are required.

When artwork is saved across multiple detected GameData folders, each destination asset file is
loaded independently and only the selected image slot is copied into it. Existing unrelated
slots in each installation are preserved. The target Title ID and folder list are captured before
long-running downloads so changing the selected game during a download cannot redirect the save.

The XboxUnity cover search uses these free, no-account-required endpoints:

- `CoverInfo.php?titleid=...` — lists available covers for a Title ID
- `Cover.php?cid=...&size=...` — downloads a specific cover (small/medium/large)
- `Icon.php?tid=...` — downloads the title's icon

**Heads up:** XboxUnity has a history of intermittent downtime, so treat search failures as
"try again later", not necessarily a bug. Backgrounds and banners come from x360db and
screenshots from the selected console's archive (see "Artwork and metadata sources" above).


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
- The Database tab is a plain table editor, not a full SQL client (see above). Its save operation
uses quoted SQLite identifiers and checks original cell values before updating, so a concurrent
change to an edited cell is reported instead of silently overwritten.
- Screenshot availability depends on the selected console's Title ID archive; some titles have no archived images.

## Source for the file format

Aurora 0.7b.2 r1655 assets developer documentation (community-maintained, GitHub:
`jrobiche/xbox360-aurora-developer-documentation`).

## Version history

See [`CHANGELOG.md`](../CHANGELOG.md). The project is in beta: versions read 0.Y.Z until 1.0.0.


## `content.db` fields that are intentionally not inferred

Aurorix updates only the metadata fields for which it has a verified provider value. It does not create missing game rows, and it does not write guessed values into undocumented Aurora fields.

- **`LiveRating`:** The application model treats this as a 0–5 average rating (`REAL`). It is only updated when a provider supplies a rating. The current x360db integration can supply an average; do not reinterpret this as a percentage or a vote count.
- **`LiveRaters`:** This is a count (`INTEGER`) when a trustworthy provider supplies one. The current provider workflow does not provide a verified count, so existing values are preserved and no new count is inferred from `LiveRating`.
- **`GenreFlag`:** The field exists in observed schemas, but its bit encoding and meaning have not been confirmed against authoritative Aurora source or physical-console data. Aurorix deliberately never writes it.

These are safety rules, not missing-value defaults. A provider returning no value must not clear an existing database value. If future work proposes writing another field, first document its source, type, scale/encoding, and validation evidence, then add fixture tests proving unrelated fields remain byte/value-equivalent.

Regression coverage: `ContentDbBatchTests.ApplyBatch_UpdatesBothTables_AndNeverTouchesOtherColumnsOrGames` verifies existing `GenreFlag`, `LiveRating`, and `LiveRaters` values remain unchanged when no rating data is supplied. The rating-specific tests verify that supplied values are previewed and applied only when explicitly present.