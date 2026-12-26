# Rust and C# feature parity

The C# WinForms application on `main` remains the production implementation. The Rust rewrite is a parallel implementation and must not replace the C# release until the required workflows below are implemented, tested, and reviewed.

Status values: **Complete**, **Partial**, **Missing**, or **Not verified**.

| Capability | C# production app | Rust rewrite | Required work / evidence |
|---|---|---|---|
| Aurora asset parsing and writing | Complete | Complete | Maintain shared-format regression fixtures and malformed-file tests. |
| BC3 encode/decode and Xbox 360 endian/pitch handling | Complete | Partial | Keep cross-implementation fixtures and validate Rust-generated output on physical Xbox 360 hardware. The recorded six-image hardware test used the C# production build. |
| Single-file asset editing | Complete | Complete | Verify save-copy behavior and source preservation. |
| GameData discovery and title resolution | Complete | Partial | #169 adds folder browsing, two-layout drive discovery, validation, path persistence, and offline scanning. #170 adds bounded background lookup, x360db → MobCat → XboxUnity fallback, Unknown Title fallback, and deterministic sorting. #171 adds staged multi-install artwork updates, per-install reporting and rollback. UI automation remains #185. |
| Multi-folder artwork updates | Complete | Partial | #171 adds target selection and summary, per-install outcomes, all-target staging, recovery copies, destination conflict checks, cooperative cancellation, and rollback. Full desktop UI automation remains #185. |
| Cover, Background, Icon/Banner, Screenshots | Complete | Partial | Implement all workflows, slot selection, preview invalidation, and save behavior. |
| Online artwork providers | Complete | Partial | Match provider coverage, redirect validation, response limits, cancellation, and fallback behavior. |
| Original Xbox metadata | Complete | Partial | #178 implements MobCat lookup and synopsis workbook acquisition/validation/cache. #179 adds original-first metadata merge, x360db LiveRating fallback, exact-preview transactional apply across matching ContentItems/DvdCache rows, and stale-preview rejection. Full UI automation remains #185. |
| Metadata preview and batch apply | Complete | Partial | #179 adds exact-preview single-title transactional apply. #180 adds all-Title-ID enumeration, Original Xbox/x360db batch lookup, selectable fields, per-title before/after previews, backup and per-title stale-conflict results. Rust commits each title separately to report partial outcomes; C# uses one transaction for the entire batch. |
| SQLite table browsing and editing | Complete | Partial | Rust preserves SQLite storage classes, edits only changed cells by rowid, checks optimistic concurrency, supports rowid tables with composite/no primary keys, rejects WITHOUT ROWID, and detects schema changes before writes. #181 adds regression fixtures; UI automation remains #185. |
| Database backup and recovery | Complete | Partial | #182 adds collision-safe exclusive backups, quick_check verification, active-WAL snapshot coverage, read-only backup validation, restore with a retained pre-restore rollback copy, and source immutability checks. CI and failure-path UI automation remain. |
| Persistent application settings | Complete | Partial | #183 adds versioned atomic preferences, private Unix config permissions, C# settings migration, persisted theme/resize/compression/provider ID, and OS credential-vault storage for IGDB secrets. Credential-store/UI failure automation remains. |
| Unsaved-change protection | Complete | Partial | #184 adds save/discard/cancel guards for asset, database, metadata and batch-preview drafts across tab, asset, database, GameData-root, table/page and close transitions. Batch navigation requests cancellation and waits for a final report. Cross-platform UI automation remains #185. |
| Error reporting and cancellation | Complete | Partial | Match actionable errors, bounded retries, cancellation, and accurate UI status. |
| Automated core tests | Complete | Complete | Maintain regression coverage for every implemented parity item across supported CI platforms. |
| Desktop UI automation | Complete | Partial | #185 adds a headless egui harness that renders the real application panels and drives widgets with synthetic pointer events. It covers GameData scan/title display, asset import/preview/save-copy, settings, database editing, metadata preview/apply, batch apply, IGDB credential validation and unsaved-change prompts. Native-window automation and successful live-provider flows remain. |
| Release packaging and upgrade safety | Complete | Not verified | Define Rust package identity, versioning, release workflow, and prevent legacy C# publishing from this branch. |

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

## Original Xbox metadata matching and safe apply (#179)

