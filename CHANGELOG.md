# Changelog

## Unreleased (0.9.x)

### Improved
- Add a dedicated Preferences window with organized General, Appearance, Theme, Artwork, GameData & Database, Online Services, and Advanced sections.
- Support independent Light/Dark appearance and configurable preset/custom accent colors, plus JSON settings import/export and restore-defaults behavior.
- Add optional window size/position/last-tab persistence, database backup browsing/creation/restore/retention, and diagnostics log-folder/ZIP export.
- Bundle tab-delimited Original Xbox and Xbox 360 title catalogs as embedded offline fallbacks. Imported and downloaded game lists take precedence over bundled names and platform classifications.
- Reuse pooled provider HTTP connections with bounded lifetimes, idle timeouts, connection limits, DNS refresh, and decompression.
- Cap each provider client's in-flight requests at eight, including when HTTP/2 multiplexing is negotiated.
- Run independent cover artwork slots and Xbox platform-index lookups concurrently, reuse the x360db metadata result, and cache repeated XboxUnity image downloads in memory.
- Measure the complete Get Art Covers and Download All Artwork workflows, including per-provider request/response timings, response-body transfer, status failures, retries, image processing, asset writes, cache hits/misses, preview display, and operation totals.
- Record retry triggers and actual backoff durations, and serialize concurrent operation-log writes so overlapping artwork operations do not drop diagnostics.
- Measure provider-slot queue wait separately from HTTP response and body-download timing.
- Attribute shared-client requests to the actual downstream provider so image-CDN and archive latency is reported separately from metadata API latency.
- Restore XboxUnity's 15-second request timeout and cache Title ID cover lists (2-minute positive TTL, 15-second empty-result TTL) to avoid repeated metadata queries.
- Parse Archive.org's current absolute directory links safely, probe variants in bounded groups of four, return on the first valid result, and stop the fallback phase after 20 seconds rather than waiting through a long serial list of broken covers.
- Add an actual live fallback smoke test that forces the primary XboxUnity endpoint to fail and verifies an image fetched from Archive.org.
- Run Original Xbox LaunchBox title-alias lookups concurrently with a three-request provider limit and deterministic result selection.
- Resolve GameData dropdown names from imported or downloaded ISO2GOD caches first, then use the bundled x360db and MobCat catalogs only as offline fallbacks before attempting online providers.
- Add manual CSV import and background refresh for the ISO2GOD game lists, retaining the last valid local copy when an update fails.
- Keep normal startup immediate; refresh offline game-list CSVs silently in the background while using cached lists immediately, and defer artwork/metadata provider requests until the user starts those workflows.
- Restore the Fluent-inspired desktop icon set using the existing pinned FluentIcons.WinForms package, with icons rasterized at the sizes required by WinForms controls.
- Retrieve screenshots only from the selected console's Title ID archive: x360db / Xbox Marketplace for Xbox 360 and MobCat for Original Xbox.
- Report archive-provider failures clearly when no verified screenshots can be saved.
- Suppress duplicate screenshots across provider results and existing screenshot slots using decoded image content.

### Fixed
- Migrate supported preferences from the previous `AuroraAssetTool` AppData folder on first launch, preserve the old file if migration fails, and remove obsolete IGDB credential fields after a successful migration.
- Migrate the cached Original Xbox Title ID database and synopsis workbook from the previous `AuroraAssetTool` LocalAppData folder so existing offline metadata remains available after the app rename.
- Write settings and diagnostics exports through same-directory temporary files and promote them atomically; preserve existing exports when the destination is locked and avoid including a diagnostics archive in its own log bundle.
- Quote Explorer folder arguments when opening settings, cache, and backup directories whose paths contain spaces.
- Report unreadable settings files and failed preference saves with actionable warnings instead of silently swallowing them; retain the active in-memory preference for the current session.
- Remove the IGDB screenshot provider, Twitch credential UI, and active IGDB client. Older settings files are migrated to remove obsolete IGDB credential keys while preserving supported preferences; failed migration writes are reported without discarding the loaded preferences.
- Guard button icon refreshes against disposed buttons and empty ImageLists, and dispose child controls before their ImageLists to prevent a LostFocus `ArgumentOutOfRangeException` during shutdown.
- Preserve per-host x360db HTTP, transport, timeout, and metadata-parse failures instead of silently returning an unresolved Title ID. Follow metadata redirects only on approved provider hosts.
- Preserve caller-requested cancellation instead of treating it as a provider failure or starting another fallback request.
- Stop XboxUnity requests immediately when cover search is cancelled, and report preview failures instead of reporting an incomplete cover search as successful.
- Reuse already-resolved x360db game metadata for Marketplace artwork fallback rather than downloading the same info.json once per missing artwork slot.
- Initialize screenshot source reporting on every provider path so fallback-only results compile and report consistently.

