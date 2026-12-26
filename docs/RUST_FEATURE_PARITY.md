# Rust and C# feature parity

The C# WinForms application on `main` remains the production implementation. The Rust rewrite is a parallel implementation and must not replace the C# release until the required workflows below are implemented, tested, and reviewed.

Status values: **Complete**, **Partial**, **Missing**, or **Not verified**.

| Capability | C# production app | Rust rewrite | Required work / evidence |
|---|---|---|---|
| Aurora asset parsing and writing | Complete | Complete | Maintain shared-format regression fixtures and malformed-file tests. |
| BC3 encode/decode and Xbox 360 endian/pitch handling | Complete | Partial | Keep cross-implementation fixtures and validate Rust-generated output on physical Xbox 360 hardware. The recorded six-image hardware test used the C# production build. |
| Single-file asset editing | Complete | Complete | Verify save-copy behavior and source preservation. |
| Asset save and save-copy safeguards | Complete | Partial | Rust rejects source-overwrite, symlink and read-only destinations; stages and syncs output, atomically replaces the destination, and preserves an existing destination as a unique byte-exact backup. Failure-path tests cover interrupted writes and permission errors. |
| Image import validation and conversion | Complete | Partial | Rust validates the C# 128 MiB encoded-size, 8192-pixel side, and 32 MiB pixel-count limits before full decode; supports PNG/JPEG/BMP/GIF/WebP; adds centered 900×600 transparent-canvas cover resize and BC3/ARGB selection. CI and cross-implementation pixel fixtures remain. |
| GameData discovery and title resolution | Complete | Partial | #169 adds folder browsing, two-layout drive discovery, validation, path persistence, and offline scanning. #170 adds bounded background lookup, x360db → MobCat → XboxUnity fallback, Unknown Title fallback, and deterministic sorting. Multi-install artwork operations are tracked by #171, with UI automation still outstanding. |
| Multi-folder artwork updates | Complete | Partial | #171 adds a selectable per-install target list and confirmation summary, per-install outcomes, all-target staging, recovery snapshots, destination conflict checks, cooperative cancellation, and rollback. Full desktop UI automation remains in #185. |
| Cover/Boxart, Background, Icon, Banner, and Screenshots | Complete | Partial (slot model and preview targeting implemented; full workflow parity remains incomplete) | Preserve C# slot indices, hide the reserved slot, map each provider to its intended slot, and invalidate previews/download results when the asset or selection changes. `production_mapping_fixture_covers_every_selectable_slot`, `screenshot_slots_are_exactly_indices_five_through_twenty_four`, and `preview_stamp_rejects_stale_asset_generations_and_slot_switches`, and app test `rejects_result_after_artwork_slot_selection_invalidates_generation`; fixture: `rust/crates/aurora-core/tests/fixtures/artwork_slot_mapping.json`. C# reference: `AuroraAssetTool/AssetFormat/AssetEnums.cs`, `AuroraAssetTool/AssetFormat/AssetFile.cs` (`IndexForType` and screenshot index conversion), and `AuroraAssetTool/Forms/MainForm.cs` on `main`. Rust still uses one asset editor rather than separate C# artwork tabs; desktop UI automation remains outstanding. |
| Online artwork providers | Complete | Partial | #175 adds XboxUnity cover search/download, redirect validation, archive fallback and image probing. #176 adds x360db field parity and IGDB image-size/download validation. #177 adds shared bounded retries, response limits, and cooperative cancellation. |
| Original Xbox metadata | Complete | Partial | #178 implements MobCat lookup, synopsis workbook acquisition/validation/cache, and exact-title matching. #179 still needs metadata preview/apply and the content.db merge workflow. |
| Metadata preview and batch apply | Complete | Partial | Match preview semantics, batch behavior, conflict detection, and backup guarantees. |
| SQLite table browsing and editing | Complete | Partial | Match type preservation, row targeting, optimistic concurrency, and unsupported-schema handling. |
| Database backup and recovery | Complete | Partial | Verify consistent backups including committed WAL content and safe restore behavior. |
| Persistent application settings | Complete | Partial | Persist preferences safely and protect credentials with platform-appropriate secure storage. |
| Unsaved-change protection | Complete | Partial | Cover asset, database, and application close/navigation transitions. |
| Error reporting and cancellation | Complete | Partial | #177 adds bounded GET retries, Retry-After delta-seconds and HTTP-date handling, strict HTTPS/loopback URL validation, response byte caps, finite timeouts, and cancellation-aware backoff/provider workers. Blocking HTTP cannot interrupt an in-flight socket immediately. |
| Automated core tests | Complete | Complete | Maintain regression coverage for every implemented parity item across supported CI platforms. |
| Desktop UI automation | Complete | Partial | #185 adds a headless egui interaction harness for tab navigation, asset slot switching, preview invalidation, disabled actions, and GameData scanning. Provider search, image import/save, database editing and metadata apply, settings, multi-install workflows, and unsaved-change prompts still need end-to-end coverage. |
| Release packaging and upgrade safety | Complete | Not verified | Define Rust package identity, versioning, release workflow, and prevent legacy C# publishing from this branch. |