C# production references on `main`:
- `AuroraAssetTool/Forms/MainForm.cs` around `UpdateContentDbMetadataAsync` (around lines 2430-2510) queries Original Xbox metadata first, asks x360db for missing descriptive fields and LiveRating, merges each field with Original Xbox precedence, normalizes release dates, previews changes and asks for confirmation.
- `AuroraAssetTool/AssetFormat/ContentDbUpdater.cs` `PreviewChanges` and `ApplyPreviewChanges` preview every matching row in `ContentItems` and `DvdCache`, skip blank provider values, support optional `LiveRating`/`LiveRaters` columns, apply only the exact preview, reject stale old values in the UPDATE predicate, and report the number of distinct rows updated.
- `tests/Aurorix.Tests/ContentDbUpdaterTests.cs` covers multiple rows across both tables and stale-preview rejection/transaction rollback.

Rust implementation:
- `rust/crates/aurora-core/src/original_xbox/metadata.rs` merges exact Title ID matches. Original Xbox values take precedence when non-empty. x360db fills missing title/description/publisher/developer/date fields and supplies `LiveRating`. A failed optional x360db request does not discard a successful Original Xbox result.
- Release-date normalization accepts ISO dates, common workbook text forms, US month/day/year and Excel/OLE Automation serial values in the same 1..100000 range as C#.
- LiveRating parsing is invariant-culture, finite, and limited to 0..5. Values retain up to 16 fractional digits. `LiveRaters` is not populated because the current x360db schema supplies no rater count. Existing `LiveRaters` values remain untouched.
- `ContentDatabase::preview_metadata` targets every existing matching row in both metadata tables and includes only non-empty changes. Each preview row carries numeric Title ID, table, rowid, field, old value and proposed value.
- `apply_preview_changes` applies the exact captured preview inside one SQLite transaction. Each UPDATE checks the original rowid, Title ID and old value. Any changed or reassigned row aborts the transaction, so a stale preview cannot partially update the database. The result count is distinct rows, matching the C# updater.
- The Rust UI now passes the captured preview to `apply_preview_changes`, not the mutable metadata fields. It creates a consistent SQLite backup before applying, and clears the preview only after a successful commit.

Focused tests cover Original Xbox precedence and x360db gap filling, missing/blank provider values, wrong Title IDs, invalid and Excel serial release dates, invalid LiveRating values, duplicate/region rows across both metadata tables, precise rating serialization, and rollback when old values or Title IDs change after preview.

Intentional differences:
- Rust uses an additional Title ID predicate during apply as well as rowid and old-value checks, preventing a preview from following a row that was reassigned to another Title ID.
- C# also supports an optional `LiveRaters` count. The current x360db schema provides no count, so Rust intentionally leaves that column unchanged.
- Rust's backup path is uniquely generated by the application and uses SQLite's backup API, including committed WAL contents.

Remaining verification: CI on Linux, Windows and macOS, followed by UI automation of lookup, preview, cancel, backup and apply in #185.

## Metadata preview and batch apply (#180)

C# production references on `main`:
- `AuroraAssetTool/AssetFormat/ContentDbUpdater.cs`: `GetAllTitleIdsHex`, `PreviewBatch`, `ApplyPreviewBatch`, `ApplyPreviewChanges`, and `AddRatingChanges`.
- `AuroraAssetTool/Forms/MainForm.cs`: `BatchApplyX360DbMetadataAsync` (around lines 2570-2820), which performs Original Xbox lookup first, x360db supplemental lookup, field selection, provider/error summary, before/after confirmation, SQLite backup, and batch apply.
- `tests/Aurorix.Tests/ContentDbUpdaterTests.cs`: duplicate/multiple rows, optional table handling, one-shot input enumeration, and stale conflict rollback for both single-title and batch preview apply.

Rust implementation:
- `ContentDatabase::all_title_ids_hex` enumerates distinct positive u32 Title IDs from ContentItems and DvdCache, sorted numerically and formatted as eight uppercase hex digits.
- The app performs Original Xbox/MobCat/synopsis lookup with a maximum of three workers. It then queries x360db (including Original Xbox matches for supplemental fields and LiveRating) with a maximum of five workers. It records Original Xbox errors, x360db errors, unresolved titles, true not-found titles, x360db-only matches, supplemented matches, and rating coverage separately.
- `MetadataFieldSelection` lets users select Title name, Description, Publisher, Developer, Release date, and LiveRating. All fields default to selected, matching the C# dialog. LiveRaters is shown as unavailable and left unchanged because the current x360db metadata endpoint supplies no rater-count value.
- `preview_metadata_batch` returns per-title previews with current title name, provider source, table, rowid, field, old value and new value. It targets every matching row in ContentItems and DvdCache, skips blank values and preserves rowid ordering.
- The UI displays a before/after preview grouped by title and source before enabling apply. It creates one SQLite backup through the SQLite backup API before starting writes.
- `apply_preview_batch` applies each title's captured preview in its own SQLite transaction. Each individual field update checks rowid, Title ID and the old value in its WHERE clause. A stale title is rolled back without undoing successful titles before or after it. Cancellation is checked between titles and reported per title. The report records Applied, Failed, Cancelled and NoChanges outcomes with updated-row counts and messages.