### Testing
- Add migration tests for legacy settings and Original Xbox metadata caches, including the packaged offline startup/replacement check.
- Add atomic export tests for settings and diagnostics, locked destinations, and diagnostics archives saved inside the log directory.
- Add Windows UI automation for settings navigation, theme changes, settings persistence failure feedback, and the dedicated Preferences dialog.
- Add coverage for ISO2GOD tab/comma-delimited imports, CSV header detection, cached offline lookup, refresh validation, and preservation of the last good lists.
- Add x360db diagnostics and metadata redirect tests, including HTTP failures and rejection of untrusted redirect targets.
- Test bounded HTTP retries, Retry-After, cancellation, sanitized network logging, x360db metadata reuse, concurrent cover-list coalescing, archive probe concurrency, first-working-image selection, and per-provider timing summaries.
- Add regression coverage for duplicate screenshot merging and existing-slot preservation.
- Exercise screenshot-provider orchestration with deterministic fixtures, including archive failures, duplicate images across provider results and existing slots, partial download failures, provider-local timeouts, and caller cancellation.
- Exercise the published executable's metadata preview and selected-field batch update workflow with local provider fixtures.
- Exercise database navigation with cancel, discard, and save decisions, plus recovery when a previously selected GameData path becomes unavailable.
- Add write-recovery tests for missing and malformed database sources, temporary-file cleanup, interrupted asset promotion, and SQLite batch-write rollback with a verified restorable backup.

> This section describes unreleased work on the 1.0.0 candidate branch. The project version remains 0.9.5 until the owner approves the release process.

## 0.9.5

### Improved
- Bundle the Original Xbox and Xbox 360 game lists for immediate offline Title ID-to-name resolution. Only IDs missing from both lists use online name providers.
- Retrieve Xbox 360 in-game screenshots from the x360db Title ID gallery and the legacy Xbox Marketplace image CDN before using IGDB as a fallback.
- Validate screenshot records and decode every downloaded image before reporting it as available or saving it.
- Add Original Xbox icon, background, and screenshot retrieval using MobCat's exact Title ID archive. Keep Original Xbox lookups separate from the Xbox 360 provider pipeline.
- Replace the separate Icon, Banner, and Background actions with one asynchronous Download All Artwork operation. Keep valid cached slots, preserve successful slots when another download fails, and report partial results accurately.
- Match screenshot records using exact platform IDs and provider-backed title aliases. Prompt when the same Title ID appears in both console archives.

### Fixed
- Prevent false screenshot-success messages when providers return no screenshot records or when image downloads contain HTML, invalid bytes, or broken responses.
- Validate screenshot redirects and keep marketplace image requests on the trusted Xbox CDN.
- Keep the screenshot and artwork previews refreshed after successful saves without creating empty asset files for unavailable provider results.
- Standardize GroupBox content padding and margins across the light and dark themes.

### Providers and limitations
- Original Xbox banner images remain unavailable from the verified MobCat archive. Aurorix reports the missing banner instead of substituting a cover scan or XBE title image.
- Original Xbox background and screenshot coverage varies by Title ID. GTA: San Andreas currently has a verified icon entry but no verified background or in-game screenshot entries in the checked MobCat archive.
- IGDB screenshot fallback requires a Twitch Client ID and Client Secret. Provider image rights remain with their respective owners.

### Testing
- Add unit coverage for screenshot URL matching, platform filtering, invalid HTTP-200 image responses, redirect restrictions, Original Xbox asset paths, and gallery enumeration.
- Add UI coverage for the single Download All Artwork action, partial failures, cache reuse, and screenshot validation.
- Add live provider smoke tests for GTA V, Halo 3, Forza Motorsport 4, Halo: Combat Evolved, Fable, Project Gotham Racing, and Grand Theft Auto: San Andreas.

