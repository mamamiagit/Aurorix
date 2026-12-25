# Rust and C# feature parity

The C# WinForms application on `main` remains the production implementation. The Rust rewrite is a parallel implementation and must not replace the C# release until the required workflows below are implemented, tested, and reviewed.

Status values: **Complete**, **Partial**, **Missing**, or **Not verified**.

| Capability | C# production app | Rust rewrite | Required work / evidence |
|---|---|---|---|
| Aurora asset parsing and writing | Complete | Complete | Maintain shared-format regression fixtures and malformed-file tests. |
| BC3 encode/decode and Xbox 360 endian/pitch handling | Complete | Partial | Keep cross-implementation fixtures and validate Rust-generated output on physical Xbox 360 hardware. The recorded six-image hardware test used the C# production build. |
| Single-file asset editing | Complete | Complete | Verify save-copy behavior and source preservation. |
| GameData discovery and title resolution | Complete | Partial | Rust supports folder selection, two-layout drive discovery, validation, persisted path, and offline scanning. Background name lookup now uses x360db first and XboxUnity last, with a tested MobCat fallback position, a five-worker limit, Unknown Title fallback, and deterministic alphabetical sorting. Connect the MobCat client from #178, then add UI automation and multi-install artwork operations. See #169 and #170. |
| Multi-folder artwork updates | Complete | Partial | #171 adds title selection, a complete target summary, per-install results, staging and recovery copies, conflict checks, cancellation, and rollback. Complete CI and desktop UI regression coverage before marking this capability complete. |
| Cover, Background, Icon/Banner, Screenshots | Complete | Partial | Implement all workflows, slot selection, preview invalidation, and save behavior. |
| Online artwork providers | Complete | Partial | Match provider coverage, redirect validation, response limits, cancellation, and fallback behavior. |
| Original Xbox metadata | Complete | Missing | Implement MobCat lookup, synopsis workbook validation/cache, exact-title matching, and metadata merge. |
| Metadata preview and batch apply | Complete | Partial | Match preview semantics, batch behavior, conflict detection, and backup guarantees. |
| SQLite table browsing and editing | Complete | Partial | Match type preservation, row targeting, optimistic concurrency, and unsupported-schema handling. |
| Database backup and recovery | Complete | Partial | Verify consistent backups including committed WAL content and safe restore behavior. |
| Persistent application settings | Complete | Partial | Persist preferences safely and protect credentials with platform-appropriate secure storage. |
| Unsaved-change protection | Complete | Partial | Cover asset, database, and application close/navigation transitions. |
| Error reporting and cancellation | Complete | Partial | Match actionable errors, bounded retries, cancellation, and accurate UI status. |
| Automated core tests | Complete | Complete | Maintain regression coverage for every implemented parity item across supported CI platforms. |
| Desktop UI automation | Complete | Missing | Add automated UI interaction tests for critical Rust workflows. |
| Release packaging and upgrade safety | Complete | Not verified | Define Rust package identity, versioning, release workflow, and prevent legacy C# publishing from this branch. |


## Issue #171 verification record

- C# reference: `AuroraAssetTool/Forms/MainForm.cs` on `main`. `FindAllGameFolders` (around lines 1082-1117) finds every install for a Title ID. `SaveToAllGameFolders` and `SaveImagesToFolders` (around lines 1120-1188) save changed slots to every matching folder. `UseCurrentSlideAsync`, `FetchIgdbScreenshotsAsync`, and `FetchAllX360DbArtworkAsync` (around lines 2019-2378) capture target directories before network awaits and report individual write failures.
- Rust implementation: `rust/crates/aurora-app/src/game_data_artwork.rs` plans all matching targets, validates existing assets, copies only requested encoded slots, stages every output, stores recovery copies, rechecks destination contents, atomically commits, and rolls back committed installs after cancellation or a commit failure.
- Rust UI: the GameData title list lets the user select a title, review every target directory and occupied slot, apply the selected asset slot to all installs, request cancellation, and inspect per-install outcomes.
- Focused tests: duplicate-install planning and occupied-slot reporting; preserving unrelated target slots; preserving the source asset and unrelated files; rejecting damaged destinations; detecting target-list changes and removed installs; cancellation before writes; rollback of both existing and newly created targets; and C# filename-prefix mapping for Cover, Background, Icon/Banner, and Screenshots.
- Safety behavior: the operation does not copy one install's full asset over another. Each install's existing asset is loaded independently, and only the requested encoded texture slot is replaced. All outputs and backups are staged before the first destination change. A destination changed after preflight is not overwritten.
- Remaining verification: CI on the stacked branch and review of the complete GameData workflow. Hardware validation is not required for this filesystem-only issue.

## Release readiness gate

Do not promote Rust to the production release path until all required user-facing workflows are complete or explicitly approved as intentional differences, core tests pass on every supported platform, desktop UI automation covers critical workflows, shared asset/database fixtures pass, release packaging and update behavior are verified, and the project owner approves the transition.

The C# application remains the supported release while this checklist is incomplete.