Intentional difference for project-owner approval:
- C# `ApplyPreviewBatch` uses one transaction for every title in the batch, so a conflict on one title rolls back all titles. Rust uses one transaction per title to provide the per-title outcomes and partial-failure behavior required by issue #180. The exact preview and stale-write guard remain the same. A failed title never leaves a partial set of its own fields applied, but successful titles remain committed.
- The current x360db schema has no LiveRaters count. The UI makes that limitation visible and never populates the column with an invented value.

Focused Rust tests cover distinct Title ID enumeration across both tables, duplicate ID elimination, zero/negative/out-of-range values, selectable fields, per-title provider/source context, region/duplicate rows, partial success when one title is stale, rollback of all fields for that title, successful later titles, cancellation before writes, duplicate batch IDs, and empty field selection.

Remaining verification: cross-platform CI and UI automation of lookup, field selection, preview cancel, backup, apply, conflict and cancellation in #185.

## SQLite table editor parity (#181)

C# production references on `main`:
- `AuroraAssetTool/AssetFormat/SqliteTableEditor.cs`: `LoadTable` uses `PRAGMA table_list` to read SQLite's parsed `wr` flag, rejects `WITHOUT ROWID`, loads `rowid AS rowid, *`, marks rowid and BLOB cells read-only, and retains a snapshot.
- `SaveChanges` compares only changed cells, creates a SQLite backup before writes, writes by rowid, checks original changed-cell values atomically, and commits all table changes in one transaction.
- `tests/Aurorix.Tests/SqliteTableEditorTests.cs` covers quoted identifiers, tables without declared primary keys, composite primary keys on rowid tables, WITHOUT ROWID rejection, comment text containing the token, NULL versus empty string, and concurrent edits.
- `tests/Aurorix.Tests/SqliteTableEditorTypeTests.cs` verifies INTEGER, REAL and BLOB type preservation.

Rust implementation in `rust/crates/aurora-core/src/database.rs`:
- `ContentDatabase::page` reads schema columns and SQLite storage classes separately. NULL, INTEGER, REAL, TEXT and BLOB values are not collapsed into strings in the underlying snapshot.
- BLOB values and row IDs are shown read-only in the table UI. Save updates only cells changed since the original page was loaded.
- `save_changes` uses rowid plus the original values of all non-BLOB columns as its optimistic concurrency predicate. A stale row aborts the transaction. Declared numeric types and original storage classes are used when converting edited values back to SQLite values.
- `table_uses_without_rowid` now reads SQLite's parsed `PRAGMA table_list` flag instead of searching CREATE TABLE text. Both page load and save reject WITHOUT ROWID tables with a clear unsupported-schema message.
- Before saving, the live column names and declared types are compared with the loaded snapshot. An ALTER TABLE or other schema change requires a reload before data is written.
- Rowid tables with composite primary keys and tables with no declared primary key are supported because updates target the hidden SQLite rowid. WITHOUT ROWID tables are explicitly rejected, matching the C# implementation.

Focused tests cover composite-key rowid tables, tables without declared primary keys, comment text containing `WITHOUT ROWID`, actual WITHOUT ROWID rejection, schema changes after load, storage-class preservation, invalid numeric edits, BLOB non-editability, and stale concurrent edits.

Remaining verification: CI on Linux, Windows and macOS, then desktop interaction and failure-path automation through #185.

## SQLite backup, WAL and restore parity (#182)

C# production references on `main`:
- `AuroraAssetTool/AssetFormat/ContentDbUpdater.cs` `BackupDatabase` opens separate source and destination SQLite connections and calls `BackupDatabase`, producing a uniquely named copy.
- `AuroraAssetTool/AssetFormat/SqliteTableEditor.cs` invokes the backup before changed cells are written. Metadata single-title and batch flows also create a backup before applying changes.
- `tests/Aurorix.Tests/ContentDbBatchTests.cs` includes identical-copy validation for database backups.