## 0.9.4

### Fixed
- Apply the exact metadata values and database rows confirmed in the preview. Reject stale single-game and batch previews with optimistic concurrency checks instead of overwriting changes made after preview.
- Make batch metadata updates atomic. If a row becomes stale or an update fails, roll back earlier changes in the same batch and preserve the original database values.
- Detect SQLite `WITHOUT ROWID` tables using SQLite schema metadata and report them as unsupported instead of attempting an unsafe row update.
- Validate Original Xbox synopsis workbook archives and decompressed worksheet XML, including ZIP entry counts and aggregate size limits, before parsing or caching.
- Improve diagnostics for invalid Original Xbox metadata downloads and preserve previously validated cached workbook data when a refresh fails.
- Report artwork import results accurately when no destination folder was saved, and distinguish zero, one, and multiple successful saves.

### Improved
- Return accurate row counts for confirmed metadata preview writes, including duplicate Title IDs and batch operations.
- Expand regression coverage for stale metadata previews, transaction rollback, unsupported SQLite schemas, workbook limits, invalid provider responses, and artwork save status.

### Build and testing
- Compress the self-contained Windows executable. The measured CI artifact is approximately 58.5 MB, compared with approximately 132.5 MB for v0.9.3.
- Document the published Windows asset as `Aurorix-win-x64.exe`.

## 0.9.3

### Fixed
- Fixed XboxUnity cover downloads when the provider returns malformed single-slash HTTP redirects. Redirects are normalized safely, including redirects to external image hosts.
- Restored cover artwork display in both the main interface and the game sidebar.

### Improved
- Improved game scanning to resolve recognizable names for Xbox 360 and Original Xbox titles.
- Kept Title IDs visible alongside resolved game names and sorted the game list alphabetically by title.
- Improved offline scan behavior so local discovery remains usable when online metadata providers fail.
- Improved provider fallback and error handling for online title and artwork lookups.

### Build and testing
- Windows releases are now distributed as a single self-contained `Aurorix-win-x64.exe`. No .NET installation or supporting files are required.
- Added live Windows coverage that downloads and decodes real XboxUnity cover images.
- Expanded automated coverage for game scanning, provider fallback, and artwork handling.


Aurorix is in **beta**. Releases stay within the 0.9.x version series until the first
stable release, 1.0.0. Y = features and bug fixes, Z = tiny tweaks.

## 0.9.2
- Harden online artwork requests and downloads. Validate provider inputs and prevent downloads from overwriting damaged local assets.
- Improve asset parsing reliability with partial-read handling and stricter BC3 dimension and buffer-length validation.
- Validate Title IDs before database updates to prevent invalid identifiers from reaching SQLite operations.
- Add deterministic Windows UI automation coverage for Online Assets and artwork import workflows.
- Update NuGet test and SQLite dependencies, along with GitHub Actions used for checkout, .NET setup, and artifact handling.

## 0.9.1
- Move the Windows application, tests, and CI to .NET 10 LTS. Update Microsoft.Data.Sqlite to
  10.0.16 and SkiaSharp to the maintained 4.x release line. Bound Original Xbox metadata
  response-body reads by the configured HTTP timeout.
- Improve Original Xbox metadata matching by normalizing leading articles, merging non-empty
  provider values, and using x360db when important fields are missing.
- Report batch metadata provider failures separately from confirmed games that were not found.
- Validate Original Xbox SQLite and synopsis workbook downloads before caching them. Preserve a
  previously validated cache when refresh fails, and reuse the parsed synopsis index across
  lookups.
- Fix BC3 alpha decoding in six-alpha mode and improve color endpoint selection using RGB
  covariance. Add regression tests for codec sizing, color precision, alpha gradients, row stride,
  and principal-axis edge cases.
- Move the content.db editor implementation into a separate MainForm partial class without
  changing its behavior.

## 0.9.0
- Harden artwork and database writes. Preserve unchanged artwork slots, validate texture headers,
  use unique temporary files, and flush completed asset saves to disk.
- Protect SQLite edits with quoted identifiers, stale-row checks, and automatic backups created
  through SQLite's backup API.