## Desktop UI automation (#185)

- C# references: `tests/Aurorix.UiTests/MainWindowSmokeTests.cs`, `ArtworkWorkflowTests.cs`, `DatabaseWorkflowTests.cs`, `OnlineAssetsWorkflowTests.cs`, and `RemainingArtworkWorkflowTests.cs` on `main`. These cover launch/navigation, artwork import and save, database edits, provider search, and the remaining artwork slots.
- Rust harness: `rust/crates/aurora-app/src/main.rs` renders the production egui UI through a headless `egui::Context`, records real widget response rectangles in test builds, and sends pointer events through the same widgets.
- Current automated interactions: switching between Asset editor and content.db; verifying import/save and metadata actions are disabled without their prerequisites; selecting Background and checking preview-generation invalidation; scanning a temporary GameData folder and checking the visible title list.
- Remaining coverage: provider search against a local fixture server; image import, preview, and save-copy workflows; database table edits and metadata preview/apply with recovery backup; persistent settings; multi-install artwork confirmation/cancellation; and unsaved-change navigation/close prompts. Keep this issue open until these workflows have passing UI-level tests and the results are reviewed.

## Issue #171 verification record

- C# reference: `AuroraAssetTool/Forms/MainForm.cs` on `main`. `FindAllGameFolders` (around lines 1082-1117) finds every install for a Title ID. `SaveToAllGameFolders` and `SaveImagesToFolders` (around lines 1120-1188) save changed slots to every matching folder. `UseCurrentSlideAsync`, `FetchIgdbScreenshotsAsync`, and `FetchAllX360DbArtworkAsync` (around lines 2019-2378) capture target directories before network awaits and report individual write failures.
- Rust implementation: `rust/crates/aurora-app/src/game_data_artwork.rs` plans all matching targets, lets users include or exclude individual installs, rejects symlink destinations, validates existing assets, snapshots existing files before deriving staged output, copies only requested encoded slots, stages every output, rechecks destination contents, atomically commits, and rolls back committed installs after cancellation or a commit failure.
- Rust UI: the GameData title list lets the user select a title, review every target directory and occupied slot, apply the selected asset slot to all installs, request cancellation, and inspect per-install outcomes.
- Focused tests: duplicate-install planning and occupied-slot reporting; selected-target-only updates with byte-exact preservation of excluded installs; no-target selection rejection; symlink destination rejection; preserving unrelated target slots; preserving the source asset and unrelated files; rejecting damaged destinations; detecting target-list changes and removed installs; cancellation before writes; rollback of both existing and newly created targets; and C# filename-prefix mapping for Cover, Background, Icon/Banner, and Screenshots.
- Safety behavior: the operation does not copy one install's full asset over another. Each install's existing asset is loaded independently, and only the requested encoded texture slot is replaced. All outputs and backups are staged before the first destination change. A destination changed after preflight is not overwritten.
- Remaining verification: CI on the stacked branch and review of the complete GameData workflow. Hardware validation is not required for this filesystem-only issue.

## XboxUnity provider parity (#175)