Rust implementation in `rust/crates/aurora-core/src/database.rs`:
- `ContentDatabase::backup_to` uses SQLite's online backup API. It creates the output with exclusive create semantics, refuses to overwrite an existing backup, validates the completed copy with `PRAGMA quick_check`, and removes incomplete output files when a backup fails.
- `backup_to` reads through SQLite's connection rather than copying the main database file, so committed WAL contents are included in the backup snapshot.
- `create_recovery_backup` produces unique recovery filenames beside the source database. The app already uses its own unique per-write backup name for normal editing and metadata operations.
- `restore_from_backup` rejects source/destination aliases, validates the source backup read-only, creates a verified rollback snapshot of the current database, restores through the SQLite backup API using a temporary database, verifies the restored connection, and returns the retained rollback path.
- If restore fails, the method attempts to restore the pre-restore snapshot. It reports whether rollback succeeded and preserves the recovery file in either case. The backup source is never opened read/write.
- The database UI now provides a restore action. It requires confirmation, blocks restore while the current editor page has unsaved changes, and reports the retained rollback path after a successful restore.

Focused tests cover active-WAL backup inclusion while the WAL connection remains open, destination collisions without overwriting existing files, failed backup creation without source changes, corrupt-backup rejection, same-file restore rejection, restoring an older backup while retaining the previous live database, backup-source immutability, and post-restore integrity checks.

Remaining verification: CI on Linux, Windows and macOS. UI automation of confirmation, cancellation, corrupt backup reporting, and successful restore remains in #185.

## Persistent preferences and secure provider credentials (#183)

C# production references on `main`:
- `AuroraAssetTool/AppSettings.cs` stores `DarkMode`, `AutoResizeCoverArt` (default true), `UseCompression` (default true), and `IgdbClientId` in the per-user `AuroraAssetTool/settings.json` file.
- `IgdbClientSecret` is excluded from JSON serialization. C# writes `ProtectedIgdbClientSecret` using Windows DPAPI (`ProtectedData.Protect`, current-user scope). Loading recognizes and migrates legacy plaintext secrets immediately.
- `AuroraAssetTool/Forms/MainForm.cs` applies theme, cover-resize, and BC3-compression preferences, and exposes the IGDB credential editor.
- `tests/Aurorix.Tests/AppSettingsTests.cs` covers current-user secret round trips, legacy plaintext migration, migration on load, and missing/corrupt protected values.

Rust implementation in `rust/crates/aurora-app/src/app_settings.rs` and `main.rs`:
- Preferences are stored in a versioned non-secret `settings.conf` under the current user's config directory: AppData on Windows, Application Support on macOS, and XDG config on Linux. Writes use a same-directory temporary file, flush/sync and atomic replacement.
- On Unix, the Aurorix settings directory is set to mode 0700 and the settings file to 0600. The file schema contains no secret property. Client ID and GameData path values are hex-encoded, and unknown entries are ignored for forward compatibility.
- Startup loads theme, auto-resize, compression, and provider ID. The editor applies Dark/Light visuals, BC3/ARGB selection and the 900x600 centered transparent-canvas cover resize. GameData path is persisted with preferences and the existing validated path fallback remains supported.
- IGDB Client Secret is stored separately by `CredentialManager`. Windows uses the current user's Windows Credential Manager generic credential, macOS uses Keychain Services, and Linux uses the Secret Service through `secret-tool`. Linux secrets are sent on stdin, never as command-line arguments. The UI offers explicit secure save and removal actions; unavailable vaults produce a generic status message without exposing credential bytes.
- Legacy Windows C# settings are imported once. Plaintext `IgdbClientSecret` values are moved to Credential Manager; DPAPI-protected `ProtectedIgdbClientSecret` values are unprotected with the current user's DPAPI context and then moved to Credential Manager. Secret properties are removed from the legacy JSON only after vault storage succeeds. If the vault is unavailable, the legacy file remains unchanged and the user is warned. The Rust settings file is saved without secret fields.
- Focused tests cover default parity, settings round trips, secret-free serialization, old C# JSON migration, legacy-file sanitization, retry-safe vault failures, private Unix permissions, credential read/write/delete, invalid secret sizes and redacted errors, plus cover resize aspect/centering/transparency.