- Make settings writes atomic and improve splash-screen shutdown handling.
- Add more precise Title ID and IGDB input validation, and avoid assigning approximate XboxUnity
  search results to the wrong game.
- Improve storage error messages with recovery guidance for disconnected drives, missing paths,
  access failures, locked files, and damaged or unsupported data.
- Improve metadata previews by identifying the actual SQLite row IDs affected, including duplicate
  Title IDs across the relevant tables.
- Build and execute the Original Xbox metadata integration smoke tests in CI. Keep default
  workflow token permissions read-only and isolate release publishing in a write-enabled job.
- Rename the automated test projects and folders to Aurorix and refresh the project documentation.

## 0.8.1
- Fix Original Xbox synopsis matching for regional title suffixes and alternate title/name headers.
  Matching entries across workbook worksheets are merged so a sparse regional row cannot hide
  description, developer, or release-date data from another region.
- Batch and single-game metadata now merge partial Original Xbox results with x360db fallbacks.
- Map x360db's average `user_rating` to Aurora's `LiveRating` field when valid. Add guarded
  support for `LiveRaters` when a future provider supplies a count. Current x360db data does not
  include that count, so existing `LiveRaters` values are preserved.
- Detect optional rating columns before querying or updating them, and add SQLite tests for both
  single-game and batch rating updates.

## 0.8.0
- Online Assets tab simplified: fewer buttons, shorter labels, and one status line that says what
  just happened (and wraps instead of getting cut off). Sections are now labelled Covers
  (XboxUnity), Artwork and info (x360db) and Screenshots (IGDB); hover a button for a short
  explanation.
- New one-click **Get Background, Icon + Banner**: downloads all three from x360db for the
  current game and saves them. If x360db has no icon, XboxUnity's icon is used.
- Removed the x360db Boxart option (its covers are poor; use the XboxUnity covers).
- Removed buttons that duplicated other features: "Fetch + Save Icon" (now part of the one-click
  button), "Preview Metadata" (Apply Metadata already shows every change before writing) and
  the "IGDB Credentials..." button (still available under Settings).

## 0.7.0
- New **Batch Apply Metadata (All Games)** button (next to Batch Download All Artwork). It looks
  up every game in your content.db on x360db and shows one list of everything that would change
  (title, description, publisher, developer, release date). Nothing is written until you click
  Apply. Before writing, the app saves a backup copy of content.db next to it
  (`content.backup-<date>-<time>.db`), then writes all changes in one go, so a failure part-way
  leaves the database untouched. Same rules as the single-game version: only existing games,
  never blanks a field, never touches GenreFlag or LiveRating.
- Added automated tests for the new database code; GitHub runs them on every build.

## 0.6.0
- Fixed artwork from one game ending up in another: on the Icon/Banner and Screenshots tabs the
  app now re-reads the file for the currently selected game before every replace.
- A half-written or damaged `.asset` file (for example after pulling the USB drive mid-save) no
  longer blocks you. It opens as empty, the app says so, and replacing an image repairs it.
  Screenshots that were already saved completely are kept.
- Saving now writes to a temporary file first and swaps it in, so an interrupted save can no
  longer leave a broken `.asset` behind. A leftover `.tmp` file is harmless and is cleaned up
  on the next save.
- Images wider or taller than 8,192 pixels are refused with a clear message instead of being
  saved at the wrong size.

## 0.5.0 (first release published from this GitHub repository)
- Fixed wrong colors in image compression where two very different colors meet (sharp edges of
  logos/text could lose one of the colors).

## 0.4.0
- Fixed "SQLite Error 10: disk I/O error" when loading content.db after removing and re-inserting
  the USB drive (the app was reusing a stale connection to the old drive).

## 0.3.0
- Fixed the Database tab's "Save Changes" failing with "Column 'Id' does not belong to table ..."
  Saving now also writes only the cells you edited, not the whole row.

## Before 0.3.0
- Releases up to this point were numbered 7.x. They were renumbered to the 0.x beta scheme at
  0.6.0: old 7.3.0 = 0.3.0, 7.4.0 = 0.4.0, 7.5.0 = 0.5.0, 7.6.0 = 0.6.0. An experimental
  visual redesign that was numbered 8.0.0 was never released. See `docs/DEVELOPER_NOTES.md` for
  the feature rundown and the hardware-confirmed texture fixes.