- C# reference: `AuroraAssetTool/AssetFormat/XboxUnityClient.cs` on `main`. `GetCoversAsync` queries `CoverInfo.php`, validates string/numeric cover IDs, parses rating/official/uploader/size/date, and caps results at 100. `GetCoversWithFallbackAsync` probes the first XboxUnity image before falling back to the Internet Archive dump and moves the first working archive image to the top. `GetArchiveCoversAsync` validates title directory links and caps archive variants at 100.
- C# download and redirect behavior: `DownloadCoverAsync`, `DownloadIconAsync`, `SendGetFollowingRedirectsAsync`, `NormalizeRedirectLocation`, and `IsAllowedRedirect` validate cover IDs and sizes, reject HTML/JSON/empty image responses, repair malformed one-slash HTTP redirects, limit redirect count to five, and restrict redirects to the originating provider or the trusted `archive.org` subdomain family. `HttpContentReader.ReadLimitedAsync` enforces the 4 MiB JSON and 32 MiB artwork limits.
- Rust implementation: `rust/crates/aurora-core/src/online.rs` exposes `CoverInfo`, `get_covers`, `get_archive_covers`, `download_cover`, `download_cover_by_id`, `download_icon`, `lookup_title_name`, and `get_covers_with_fallback`. Requests use HTTPS production endpoints, bounded responses, explicit redirect handling, strict provider/archive host checks, and image decoding before accepting a fallback cover.
- Automated mock-server and unit tests cover capped results, numeric/string cover IDs, invalid ID rejection before network access, malformed archive directory entries, archive result limits, content-type rejection, cover request construction, untrusted redirects, malformed redirect normalization, and fallback to a verified archive image.
- Intentional implementation difference: the Rust client is synchronous and relies on its bounded request timeout. UI cancellation currently discards stale worker results rather than aborting an in-flight blocking socket operation. Shared cancellation/retry behavior is tracked by #177.
- Remaining: run cross-platform CI, add opt-in live smoke tests, and finish parity review with the UI integration in the Rust artwork tab.


## x360db and IGDB provider parity (#176)

- C# references: `AuroraAssetTool/AssetFormat/X360DbClient.cs`, `IgdbClient.cs`, `HttpContentReader.cs` and their fixtures in `tests/Aurorix.Tests/X360DbClientTests.cs`, `IgdbClientTests.cs`, and `HttpContentReaderTests.cs` on `main`.
- x360db Rust implementation in `rust/crates/aurora-core/src/online.rs` supports normalized eight-character hexadecimal Title IDs with optional `0x`, primary GitHub Pages plus raw-GitHub fallback, schema validation, and fields for full title, description, genre, developer, publisher, release date, user rating, and all four artwork URLs. Artwork downloads try the static x360db path before a validated Xbox CDN URL. The CDN policy upgrades ordinary HTTP/default port to HTTPS and rejects untrusted hosts, credentials, and custom ports.
- IGDB Rust implementation uses Twitch Client Credentials, caches the access token in memory until its expiry safety window, sends the Client ID and Bearer token in headers, normalizes/escapes the search name, filters to Xbox 360 platform 12, returns screenshots only from the first exact case-insensitive game-name match, and validates image IDs and size path components before downloading.
- #176 adds the missing x360db `user_rating` field and its schema validation, filters invalid IGDB image IDs, supports explicit IGDB image sizes as in C# `DownloadImageAsync`, checks image content type and rejects empty image downloads.
- Focused tests cover complete x360db field mapping, invalid metadata shapes, primary/fallback behavior on malformed JSON, schema errors, timeout, redirect rejection, exact IGDB match selection, title-name ambiguity, query escaping, result limits, and invalid image path components.
- Mock-server tests inject token, games, and image endpoints and cover successful requests, token/search HTTP failures, successful no-result responses, non-image content, and empty image downloads.
- Remaining: verify the complete CI matrix and finish UI integration and credential settings through #183.
- Intentional difference for owner review: IGDB provider credentials are passed into the Rust client and held in memory. Secure persistence and UI credential management are tracked in #183. The client does not write credentials to disk.


## Asset save and copy safeguards (#174)