Intentional differences for project-owner approval:
- C# uses Windows DPAPI because the production C# app is Windows-only. Rust uses the platform-native credential vault on each supported OS. A legacy DPAPI-protected secret can only be migrated on the original Windows user account; macOS/Linux builds do not attempt to decrypt Windows DPAPI data.
- Linux secure storage requires an available, unlocked Secret Service and the `secret-tool` utility. When it is unavailable, settings still load, but IGDB secret load/save reports an error and the app does not fall back to plaintext.
- Rust's settings file is versioned and located under the Aurorix app identity rather than overwriting the legacy C# settings file. The legacy file is sanitized only after successful credential migration.

Remaining verification: full Linux, Windows and macOS CI; UI automation of preference changes across restarts, credential save/load/remove, denied/unavailable vault behavior and legacy migration in #185.

## Unsaved changes, navigation and cancellation (#184)

C# production comparison on `main`:
- `AuroraAssetTool/Forms/MainForm.cs` applies cover, background, icon/banner and screenshot changes directly to the corresponding asset files and GameData copies. The WinForms artwork flow does not retain an in-memory dirty artwork document after a successful apply.
- `AuroraAssetTool/Forms/MainForm.cs` for metadata updates builds a before/after preview, asks the user to confirm, creates a database backup, and applies only the reviewed changes. The batch metadata workflow similarly gathers provider results, asks the user to select fields, shows a grouped preview, and uses Apply/Cancel before writing.
- `AuroraAssetTool/AssetFormat/SqliteTableEditor.cs` retains an original table snapshot and does not write cell edits until SaveChanges. The user can abandon the in-memory grid changes by leaving the editor without saving.
- Relevant regression coverage is in `tests/Aurorix.Tests/AssetFilePersistenceTests.cs`, `tests/Aurorix.Tests/ContentDbUpdaterTests.cs`, `tests/Aurorix.Tests/ContentDbBatchTests.cs`, and the FlaUI workflows in `tests/Aurorix.UiTests/ArtworkWorkflowTests.cs` and `DatabaseWorkflowTests.cs`.

Rust implementation in `rust/crates/aurora-app/src/main.rs`:
- Asset opening first validates and reads the replacement file, then requests Save/Discard/Cancel for the current dirty asset. Save uses an atomic save-copy workflow and never overwrites the original source. Discard reloads the last saved asset snapshot; Cancel leaves the active asset and edits unchanged.
- Tab switching, opening another asset, opening another database, changing or auto-detecting the GameData root, restoring a database backup, and application close route through a shared transition guard.
- The guard gathers decisions for dirty database cells, a single-title metadata draft, an unapplied batch preview and dirty asset artwork before performing any save or discard. A Cancel or failed save leaves the transition blocked and preserves remaining drafts. It does not discard an earlier item while a later prompt is still unanswered.
- Database table selection and Previous/Next paging have their own Save/Discard/Cancel prompt. Save uses a verified SQLite backup before committing the exact changed rows. Discard reloads the current table page from the database rather than copying a possibly stale in-memory baseline.
- Metadata edits have explicit dirty tracking. Save previews the current Title ID and metadata, displays the fields to be changed, requires confirmation, backs up the database and applies the exact preview. Cancel or failed backup/apply keeps the metadata draft. Discard resets the draft and its preview.
- Unapplied batch previews are treated as pending work. Save starts the bounded async per-title apply operation and keeps the current view active until its result report arrives. Discard clears the unapplied preview. If a batch lookup/apply is already running, navigation requests cancellation and remains blocked until the worker reports completion.
- Successful transitions cancel stale online work. GameData title-name resolution remains active across unrelated asset/database tab changes. Replacing the GameData root cancels the previous title-name generation and starts a fresh scan/lookup.
- Application close requests are intercepted. The same transition guard resolves all dirty states first. Only after the user accepts saves/discards does the app cancel remaining online and GameData background work and close.

Focused Rust tests cover Yes/No/Cancel mapping, save failure blocking the transition, discard/cancel semantics, and cancellation requests while batch work is active without clearing other dirty drafts. Existing tests cover stale artwork result rejection, database optimistic concurrency, transactional preview apply, and async request cancellation.

Intentional differences for project-owner approval:
- C# artwork operations write through to disk as part of the selected replacement action. Rust keeps a dirty in-memory asset until the user saves a separate copy or explicitly discards it. This provides the requested Save/Discard/Cancel flow while continuing to protect the original source asset.
- C# metadata is edited in dialog/prompt flows rather than as a continuously editable draft. Rust exposes a persistent draft panel, so it tracks metadata dirtiness and offers transition prompts around that draft.
- Rust applies an unapplied batch preview per title with per-title results, as required by #180. A navigation Save request starts that same operation asynchronously and waits for the report rather than blocking the UI thread.