- C# reference: `AuroraAssetTool/AssetFormat/AssetFile.cs` `Save(string path)` (around lines 501-516) writes to a unique temporary file beside the target and then replaces the destination. `AuroraAssetTool/Forms/MainForm.cs` `SaveImagesToFolders` (around lines 1179-1195) preflights every matching destination before copying changed slots into each destination's own asset file.
- Rust Save copy now routes through `atomic_save_asset_copy` in `rust/crates/aurora-app/src/main.rs`. It writes to a uniquely-created sibling temp file, flushes and syncs it, blocks attempts to overwrite the loaded source, rejects symlinks, non-regular and read-only destinations, and checks that the target did not change during staging.
- When overwriting an existing destination, Rust saves a unique `.bak` recovery copy and byte-verifies it before atomic replacement. The backup remains after a successful replacement. New files do not create unnecessary backups.
- Tests cover source preservation, byte-exact destination backup, new-file copy behavior, interrupted writer cleanup, source-overwrite rejection, read-only files, and read-only destination folders on Unix.
- Intentional difference: Rust keeps an extra recovery copy for an overwritten Save copy destination. C#'s single-file save uses atomic temp-and-replace but does not retain an old-destination backup. Rust's backup is additive and does not change the original source asset.
- Remaining verification: CI on the stacked feature branch and review of filesystem behavior across Windows, Linux, and macOS.

## Image import validation and conversion (#173)

- C# reference: `AuroraAssetTool/AssetFormat/ImageIO.cs` on `main`. It accepts PNG, JPG/JPEG, BMP, WebP and GIF; checks the 128 MiB encoded-size, 8192-pixel per-side and 32 Mi-pixel limits before decode; inspects bytes with SkiaSharp; and uses `ResizeToFit` for the 900×600 cover canvas.
- Rust implementation: `rust/crates/aurora-core/src/image_input.rs` now explicitly enables the same five decoder families (six filename extensions), validates encoded size and header dimensions before pixel decode, exposes the same extension allow-list, and implements transparent centered cover resizing.
- The app exposes an Auto-resize cover art option and applies it to imported slot 2 images. BC3 and uncompressed ARGB remain selectable and route into the same asset encoder.
- Tests cover all supported encoded formats, case-insensitive extension validation, corrupted image bytes, forged dimensions, encoded-size overflow, exact dimension/pixel-count boundaries, and wide/tall cover-resize geometry and transparency.
- Intentional difference for owner review: the C# implementation uses SkiaSharp for decoding and GDI+ HighQualityBicubic for resizing. Rust uses the `image` crate and its Catmull-Rom bicubic-style filter. The geometry, dimensions, alpha padding, and size limits match, but codec output and resampled pixels are not guaranteed byte-identical. Import does not claim pixel-identical conversion.
- Remaining verification: run CI on supported platforms and add differential fixtures generated by the C# build for pixel-level regression.

## Issue #171 verification record

- C# reference: `AuroraAssetTool/Forms/MainForm.cs` on `main`. `FindAllGameFolders` (around lines 1082-1117) finds every install for a Title ID. `SaveToAllGameFolders` and `SaveImagesToFolders` (around lines 1120-1188) save changed slots to every matching folder. `UseCurrentSlideAsync`, `FetchIgdbScreenshotsAsync`, and `FetchAllX360DbArtworkAsync` (around lines 2019-2378) capture target directories before network awaits and report individual write failures.
- Rust implementation: `rust/crates/aurora-app/src/game_data_artwork.rs` plans all matching targets, lets users include or exclude individual installs, rejects symlink destinations, validates existing assets, snapshots existing files before deriving staged output, copies only requested encoded slots, stages every output, rechecks destination contents, atomically commits, and rolls back committed installs after cancellation or a commit failure.
- Rust UI: the GameData title list lets the user select a title, review every target directory and occupied slot, apply the selected asset slot to all installs, request cancellation, and inspect per-install outcomes.
- Focused tests: duplicate-install planning and occupied-slot reporting; selected-target-only updates with byte-exact preservation of excluded installs; no-target selection rejection; symlink destination rejection; preserving unrelated target slots; preserving the source asset and unrelated files; rejecting damaged destinations; detecting target-list changes and removed installs; cancellation before writes; rollback of both existing and newly created targets; and C# filename-prefix mapping for Cover, Background, Icon/Banner, and Screenshots.
- Safety behavior: the operation does not copy one install's full asset over another. Each install's existing asset is loaded independently, and only the requested encoded texture slot is replaced. All outputs and backups are staged before the first destination change. A destination changed after preflight is not overwritten.
- Remaining verification: CI on the stacked branch and review of the complete GameData workflow. Hardware validation is not required for this filesystem-only issue.