Remaining verification: Linux, Windows and macOS CI plus FlaUI-equivalent desktop automation for dirty asset open/tab/close, table/page navigation, metadata preview cancellation, batch cancellation and restore cancellation in #185.

## Desktop UI automation (#185)

C# production references on `main`:
- `AuroraAssetTool/Forms/MainForm.cs` contains the production GameData scan/title display, artwork import/preview/save, settings and IGDB actions, plus the metadata preview/apply and batch metadata flows.
- `tests/Aurorix.UiTests/MainWindowSmokeTests.cs` checks that the WinForms main window launches and key tabs/controls are present.
- `tests/Aurorix.UiTests/ArtworkWorkflowTests.cs` exercises artwork selection, import, preview and save behavior.
- `tests/Aurorix.UiTests/DatabaseWorkflowTests.cs` exercises table browsing/editing and metadata update workflows.
- Supporting persistence and database behavior is covered by `tests/Aurorix.Tests/AssetFilePersistenceTests.cs`, `AppSettingsTests.cs`, `ContentDbUpdaterTests.cs`, and `ContentDbBatchTests.cs`.

Rust automation implementation in `rust/crates/aurora-app/src/main.rs`:
- The eframe update path now delegates panel rendering to `AuroraApp::render_ui`. The same render function is called by the normal desktop app and the headless automation harness.
- A test-only widget registry records the actual egui response rectangles for semantic controls. Tests create an `egui::Context`, render the production UI, and inject pointer move/down/up events at the recorded widget coordinates. File-picker paths and Save/Discard/Cancel dialog decisions are injected only at the OS-dialog boundary. These hooks are compiled only for tests.
- `launch_renders_primary_tabs_and_scanning_real_gamedata_controls_updates_games` drives the GameData Scan button and checks the discovered Title ID.
- `resolved_title_names_are_displayed_with_title_id_and_install_count` verifies provider-resolved names, Title IDs and install counts are rendered. Provider precedence/fallback is also covered by the GameData resolver tests in `game_data_ui.rs`.
- `asset_open_import_preview_and_save_copy_work_through_rendered_controls` opens a fixture asset through the UI, imports a fixture PNG, checks the preview and 900x600 resize, saves a copy, and confirms the original asset bytes are unchanged.
- `preferences_checkbox_persists_user_choice_to_the_settings_file` clicks the Preferences header and Dark mode checkbox and verifies that the user setting is persisted without a secret field.
- `database_edit_metadata_preview_and_batch_apply_persist_through_real_ui_controls` opens a fixture content.db, edits a visible table cell, saves with a backup, reloads merged metadata, previews and applies it, then previews/applies a batch and checks per-title results and final database contents.
- `unsaved_asset_navigation_uses_cancel_then_discard_without_losing_the_file` drives the tab button through Cancel and Discard choices and checks that the original asset remains unchanged.
- `igdb_search_button_reports_missing_credentials_without_network_access` drives the provider Search control and verifies the actionable missing-credentials result without contacting the live service.

Intentional differences and remaining coverage:
- C# uses FlaUI against a visible WinForms window. Rust uses a headless egui context with pointer events against the production panel-rendering path. This is deterministic in CI and exercises real egui callbacks, but it does not yet verify native window creation, OS file-picker rendering, scaling or accessibility behavior. Project-owner review is required before treating this as equivalent to FlaUI.
- Provider search UI coverage currently checks the IGDB credential failure path. Successful IGDB and XboxUnity search/download UI flows still need deterministic mocked-provider integration, in addition to the provider client's existing unit tests.
- GameData UI tests verify scanning and rendering resolved names; the x360db → MobCat → XboxUnity fallback itself remains covered at the provider resolver layer. A fully mocked asynchronous UI lookup test remains.
- Restore-confirmation, corrupted-backup and rollback-report UI automation remains. Platform-specific skips are not introduced. The tests run headlessly on the same Linux, Windows and macOS Rust matrix.

## Release readiness gate

Do not promote Rust to the production release path until all required user-facing workflows are complete or explicitly approved as intentional differences, core tests pass on every supported platform, desktop UI automation covers critical workflows, shared asset/database fixtures pass, release packaging and update behavior are verified, and the project owner approves the transition.

The C# application remains the supported release while this checklist is incomplete.