## x360db and IGDB provider parity (#176)

- C# references: `AuroraAssetTool/AssetFormat/X360DbClient.cs`, `IgdbClient.cs`, `HttpContentReader.cs` and their fixtures in `tests/Aurorix.Tests/X360DbClientTests.cs`, `IgdbClientTests.cs`, and `HttpContentReaderTests.cs` on `main`.
- x360db Rust implementation in `rust/crates/aurora-core/src/online.rs` supports normalized eight-character hexadecimal Title IDs with optional `0x`, primary GitHub Pages plus raw-GitHub fallback, schema validation, and fields for full title, description, genre, developer, publisher, release date, user rating, and all four artwork URLs. Artwork downloads try the static x360db path before a validated Xbox CDN URL. The CDN policy upgrades ordinary HTTP/default port to HTTPS and rejects untrusted hosts, credentials, and custom ports.
- IGDB Rust implementation uses Twitch Client Credentials, caches the access token in memory until its expiry safety window, sends the Client ID and Bearer token in headers, normalizes/escapes the search name, filters to Xbox 360 platform 12, returns screenshots only from the first exact case-insensitive game-name match, and validates image IDs and size path components before downloading.
- #176 adds the missing x360db `user_rating` field and its schema validation, filters invalid IGDB image IDs, supports explicit IGDB image sizes as in C# `DownloadImageAsync`, checks image content type and rejects empty image downloads.
- Focused tests cover complete x360db field mapping, invalid metadata shapes, primary/fallback behavior on malformed JSON, schema errors, timeout, redirect rejection, exact IGDB match selection, title-name ambiguity, query escaping, result limits, and invalid image path components.
- Mock-server tests inject token, games, and image endpoints and cover successful requests, token/search HTTP failures, successful no-result responses, non-image content, and empty image downloads.
- Remaining: verify the complete CI matrix and finish UI integration and credential settings through #183.
- Intentional difference for owner review: IGDB provider credentials are passed into the Rust client and held in memory. Secure persistence and UI credential management are tracked in #183. The client does not write credentials to disk.



## Original Xbox metadata ingestion (#178)

Implementation: `rust/crates/aurora-core/src/original_xbox/`. C# reference on `main`: `AuroraAssetTool/AssetFormat/OriginalXboxMetadataClient.cs`, `AuroraAssetTool/AssetFormat/HttpContentReader.cs`, `tests/Aurorix.Tests/OriginalXboxMetadataClientTests.cs`.

Matching C# behavior:

- Same two sources. MobCat supplies the name and fallback publisher; the workbook is matched only on the exact normalized title. An unknown Title ID does not request the workbook.
- 7-day freshness, 64 MiB download limit, two attempts for transport errors, timeouts, 408/425/429/5xx and invalid content, `Retry-After` capped at 30 s, expired-cache fallback that never hides cancellation.
- Workbook limits of 1,024 ZIP entries, 32 MiB per XML part and 128 MiB total, DTDs rejected, internal worksheet relationships only.

Intentional differences, for project-owner approval:

1. A workbook must have a worksheet with title, overview/synopsis, publisher, developer, release date and genre columns, and contain at least one game. C# accepts any structurally valid workbook and leaves unmatched fields empty.
2. A MobCat download must have the expected table and columns before it replaces the cache. C# checks them only at lookup time.
3. Cached files have a SHA-256 record; a file changed after download is treated as invalid. Upstream publishes no checksums, so this does not authenticate the provider.
4. Redirects are followed only within the same scheme, host and port. C# follows the `HttpClient` default.
5. A cache timestamp in the future counts as expired. A blank MobCat publisher counts as absent.
6. The cache is `<local data>/Aurorix/MetadataCache`, separate from the C# cache.
7. Title IDs accept one `0x` prefix (the existing Rust rule).

Verification:

- 28 tests in `original_xbox/tests.rs`, with fixtures in `rust/crates/aurora-core/tests/fixtures/original_xbox/` (invented data; regenerate with `generate.py`) covering valid, changed-schema, corrupt, oversized and stale-cache cases.
- One-off comparison on the real upstream workbook (350,670 bytes, downloaded 2026-12-25): the unmodified C# parser and title normalization and the Rust lookup returned identical cleaned name, description, publisher, developer, release date and genre for all 1,070 rows. SQLite was stubbed on the C# side and the MobCat database was generated from the workbook rows.

Limitations:

- The real MobCat database was unreachable from the development environment, so its schema follows the C# reader and has not been exercised against the live file.
- The workbook also has a `titleid` column. Neither implementation uses it.
- `release_date` is returned as stored (for example `26 Mar 2002`); C# normalizes it when applying, which belongs to #179.

## Issue #172 verification record

- C# slot mapping: Icon 0, Banner 1, Boxart/Cover 2, reserved Slot 3 (not selectable), Background 4, Screenshot 1-20 at indices 5-24.
- x360db artwork uses the provider's explicit Icon/Banner/Boxart/Background destination mapping. XboxUnity icon downloads target Icon. IGDB screenshot downloads target a selected screenshot slot, or the first empty screenshot slot when a non-screenshot slot is selected.
- Invalid screenshot numbers are rejected by `ArtworkSlot::screenshot`; directly constructed out-of-range screenshot variants map to the reserved index rather than aliasing Background or another valid artwork slot.
- Slot changes increment the artwork generation and clear/reload the preview. In-flight artwork results are accepted only for the same asset generation, Title ID, game name (when applicable), and selected destination slot.
- Automated mapping and preview-token tests are listed above. CI run links are pending the branch workflow.
- Intentional difference: this change implements slot and preview correctness only. The Rust app still lacks the C# multi-tab/GameData folder workflow and desktop UI automation.

## Shared HTTP policy and cancellation (#177)

- Shared implementation: `rust/crates/aurora-core/src/http_policy.rs`. It builds blocking clients with explicit connect and total request timeouts, disables automatic redirects, validates URLs before network access, and applies a bounded retry policy to GET requests.
- Retry classification includes connection/timeout errors and HTTP 408, 425, 429, 500, 502, 503, and 504. Retries are capped at five attempts, use exponential backoff with a configurable maximum, and honor numeric `Retry-After` values only up to that same cap. Non-transient 4xx responses are not retried.
- Response reading checks Content-Length and also streams at most limit+1 bytes, so a missing or incorrect length header cannot bypass the cap. Provider metadata and artwork use their existing 4 MiB / 32 MiB limits.
- Provider URLs must be HTTPS. HTTP and custom ports are only accepted for loopback test fixtures. Embedded credentials are rejected. Automatic redirects remain disabled so each provider has to validate redirect targets with its own allow-list.
- `CancellationFlag` can wrap the same atomic state used by the app worker. x360db JSON/artwork retrieval, IGDB image GETs, and XboxUnity icon/title GETs check cancellation before each attempt and during retry waits. IGDB token/search POSTs check cancellation before and after the bounded request.
- Tests cover transient status classification, retry attempt caps, exponential backoff, cancellation during backoff, response-size overflow without relying on Content-Length, redirect non-following, HTTPS/loopback URL validation, and ensuring transport errors do not leak query-string secrets.
- Intentional transport limitation: these clients use `reqwest::blocking`. Cancellation is immediate before a request and during backoff, and is checked immediately after an in-flight request completes. It cannot abort a socket already in progress. The request has a finite timeout, which bounds this delay. Replacing the blocking transport with an async cancellable client remains required for strict mid-flight cancellation parity.
- Provider-specific redirect allow-lists remain in each provider client. #175 contains the XboxUnity cover/archive redirect checks. Retrying POST operations is deliberately excluded to avoid replaying non-idempotent requests.


## Release readiness gate

Do not promote Rust to the production release path until all required user-facing workflows are complete or explicitly approved as intentional differences, core tests pass on every supported platform, desktop UI automation covers critical workflows, shared asset/database fixtures pass, release packaging and update behavior are verified, and the project owner approves the transition.

The C# application remains the supported release while this checklist is incomplete.
