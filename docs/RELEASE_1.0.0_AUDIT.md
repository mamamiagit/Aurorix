# Aurorix 1.0.0 Release Audit

## Current status after PR #222 merge (2026-12-28)

- PR #222, "Refine WinForms navigation, artwork previews, and selection workflow", was merged into `main` at `e67b1dbd273385a85d9093e4e3aa23c772d72298`. The merged tree is identical to the reviewed UI branch tree.
- PR #229 now targets `main`. Its release branch was synchronized with the merged main commit using a two-parent merge commit `6dd5892c06a283b656b0368af75c44f2cd77f7d9`. The merge introduced no source-tree changes.
- Current PR head: `6177a5265194c9f74e756a9640aec0e1fffa92cd`. The ancestry-only sync commit preserves the exact hardening tree. The latest code changes since the fully tested candidate are two XboxUnity regression-test additions and audit documentation updates.
- Build and live integration run [52231446770](https://github.com/mamamiagit/Aurorix/actions/runs/52231446770) passed: 296 unit tests, 35 Windows UI tests, 0 warnings, 0 errors, NuGet audit with 0 advisory entries, single-file publish/staging, and all live provider smoke tests.
- CodeQL run [52231446765](https://github.com/mamamiagit/Aurorix/actions/runs/52231446765) passed. The repository alert export reported 0 open alerts, including 0 high/critical and 0 moderate.
- The PR is conflict-free and all automated checks have passed. It is ready for review and merge. No version bump, tag, or release publication is part of this PR.

## Current C# candidate validation (2026-12-28)

**Candidate branch:** `release/1.0.0-hardening`  
**Validated PR head:** `6177a5265194c9f74e756a9640aec0e1fffa92cd`  
**Pull request:** [#229](https://github.com/mamamiagit/Aurorix/pull/229), targeting `main`. GitHub reports it conflict-free and mergeable. It is ready for review and merge.

### Automated validation

- Unit tests: **296 passed, 0 failed, 0 skipped**.
- Windows UI automation: **35 passed, 0 failed, 0 skipped**.
- Windows x64 single-file publish, staging in a path containing spaces, and executable hash verification passed.
- NuGet vulnerability audit: **0 moderate/low and 0 high/critical advisory entries**.
- CodeQL completed successfully. The repository alert export reported **0 open alerts**.
- Live integration passed for XboxUnity covers, Internet Archive fallback, Original Xbox metadata, and Xbox 360 / Original Xbox artwork providers.
  - XboxUnity live cover smoke retrieved and verified three 900×600 covers.
  - Internet Archive fallback retrieved a valid cover for the fallback smoke test.
  - Original Xbox metadata integration passed content.db preview, write, and read-back.
  - Xbox 360 screenshot gallery and Original Xbox artwork provider smoke tests passed.
- The live-integration run collected structured artwork network diagnostics.

### Candidate executable

- Artifact: `Aurorix-win-x64.exe`
- Executable size: **62,133,126 bytes** (the compressed Actions artifact ZIP is 56,664,624 bytes).
- SHA-256: `bc1e344e1e3bf0f8e9bd79cc612bc831e3638d76a908e1244935b5bedb573a2d`
- [Build and live-integration run 52231446770](https://github.com/mamamiagit/Aurorix/actions/runs/52231446770)
- [CodeQL run 52231446765](https://github.com/mamamiagit/Aurorix/actions/runs/52231446765)

Artifacts:
- [Windows x64 executable package](https://github.com/mamamiagit/Aurorix/actions/runs/52231446770/artifacts/18025180416)
- [Windows UI test results and selected screenshots](https://github.com/mamamiagit/Aurorix/actions/runs/52231446770/artifacts/18024611384)
- [NuGet dependency audit](https://github.com/mamamiagit/Aurorix/actions/runs/52231446770/artifacts/18024427301)
- [Artwork network diagnostics](https://github.com/mamamiagit/Aurorix/actions/runs/52231446770/artifacts/18023703409)
- [CodeQL audit evidence](https://github.com/mamamiagit/Aurorix/actions/runs/52231446765/artifacts/18024846959)

### Additional verified data-safety fixes

- Confirmed damaged-asset repair backs up the original bytes before rebuilding the file. Declining repair leaves the original unchanged. Covered by `AssetFileRepairWorkflowTests.SaveImagesToFolders_WhenRepairConfirmed_BackupsOriginalAndWritesReplacement` and `SaveImagesToFolders_WhenRepairDeclined_LeavesOriginalBytesUntouched`.
- Damaged **Use this cover** targets report the damaged filename, do not write to any target, and leave the action usable. Covered by `OnlineAssetsWorkflowTests.Use_this_cover_with_damaged_asset_reports_error_without_writing_or_disabling_button`.
- Temporary asset files written by an active save are not deleted during the write-to-promote hand-off. Crash leftovers older than seven days are eligible for cleanup. Covered by `AssetFilePersistenceTests.Load_DoesNotDeleteRecentlyWrittenTemporaryFile` and the child-process interruption test.

### Remaining owner and release gates

- **#214:** Owner verification of the exact single-file executable on Windows 10 and Windows 11, using disposable GameData and content.db copies.
- **#215 / PR #222:** The WinForms refinement PR #222 has been merged into main. Its populated Light/Dark UI preview and workflow changes are now part of main. This is no longer a merge blocker for PR #229.
- **#224:** Final end-to-end audit against merged `main`, after prerequisite PRs are reviewed and merged.
- **#228:** Final supported-Windows decision and release metadata approval against the exact approved artifact.
- **#234:** Physical Xbox 360 verification of uncompressed artwork channel ordering. This is separate from the previously completed BC3 hardware verification.
- Decide whether to replace or explicitly accept the prerelease FluentIcons.WinForms dependency before release.
- Explicit owner approval is required before merging, changing version numbers, tagging, or publishing.

The hosted Windows runner results do not replace owner Windows 10/11 desktop verification or the physical console check in #234. Routine UI video recordings are not generated or required. The UI artifact contains test results and selected screenshots only.

No version bump, tag, GitHub release, or merge to `main` has been performed.

## Historical review-branch verification (2026-12-28)

The separate `ui/artwork-pipeline-review` branch adds regression coverage without changing the release version, publishing a release, or merging to `main`. It remains a review branch and is not yet the final 1.0.0 release candidate.

- XboxUnity cache results are now isolated from caller mutation. Cache entries keep a private byte-array copy and each cache hit returns a copy.
- Game-title database refresh tests verify that an unavailable upstream list does not erase the last valid local list while the other console list refreshes successfully. Caller cancellation is propagated while cached title indexes remain available.
- Added/expanded tests: `XboxUnityCoverCache_CallerMutationDoesNotCorruptCachedImageBytes`, `Failed_refresh_preserves_the_last_valid_list_for_that_console`, and `Refresh_propagates_caller_cancellation_without_replacing_cached_lists`.
- Existing write-path failure-injection coverage includes interrupted asset writes, locked and denied destinations, unavailable directories, process termination before promotion, SQLite backup promotion failures, malformed/missing backup sources, transaction rollback, and restorable pre-change backups. These writes are synchronous and do not expose cancellation tokens, so the application completes or fails through atomic replacement or transaction rollback rather than mid-write cancellation.
- End-to-end UI coverage includes `DownloadAllArtwork_keeps_successful_slots_and_reports_the_failed_slot`, four multi-game cancellation stages (`primary-lookup`, `primary-image`, `igdb-search`, and `igdb-image`), and screenshot-provider orchestration for primary failure, IGDB fallback, malformed IGDB data, duplicate merging, mixed failures, and cancellation during primary/IGDB lookup and image download.
- The prior one-time UI recording is historical evidence only. Video or UI-session recordings are not required for routine future builds or reviews.

The current review-branch CI and artifact evidence are recorded in the 2026-12-28 priority-review section above. The data-safety and network changes passed the full automated suite and live integration checks. This does not replace the owner Windows 10/11 compatibility check or final audit against merged `main`.



## Historical candidate refresh (2026-12-27)

The latest release-hardening candidate is commit `41b1749e4e289d1c56e9a0da0e64f490092f1ab8`. It includes expanded deterministic UI workflow coverage, screenshot provider orchestration and cancellation tests, database and asset failure-injection tests, and the release documentation refresh.

- Build run [52155380144](https://github.com/mamamiagit/Aurorix/actions/runs/52155380144): completed successfully, including the build, standalone publish, Windows UI automation, and live integration jobs.
- Windows x64 build: 0 warnings and 0 errors.
- Unit tests: 246 passed, 0 failed, 0 skipped.
- Windows UI automation suite: 27 passed, 0 failed, 0 skipped at 1920 × 1080. The suite includes published-executable workflows using the self-contained binary staged in a directory containing spaces, plus deterministic in-process WinForms tests for screenshot-provider orchestration and cancellation. A full UI test recording was produced.
- NuGet vulnerability audit: 0 moderate/low and 0 high/critical advisory entries across the application, unit-test, UI-test, and integration-test projects.
- Self-contained Windows x64 publish and artifact staging: passed. `Aurorix-win-x64.exe` is 58,592,161 bytes.
- Candidate executable SHA-256: `82ed6463e7293c32430b019de6e921a080f2daea2ff0cc8235a0ab6a4a35532e`.
- CodeQL v4 run [52155380142](https://github.com/mamamiagit/Aurorix/actions/runs/52155380142): completed successfully with security-extended queries and SARIF upload. Repository alert export reported 0 open alerts, 0 high/critical, and 0 moderate.
- CI artifacts: [single-file Windows executable package](https://github.com/mamamiagit/Aurorix/actions/runs/52155380144/artifacts/17994990168), [1920×1080 UI test video](https://github.com/mamamiagit/Aurorix/actions/runs/52155380144/artifacts/17993529464), [UI test results and preview captures](https://github.com/mamamiagit/Aurorix/actions/runs/52155380144/artifacts/17993928261), and [NuGet dependency inventory/audit](https://github.com/mamamiagit/Aurorix/actions/runs/52155380144/artifacts/17994173637).
- Full live-integration job passed:
  - XboxUnity returned 3 verified live cover images.
  - Original Xbox metadata resolved Halo: Combat Evolved from live upstream datasets. content.db preview, write, and read-back passed.
  - Xbox 360 gallery smoke tests verified 3 images each for GTA V (12 gallery URLs), Halo 3 (11 URLs), and Forza Motorsport 4 (8 URLs). Modern Warfare 2 returned 20 verified images, all saved and reopened from `SS41560817.asset`.
  - Original Xbox screenshot lookups passed for Halo, Fable, and Project Gotham with 0 invalid images and 0 failed requests. Halo's native LaunchBox banner (760 × 140) was verified. Missing background, screenshot, or exact-title banner entries were reported as unavailable rather than treated as successes.
- The CI runner was hosted Windows 2025. This is not a Windows 10 or Windows 11 owner-desktop compatibility test.
- The project version remains 0.9.5. The 1.0.0 release notes remain a draft. No GitHub release was published.
- Provider review #225, data-safety review #226, dependency/license review #227, screenshot-provider orchestration #231, end-to-end UI workflow coverage #230, and SQLite backup-promotion coverage #232 are complete and closed. Synchronous asset/database write methods do not expose cancellation tokens, so once a write starts it completes or fails through atomic asset replacement or SQLite transaction rollback.
- The owner has already completed physical Xbox 360 verification and actual `content.db` testing. Windows 10/11 verification of the exact release executable remains open under #214. Final review of the draft UI PR remains open under #215, and #224 still requires the final audit against merged `main`.

The previous candidate and historical provider results below remain useful as earlier evidence. The build, UI, security, live-provider results, and executable checksum above supersede earlier candidate values.

## Product and release boundary

The 1.0.0 target remains the established C# WinForms application. The Rust rewrite remains separate and is not the 1.0.0 release target. The project and changelog still report version 0.9.5. This work does not bump the version, create a tag, publish a GitHub release, or merge a pull request.

PR #222 was merged into `main` at `e67b1dbd273385a85d9093e4e3aa23c772d72298`. PR #229 is the release-hardening draft targeting `main`, synchronized with that merge.

## Automated evidence

For commit `16fe8713b95cd4997fb585114e7ce21700a517e4`, CI run [52146489522](https://github.com/mamamiagit/Aurorix/actions/runs/52146489522) reports:

- Windows x64 build: passed, 0 warnings and 0 errors.
- Unit tests: 239 passed, 0 failed, 0 skipped.
- Windows UI automation: 15 passed, 0 failed, 0 skipped. The UI suite ran against the self-contained executable produced by the same publish job, not the ordinary build output.
- NuGet transitive vulnerability audit: zero vulnerable package advisory entries across the application, unit-test, UI-test, and integration-test projects. Zero moderate/low and zero high/critical advisory entries.
- Self-contained single-file Windows x64 publish: passed.
- Live integration job: passed, including XboxUnity, Original Xbox metadata, content.db preview/write/read-back, and artwork-provider smoke tests.
- Artifact staging: passed. The executable is `Aurorix-win-x64.exe`, 53,152,877 bytes.
- SHA-256: `e12834c9a5cd2255783a6b18b08ff694213da12b8a5f94c90c70e1959e0f01ea`.

The executable was downloaded from the CI artifact, extracted, and checked independently with SHA-256. Its file signature is PE32+ x86-64 for Windows GUI. The archive was inspected and contains:
- `Aurorix-win-x64.exe`
- `Aurorix-win-x64.exe.sha256`
- The project root `LICENSE`
- `THIRD-PARTY-NOTICES.md`
- License and third-party notice files for SkiaSharp, Microsoft.Data.Sqlite, .NET 10 runtime, SQLitePCLRaw, and SQLite.

The preview artifact was extracted and inspected. Populated Light and Dark captures show named test titles, Title IDs, cover/background/icon/banner assets, screenshot slots, the local Online Assets cover result, the Advanced Database grid, and the Metadata tab. The capture test now maximizes the application before taking screenshots, so the complete client area and bottom status bar are visible. The Database-to-Metadata transition no longer shows the false unsaved-changes prompt.

The release job was correctly skipped because this was a branch CI run, not a release tag or approved release-dispatch event. No version, tag, or published GitHub release was changed.

## Live provider evidence

The successful live-provider job in run 52146489522 reported:

- XboxUnity live cover smoke test: 3 cover images downloaded and verified.
- Original Xbox metadata integration: passed.
- content.db preview, write, and read-back tests: passed.
- Grand Theft Auto V (`545408A7`): 12 gallery URLs observed, 3 verified screenshots.
- Halo 3 (`4D5307E6`): 11 gallery URLs observed, 3 verified screenshots.
- Forza Motorsport 4 (`4D530910`): 8 gallery URLs observed, 3 verified screenshots.
- Call of Duty: Modern Warfare 2 (`41560817`): 20 gallery URLs, all 20 screenshots saved and reopened from `SS41560817.asset`.
- Halo's native LaunchBox banner: 760 × 140 verified.
- Original Xbox artwork-provider smoke tests passed. Provider coverage is title-dependent, and missing assets remain unavailable rather than being replaced with unrelated images.

These are point-in-time provider checks. They do not guarantee future provider uptime or complete artwork coverage for every title.

## Feature coverage and data safety

| Area | Automated evidence in the repository | Remaining acceptance |
|---|---|---|
| Startup and navigation | Main-window smoke test; published-executable UI automation in both Light and Dark themes | Owner visual review of the final screenshots and review build. |
| GameData scanning and Title IDs | Title ID validation, GameData root discovery, duplicate/invalid ID tests, and populated three-title fixture | Manual test against the user's own copied local and USB GameData. |
| Asset persistence | Round-trip, sparse screenshots, all 20 screenshot slots, alias safety, opaque-header preservation | Test the exact executable with a separate copy of real GameData. |
| Screenshot batch workflow | Current UI controls and per-game progress dialog; progress, screenshot counters, success/failure, completion, and cancellation regression tests | Manually run a multi-game batch, verify per-game estimates/counters, cancellation and saved assets. |
| Online artwork | Provider unit tests, local loopback cover/x360db fixtures, live provider smoke tests, published-executable UI capture | Check title-specific coverage and behavior on the user's network. |
| Original Xbox metadata | Exact Title ID matching, cache validation, 64 MiB size cap, SQLite integrity, workbook validation, retries, cancellation, and invalid HTML rejection | Recheck the MobCat endpoint when preparing the final release. |
| Database editor | SQLite table, row key, edit tracking and type tests; populated content.db UI capture | Manually edit a disposable row and inspect the resulting database. |
| Database backup and recovery | SQLite backup API, staged temp backup, `PRAGMA quick_check`, WAL preservation and restore tests | Perform one backup/edit/restore cycle using disposable content.db in the published executable. |
| Unsaved edit tracking | Freshly loaded DataTable rows now call `AcceptChanges()`; regression verifies loaded rows are Unchanged until edited | Confirm in the user's published build during manual database workflow test. |
| Settings and credentials | DPAPI-protected IGDB secret round-trip, legacy plaintext migration, corruption handling, atomic settings write | Verify settings persist across restart under the user's Windows account. |
| Provider/network security | Size caps, HTTPS/same-host redirect restrictions, malformed response rejection, image decode checks, fallback diagnostics | Keep live checks visible and investigate provider outages as they occur. |

## Provider and network safeguards

The production clients reject malformed and oversized payloads, validate downloaded images before reporting success, constrain redirects to trusted HTTPS hosts, and preserve existing validated cache entries when refresh fails.

The Original Xbox Title ID client uses the MobCat XboxIDs website endpoint only. It rejects HTML responses, including HTTP 200 error pages, applies the 64 MiB response limit, validates SQLite header/schema and `PRAGMA quick_check`, and retains a previously valid cache if refresh fails. It does not contact the separate MobCat GitHub repository mirror because that repository has no standard license file. Aurorix does not bundle, mirror, or redistribute the database.

XboxUnity redirects are followed explicitly. A legacy HTTP URL is upgraded only when the destination is already on the trusted provider/archive host; untrusted HTTP destinations are rejected. Other provider clients enforce their own trusted-host and HTTPS policies.

## Data integrity safeguards

The audit now includes regression coverage for these behaviors:
- Artwork assets are written to a temporary file and only replace the destination after the output is complete. A locked-destination test verifies the old file remains byte-for-byte intact and temporary files are cleaned up.
- SQLite backups are created under a temporary name, validated with `PRAGMA quick_check`, and then promoted to the final backup name.
- WAL-backed backups retain committed records that have not yet been checkpointed.
- A backup restore test checks that the restored database contains the pre-change values while the original retains post-change values.
- Database tables loaded into the editor are accepted as the unchanged baseline. User cell edits still mark the DataTable as modified.
- Metadata updates retain preview validation, stale-change checks, transaction rollback, and backup-before-write behavior.
- Settings writes use a temporary file, and the IGDB Client Secret is protected with Windows DPAPI for the current user.

Automated coverage is not a replacement for testing against copies of the user's actual data.

## Security and dependency review

The NuGet workflow audits transitive dependencies for the application and all three test projects. The final run reported zero vulnerable package advisories and uploaded its JSON audit and complete package inventory. The release workflow includes the project MIT license and applicable third-party license notices.

The application uses FluentIcons.WinForms 2.1.348-preview and transitive FluentIcons.Common 2.1.348 to render Microsoft Fluent UI System Icons. The wrapper and upstream icon set are MIT-licensed, with both license texts bundled in the release package. The WinForms package remains prerelease and no stable WinForms version was listed on NuGet at the time of this audit. This remains a pinned dependency risk. SkiaSharp remains a runtime dependency for image processing and rasterization.

A separate GitHub CodeQL workflow now analyzes the C# source with the security-extended query suite. The PR CodeQL run [52146489521](https://github.com/mamamiagit/Aurorix/actions/runs/52146489521) completed successfully and uploaded SARIF. The repository alerts API returned 0 open alerts, including 0 high/critical and 0 moderate alerts. This is a point-in-time result, not a guarantee that future code changes will remain clean. The zero-advisory NuGet report is a separate dependency check.

MobCat's repository does not publish a standard license file. Its README describes the database as downloadable for use in Xbox projects, but that is not a formal open-source license. The current application attributes the source and uses the website endpoint only. Obtain direct maintainer clarification before any future bundling, mirroring, or redistribution.

## Supported Windows baseline

The app targets `net10.0-windows` and publishes a self-contained x64 executable. Microsoft's current .NET 10 Windows support table lists Windows 11 and specific Windows 10 Enterprise/LTSC releases. Windows 10 Home/Pro 22H2 is not listed as a supported .NET 10 baseline. A successful run on one unsupported Windows configuration would establish empirical compatibility only, not official platform support.

Record the exact Windows edition, build, architecture, and result in #214. The user's previously reported Windows 10 build 19045 is Windows 10 22H2, which is not listed in Microsoft's .NET 10 supported Windows table. Do not claim it is officially supported for the 1.0.0 release without an explicit compatibility decision.

References:
- https://learn.microsoft.com/dotnet/core/install/windows
- https://learn.microsoft.com/en-us/windows/release-health/supported-versions-windows-client

## Manual and owner gates still open

1. **#214:** Run the exact published executable on the owner's Windows 10 PC and Windows 11 main PC. Record Windows edition/build, first launch, GameData scan, artwork import/download, batch screenshot progress/cancellation, settings persistence, paths with spaces, non-admin operation, and upgrade from v0.9.3. The owner has already completed physical Xbox 360 verification and real content.db testing. Do not list those as outstanding manual tasks.
2. **#215 / PR #222:** Completed. PR #222 was merged into `main`; the UI refinement and preview workflow changes are included.
3. **#223:** Release epic remains open until manual and owner gates are evidenced.
4. **#224:** The candidate-branch audit and granular coverage map are recorded here. The identified automated workflow gaps are now covered on the current candidate. Final audit against merged main is still required.
5. **#225:** Deterministic provider tests and live provider checks passed on the audited candidate. Screenshot-batch cancellation reaches IGDB and x360db metadata/gallery requests. XboxUnity cover search also propagates caller cancellation through cover-list retrieval, the initial preview, and sidebar thumbnails. Starting a new search, changing the selected Title ID, or closing the form cancels the active search. `XboxUnityClientTests.GetCoversAsync_PropagatesCallerCancellationDuringMetadataRequest` explicitly verifies cancellation during the provider request. Recheck providers when preparing the release because availability remains external.
6. **#226:** Automated asset/SQLite safeguards, WAL backup, restore, transaction rollback, backup-promotion failure, child-process interruption, and semicolon-path regression tests passed. Issue #226 is closed. The owner has already completed real content.db testing. Final PR review and merged-main verification remain tracked in #224 and #223.
7. **#227:** The transitive NuGet audit is clean, license notices are bundled, and CodeQL security-extended analysis completed successfully with SARIF uploaded. The repository alerts API returned 0 open CodeQL alerts on the audited commit. Future MobCat database redistribution requires maintainer clarification.
8. **#228:** Documentation now records the actual providers, supported Windows caveats, credential storage, and release limitations. Owner must approve final support claims.
9. **Release approval:** PR #222 is merged. PR #229 remains unmerged pending final validation. Setting version 1.0.0, tagging, and publishing remain separate owner-approved release actions.

## Stage 1 detailed workflow and regression audit

This coverage map distinguishes direct automated evidence from partial coverage and manual-only behavior. A passing CI workflow does not by itself verify every feature.

| User workflow | Expected behavior | Evidence | Coverage status |
|---|---|---|---|
| Startup and primary navigation | Launch the WinForms application, show the main tabs, and open core workflows without an installed .NET runtime when using the self-contained executable. | `MainWindowSmokeTests.Application_launches_and_exposes_primary_workflows`; published-executable UI run in 52146489522. | Verified for the CI Windows runner. |
| Settings and credentials | Persist preferences and protect the IGDB secret with current-user DPAPI. | `AppSettingsTests.ProtectedSecret_RoundTripsForCurrentUser`, legacy migration and corruption tests; `OnlineAssetsWorkflowTests.Igdb_credentials_dialog_saves_client_id_and_protects_secret`. | Unit and UI coverage. Restart persistence in a normal user session remains manual. |
| Theme behavior | Toggle light/dark mode and apply the selected theme to the main title bar and controls. | `MainFormTitleIdValidationTests.TitleBarTheme_TracksOnlyTheAurorixDarkModeToggle`; populated Light/Dark UI preview artifact. | Automated state and visual-preview coverage. |
| GameData discovery | Recognize Aurora USB folder layouts and resolve a GameData root. | `MainFormTitleIdValidationTests.FindGameDataRootPath_RecognizesAuroraUsbFolderLayout`. | Helper-level coverage. Browse-dialog behavior remains manual. |
| Game scanning and Title IDs | Enumerate valid Title IDs, remove duplicates, sort deterministically, reject malformed IDs, and report a GameData path that disappears. | `GetGameTitleIds_ReturnsUniqueSortedValidTitleIds`; `FindAllGameFolders_RejectsNonHexTitleIdsBeforeUsingThemAsPaths`; `GameDataAvailabilityWorkflowTests.Scan_reports_a_GameData_path_that_disappears_after_a_successful_scan`. | Unit and UI coverage. Physical USB hot-unplug on Windows 10/11 remains owner verification. |
| Duplicate game installs | Apply artwork to every matching install folder without overwriting unrelated folders. | `ArtworkWorkflowTests.Cover_import_through_file_picker_saves_asset_to_every_matching_game_folder`; `OnlineAssetsWorkflowTests.XboxUnity_search_browse_and_apply_cover_uses_fixture_server_and_saves_to_all_matching_folders`; x360db UI workflow test. | Covered for tested import and provider paths. |
| Asset format and preservation | Read/write asset headers and image slots, preserve opaque bytes and unrelated slots, handle aliases, and retain all 20 screenshot slots. | `AssetFilePersistenceTests`, `AssetFileSharedDataTests`, and `AssetFileTextureValidationTests`. | Strong unit coverage, including sparse screenshots and confirmed damaged-asset repair with backup-before-write. |
| Local asset import | Import/replace cover, background, icon, banner, and screenshots into matching game folders. | `ArtworkWorkflowTests.Cover_import_through_file_picker_saves_asset_to_every_matching_game_folder`; `RemainingArtworkWorkflowTests.Background_icon_banner_and_screenshot_imports_save_to_all_matching_folders`. | UI automation covers the main import paths. |
| Online cover search and selection | Search by Title ID, browse returned covers, preview a result, and apply it to matching folders. | `XboxUnityClientTests`; `OnlineAssetsWorkflowTests.XboxUnity_search_browse_and_apply_cover_uses_fixture_server_and_saves_to_all_matching_folders`. | Provider and UI fixture coverage. Live provider check also passed. |
| Xbox 360 artwork | Retrieve and validate icon, banner, background, and gallery images, with provider fallback and safe save behavior. | `X360DbClientTests`; `OnlineAssetsWorkflowTests.X360Db_download_saves_background_icon_and_banner_to_every_matching_folder`; live gallery checks. | Provider and selected UI paths verified. |
| Original Xbox artwork | Resolve exact Title IDs, retrieve valid icons/backgrounds/screenshots, use exact-platform LaunchBox matches, and reject unrelated banners or corrupt images. | `OriginalXboxArtworkClientTests`; live Halo, Fable, Project Gotham, and LaunchBox checks. | Provider tests and live smoke coverage. No dedicated full Original Xbox UI automation test. |
| Download All Artwork | Process all available asset types, retain partial successes, and report unavailable types and folder errors. | `DownloadAllArtworkWorkflowTests.DownloadAllArtwork_keeps_successful_slots_and_reports_the_failed_slot`. | End-to-end published-executable UI coverage. Successful slots are retained when another slot fails. |
| Single-game screenshots and provider fallback | Gather title-specific gallery images, validate them, suppress duplicates, preserve order, save valid results, report partial failures, and stop on caller cancellation. | Eight `ScreenshotProviderOrchestrationTests` covering primary failure/IGDB fallback, malformed IGDB, cross-provider and existing-slot duplicates, mixed failures, and cancellation during primary lookup, primary download, IGDB fallback, and IGDB image download. | Deterministic in-process WinForms orchestration coverage plus live integration. |
| Batch screenshot progress and cancellation | Show per-game progress and counts, report failures, accept one cancellation request, and finish with an accurate terminal state. | `ScreenshotBatchProgressFormTests.ProgressDialog_ReportsCountsProgressFailuresAndCompletion`; `ScreenshotBatchCancellationWorkflowTests.Multi_game_batch_cancel_button_stops_the_active_provider_stage` with `primary-lookup`, `primary-image`, `igdb-search`, and `igdb-image` cases. | Published-executable multi-game cancellation is covered at every provider stage. |
| Metadata lookup and preview | Retrieve Xbox 360 and Original Xbox metadata, compare current values, and show only proposed changes before writing. | `MetadataWorkflowTests.Metadata_preview_can_be_cancelled_and_batch_field_selection_applies_only_selected_fields`; provider and preview-model tests. | Deterministic WinForms preview and cancel coverage. |
| Metadata field selection and batch apply | Let the user select fields, inspect changes, cancel safely, and apply selected changes atomically. | `MetadataWorkflowTests.Metadata_preview_can_be_cancelled_and_batch_field_selection_applies_only_selected_fields`; `ContentDbUpdaterTests.ApplyPreviewBatch_RejectsExternalEditsAndRollsBackTheWholeBatch`; `ApplyBatch_FailsAsAWhole_AndLeavesTheDatabaseUnchanged`. | WinForms selection/cancel/apply and writer rollback are covered. |
| content.db browsing and editing | Load tables, preserve SQLite types, edit only changed cells, detect external changes, and read saved values back. | `SqliteTableEditorTests`; `SqliteTableEditorTypeTests.LoadAndSave_PreservesNumericAndBlobColumnTypes`; `DatabaseWorkflowTests.Database_tab_edits_fixture_and_persists_change`. | Unit and one UI edit workflow verified. |
| Database backups and recovery | Create a consistent backup including WAL data, validate it, restore the exact pre-change state, and roll back failed transactions. | `ContentDbUpdaterTests.BackupDatabase_IncludesCommittedWalDataAndProducesHealthyCopy`; `BackupDatabase_CanRestoreTheExactPreChangeDatabase`; `BackupDatabase_WhenPromotionFails_PreservesSourceAndRemovesTemporaryBackup`; `ApplyPreviewBatch_WhenDatabaseWriteFails_RollsBackAllChangesAndKeepsRestorableBackup`; `ApplyPreviewBatch_WhenChildProcessTerminatesBeforeCommit_RollsBackAndKeepsRestorableBackup`. | Automated WAL, restore, promotion failure, malformed/missing source, and interrupted-transaction recovery coverage. #232 is closed. |
| Asset write failure handling | Preserve the original asset if a write is interrupted or a destination cannot be promoted. | `AssetFilePersistenceTests.Save_WhenDestinationIsLocked_PreservesOriginalAndRemovesTemporaryFile`; `Save_WhenTemporaryWriteIsInterrupted_PreservesOriginalAndRemovesTemporaryFile`; `Save_WhenPromotionIsDenied_PreservesOriginalAndRemovesTemporaryFile`; `Save_WhenDestinationDirectoryIsUnavailable_PreservesExistingDirectoryAndCleansTemporaryFile`. | Injected write interruption, locked file, denied promotion, and unavailable destination are covered with original-file preservation and temp cleanup. |
| Unsaved changes and navigation | Save, discard, or cancel when leaving an edited table without losing pending edits. | `DatabaseNavigationWorkflowTests.Unsaved_database_navigation_supports_cancel_discard_and_save`; `SqliteTableEditorTests.LoadTable_MarksDatabaseRowsAsUnchangedUntilTheUserEditsThem`. | WinForms Save/Discard/Cancel navigation is covered. |
| Provider cancellation | Stop in-flight screenshot metadata, search, and image requests when screenshot work is cancelled. | `ScreenshotProviderOrchestrationTests.CancellationDuringPrimaryLookup_StopsBeforeIgdbFallback`; `CancellationDuringPrimaryImageDownload_StopsBeforeIgdbFallback`; `CancellationDuringIgdbFallback_StopsBeforeImageDownloadAndDoesNotSave`; `CancellationDuringIgdbImageDownload_StopsBeforeSavingTheScreenshot`; `IgdbClientTests` cancellation tests; `X360DbClientTests.GetGameInfoAsync_HonorsCallerCancellationWithoutTryingFallback`. | IGDB and x360db screenshot paths propagate caller cancellation. XboxUnity cover search still relies on bounded timeouts and stale-result checks. |

### Stage 1 defects fixed

- **SQLite path parsing:** database paths were interpolated into SQLite connection strings. A valid path containing a semicolon could be parsed as connection options. `ContentDbUpdater` and `SqliteTableEditor` now use `SqliteConnectionStringBuilder`. Regression tests cover database preview, backup, update, and editor opening with semicolons in the path.
- **IGDB cancellation propagation:** the screenshot UI did not pass its cancellation token to IGDB search and image requests. The token now flows through Twitch token acquisition, IGDB search, and image download.
- **x360db screenshot cancellation propagation:** the screenshot UI now passes its cancellation token to x360db metadata and Marketplace gallery downloads. Caller cancellation is not swallowed as a reason to try another provider host.

### Remaining automated and owner checks

1. XboxUnity cover search and thumbnail loading still rely on bounded request timeouts and stale-result checks rather than immediate caller cancellation. This is documented and is not a current correctness failure.
2. Owner verification of the published executable on the Windows 10 PC and Windows 11 main PC remains open under #214. The user has already completed physical Xbox 360 verification and real content.db testing, so those are not outstanding tasks.
3. Final audit against merged `main` remains open under #224 after the prerequisite UI work is merged.

The source-level audit is for the release candidate branch and does not close #224's final merged-main requirement. All identified automated coverage gaps are now covered on the current candidate. The remaining gates are owner Windows 10/11 verification, visual review, and the final audit against merged `main`.

## Current conclusion

The last fully validated candidate commit is `17271e2dbb84de38bcefeabc9864e72a11b1b740`. Build and live integration run [52229181046](https://github.com/mamamiagit/Aurorix/actions/runs/52229181046) passed 295 unit tests, 35 Windows UI tests, NuGet audit, standalone executable publish and staged-path verification, and all live provider smoke tests. CodeQL run [52229181043](https://github.com/mamamiagit/Aurorix/actions/runs/52229181043) passed with 0 open repository alerts. PR #222 is merged. PR #229 remains open and in draft pending fresh validation against its synchronized main-based head. Issues #225, #226, #227, #230, #231, #232, #233, and #235 are closed. #214, #215, #223, #224, #228, and #234 remain open for owner, hardware, or merged-main gates. No version bump, merge to `main`, tag, or release publication was performed.


## Current-main audit refresh (2026-12-30)

This section supersedes earlier status statements in this historical report where they conflict with the current `main` baseline or later PR status. The reviewed production baseline remains `main` commit **84c193bda3b494e3be05e1c3090e9fe1bada6850** (version 0.9.5).

### Main-branch CI evidence

- Build and live integration [52684535930](https://github.com/mamamiagit/Aurorix/actions/runs/52684535930): passed. The run completed build, unit tests, NuGet dependency audit, self-contained Windows x64 publish, spaced-path staging, Windows UI automation, standalone executable verification, and live-provider smoke tests. Recorded test totals: **292/292 unit tests and 35/35 Windows UI tests**. Build reported 0 warnings and 0 errors.
- CodeQL [52684535933](https://github.com/mamamiagit/Aurorix/actions/runs/52684535933): passed.
- The live-integration job is configured as a separate job. Its recorded successful steps include XboxUnity cover retrieval, Internet Archive fallback, Original Xbox metadata integration, Xbox 360 / Original Xbox artwork provider checks, and diagnostics collection.

### Current workflow coverage status on main

| Workflow area | Main evidence and status | Remaining coverage or qualification |
|---|---|---|
| Startup, tabs, window/theme behavior | `MainWindowSmokeTests.Application_launches_and_exposes_primary_workflows`, title-bar theme tests, and populated Light/Dark preview coverage. **Verified for hosted Windows CI.** | Owner's exact standalone executable still needs Windows 10/11 launch and restart verification under #214. |
| GameData browse, auto-detect, scan, Title ID resolution, sorting, duplicate installs, and disconnected folders | Main has helper-level Title ID and Aurora USB layout tests plus `GameDataAvailabilityWorkflowTests.Scan_reports_a_GameData_path_that_disappears_after_a_successful_scan`. **Partial on main.** | Full UI discovery/auto-detect, malformed-layout feedback, duplicate-install selection, platform precedence, stale selection reset, and scan-to-import flow are implemented and tested on PR #246 only. Do not count those 37-UI-test branch results as main coverage until merge. See #245. |
| Local cover, background, icon, banner, screenshot import/replace | `ArtworkWorkflowTests.Cover_import_through_file_picker_saves_asset_to_every_matching_game_folder` and `RemainingArtworkWorkflowTests.Background_icon_banner_and_screenshot_imports_save_to_all_matching_folders`. **Verified for the tested fixture paths.** | These tests do not replace owner verification with copied real GameData. |
| Asset format, slots, source preservation, repair and write recovery | `AssetFilePersistenceTests`, `AssetFileSharedDataTests`, `AssetFileTextureValidationTests`, and `AssetFileRepairWorkflowTests`. **Strong unit coverage.** | No new source defect identified in this refresh. Physical Xbox BC3 verification and actual `content.db` testing are already complete; do not list them as pending. |
| Online artwork search, preview, selection, Download All Artwork | `OnlineAssetsWorkflowTests` fixture-server workflows and `DownloadAllArtworkWorkflowTests.DownloadAllArtwork_keeps_successful_slots_and_reports_the_failed_slot`. **Verified for covered provider and partial-failure paths.** | Provider availability and title-specific catalog coverage remain external and variable. |
| Screenshot retrieval, merging, progress and cancellation | `ScreenshotProviderOrchestrationTests`, `ScreenshotMergeTests`, `ScreenshotBatchProgressFormTests`, and `ScreenshotBatchCancellationWorkflowTests`. **Verified for covered provider stages.** | UI batch tests exercise cancellation at primary lookup/image and fallback search/image stages; live-provider success is point-in-time evidence. |
| Xbox 360 / Original Xbox metadata lookup and preview | Provider client tests plus `MetadataWorkflowTests.Metadata_preview_can_be_cancelled_and_batch_field_selection_applies_only_selected_fields`. **Verified for preview, selected fields and cancellation paths.** | No claim that every provider record has complete metadata. |
| Metadata batch apply and database write safety | `ContentDbUpdaterTests` covers stale-cell rejection, transaction rollback, backups and restore; `MetadataWorkflowTests` covers UI field selection. **Verified for tested transactional paths.** | Manual use of the exact standalone executable is under #214. |
| `content.db` browsing/editing and unsaved navigation | `DatabaseWorkflowTests.Database_tab_edits_fixture_and_persists_change` and `DatabaseNavigationWorkflowTests.Unsaved_database_navigation_supports_cancel_discard_and_save`. **Verified for tested UI paths.** | Owner has completed actual `content.db` testing; it is not a pending hardware task. |
| Settings persistence and legacy IGDB cleanup | On this main baseline, `AppSettings.SaveToFile` suppresses save exceptions and load behavior does not distinguish missing from malformed/inaccessible files. **Known P2 failure-reporting gap on main**, tracked by #259. | Combined fix is implemented on draft PR #261; it is not on main and must not be counted as merged/main coverage. |
| Error handling, cancellation, partial success | Explicit coverage exists in Download All Artwork, screenshot orchestration, metadata preview and database rollback tests. **Verified for the named cases, not every possible failure boundary.** | Continue to add targeted failure injection only where a real untested branch is identified; do not expand into speculative feature work. |

### PR-only work and integration status

- **PR #246 / issue #245:** latest PR head `4b0689941c5e5d3133089b95069ee50f81899e4b` has a passing Build/live-integration run [52782866724](https://github.com/mamamiagit/Aurorix/actions/runs/52782866724) with 292 unit tests and 37 Windows UI tests, plus NuGet audit, single-file publish/staging, executable verification and live integration. CodeQL [52782866735](https://github.com/mamamiagit/Aurorix/actions/runs/52782866735) passed. It covers USB auto-detection, duplicate IDs, platform grouping/precedence, malformed layouts, disconnected-path reset, keyboard navigation across platform groups, and scan-to-import to duplicate installs. PR #246 is open and unmerged; #245 remains open until the changes are merged and rechecked on main.
- **PR #261 / issue #259:** combined settings-persistence and IGDB-removal integration branch head `e81305066c30e4e0f9efb435447737f655b07759`. CodeQL [52803184559](https://github.com/mamamiagit/Aurorix/actions/runs/52803184559) passed. Build and live integration [52803184513](https://github.com/mamamiagit/Aurorix/actions/runs/52803184513) completed successfully, including restore, build, unit tests, dependency audit, single-file publish/staging, Windows UI automation, executable verification, and live provider smoke tests. CodeQL [52803184559](https://github.com/mamamiagit/Aurorix/actions/runs/52803184559) also passed. PR #261 remains a draft and unmerged, so this is PR-only validation, not main-branch evidence. PR #261 is draft and unmerged.
- PR #243 is this documentation-only audit update. No application behavior, version, tag, release, or main-branch state is changed by the report.

### Current audit conclusion

The 0.9.5 main baseline has broad automated coverage and green hosted CI, but the full acceptance criteria for #224 are **not yet complete**. The two concrete remaining integration items are the GameData UI coverage on #246 and settings failure handling on #261. Re-run the full Build, UI, live-integration and CodeQL checks against the resulting main commit after those changes are reviewed and merged. The exact standalone executable still requires owner Windows 10/11 verification under #214. Physical Xbox verification and actual `content.db` testing have already been completed. No merge, version bump, tag, or release is authorized by this audit update.


### CI status correction (2026-12-30 12:39 ET)

The PR #261 Build run [52803184513](https://github.com/mamamiagit/Aurorix/actions/runs/52803184513) has now completed successfully. Both the build and live-integration jobs passed, including the unit-test step, Windows UI automation, NuGet audit, single-file publish/staging, executable verification, XboxUnity, Internet Archive fallback, Original Xbox metadata, and Xbox 360 / Original Xbox artwork smoke tests. CodeQL [52803184559](https://github.com/mamamiagit/Aurorix/actions/runs/52803184559) also passed. PR #261 remains a draft and is not merged, so its results remain PR-only and do not alter the main baseline. The initial PR #243 check attempts were cancelled when the documentation branch was updated. The current head `037837552b572c0f411c94a0d77f79d0cff484dc` has CodeQL [52804422112](https://github.com/mamamiagit/Aurorix/actions/runs/52804422112) passed; Build/live integration [52804422110](https://github.com/mamamiagit/Aurorix/actions/runs/52804422110) completed its build, unit tests, dependency audit, publish, UI automation, and executable verification steps, with live-integration still running at the time of this update.


### Additional transaction-safety review: PR #249 / issue #248 (2026-12-30)

- Reviewed current PR head `ed6103f4a1aa4b3d82f4a0784f06ab9deaf3fb9f`. The workflow stages every replacement before modifying destinations, creates durable backups for damaged assets, snapshots existing destinations, promotes staged files, and rolls back earlier promotions in reverse order if a later promotion fails.
- The failure-injection test verifies byte-for-byte restoration of the earlier install and cleanup of stage/rollback files. Follow-up cleanup commits catch `SecurityException` during best-effort cleanup so cleanup does not mask the original save failure or discard recovery snapshots.
- Source review found no blocking defect in this pass. A remaining test gap is the rollback-itself-fails path: the implementation retains recovery snapshots and reports their paths, but that preservation behavior is not yet covered by a deterministic regression test.
- Earlier head `a1101cf9b4e1a7bb1a5b5357461422d00e7c8a9d` passed Build/live integration [52775183774](https://github.com/mamamiagit/Aurorix/actions/runs/52775183774) and CodeQL [52775183770](https://github.com/mamamiagit/Aurorix/actions/runs/52775183770). The latest cleanup-hardened head `ed6103f4a1aa4b3d82f4a0784f06ab9deaf3fb9f` has Build [52806178382](https://github.com/mamamiagit/Aurorix/actions/runs/52806178382) and CodeQL [52806178379](https://github.com/mamamiagit/Aurorix/actions/runs/52806178379) running. PR #249 remains open and unmerged.


### Uncompressed texture-format review: PR #257 / issue #234 (2026-12-30)

- Reviewed the A8R8G8B8 write path, 8-in-32 endian conversion, BGRA swizzle, 256-byte row alignment, 32-row surface padding, screenshot copy/move propagation, and compatibility handling for older identity-swizzle RGBA8 assets.
- Added a regression test that constructs a legacy-format asset (RGBA8, no endian conversion, identity swizzle, prior 32-texel pitch) and checks exact RGBA/alpha decoding: commit `73692828d871fc60dcb6745f4d7df2619d31a949`.
- Build [52806826646](https://github.com/mamamiagit/Aurorix/actions/runs/52806826646) and CodeQL [52806826669](https://github.com/mamamiagit/Aurorix/actions/runs/52806826669) are running on the new test commit. Previous Build [52787596733](https://github.com/mamamiagit/Aurorix/actions/runs/52787596733) and CodeQL [52787596926](https://github.com/mamamiagit/Aurorix/actions/runs/52787596926) passed.
- Physical Xbox 360/Aurora validation is still required for an uncompressed image with distinct red/blue regions and transparency, including a 900x600 cover. This is the explicit acceptance gate; PR #257 remains draft and must not be merged until the console result is recorded.

### Bundled offline catalog decision: PR #256 / issue #250

- User-approved implementation is PR #256, head `051aae05caa3bea2706957adca52ba9b945caf86`, which bundles only the newly sourced x360db Xbox 360 list and MobCat Original Xbox list, keeps imported/downloaded data authoritative, and restores `OfflineGameNameCatalog` as fallback. The older ISO2GOD lists are excluded.
- Build/live integration [52800152579](https://github.com/mamamiagit/Aurorix/actions/runs/52800152579) and CodeQL [52800152624](https://github.com/mamamiagit/Aurorix/actions/runs/52800152624) passed (299 unit tests, 35 Windows UI tests, dependency audit, single-file publish/executable verification, and live provider checks). PR #256 remains open and unmerged.
- The source repositories did not expose license files when checked. Attribution and provenance are documented, but redistribution permission has not been established. Treat this as a legal/permission review item; do not describe the datasets as permissively licensed.


### Rollback-failure recovery test completed: PR #249 / issue #248 (2026-12-30)

- The previously identified test gap is now covered on PR head `7b2e52b5e71c4e0b51f7886e6e860ed1804c219a`. The deterministic promotion delegate makes the second install fail and then makes restoration of the first install fail. The test asserts the original bytes remain in the retained `.rollback` snapshot, the damaged destination differs from the original, the error reports the exact recovery path, and stage files are cleaned.
- Compared directly against production main `84c193bda3b494e3be05e1c3090e9fe1bada6850`: 13 commits ahead, zero behind, and exactly two changed files (`AssetFileRepairWorkflow.cs` plus `AssetFileMultiInstallTransactionTests.cs`). The earlier catalog-removal entries are historical branch commits and are not in the current-main diff; the newly approved bundled CSV resources are not changed by this PR.
- CodeQL [52807240277](https://github.com/mamamiagit/Aurorix/actions/runs/52807240277) passed. Build [52807240297](https://github.com/mamamiagit/Aurorix/actions/runs/52807240297) has passed restore, build, unit tests, dependency audit, single-file publish/staging and is running Windows UI automation. Do not call the Build workflow fully passed until it completes.

### Legacy uncompressed compatibility test completed: PR #257 / issue #234 (2026-12-30)

- The new legacy RGBA8 identity-swizzle/no-endian-conversion compatibility test passed in Build/live integration [52806826646](https://github.com/mamamiagit/Aurorix/actions/runs/52806826646); CodeQL [52806826669](https://github.com/mamamiagit/Aurorix/actions/runs/52806826669) also passed.
- This validates automated decode compatibility only. The required physical Xbox 360/Aurora display test remains mandatory, so PR #257 remains draft and must not be merged before the console result is recorded.

### Audit documentation validation

- CodeQL [52806982124](https://github.com/mamamiagit/Aurorix/actions/runs/52806982124) passed for audit head `d85ed2ca30cdc84b3c5c1518a16e43286b3fa038`. Build [52806981750](https://github.com/mamamiagit/Aurorix/actions/runs/52806981750) passed build, unit tests, dependency audit, publish, UI automation and executable verification; its live-integration job was still running when this update was written.


### Consolidated multi-install repair coverage (PR #249 / #247, 2026-12-30)

- Ported PR #247's multiple-damaged-install backup test into PR #249 so it exercises the current transactional implementation. It verifies both original damaged files are backed up byte-for-byte, both replacements reopen without damage, and the expected image data is present.
- Current PR #249 head: `7087545ea57853fb0018b23ed004bc3b16bb6468`. Compared directly to main `84c193bda3b494e3be05e1c3090e9fe1bada6850`: 14 commits ahead, zero behind, exactly three changed files (transaction workflow, transaction tests, repair workflow tests). Build [52808158634](https://github.com/mamamiagit/Aurorix/actions/runs/52808158634) and CodeQL [52808158642](https://github.com/mamamiagit/Aurorix/actions/runs/52808158642) are running. PR #247's isolated test is now functionally superseded by the port; it remains open pending an explicit close decision.


### Small-scope PR review pass (2026-12-30)

- **#239 theme toggle icon:** reviewed transparent crescent geometry and pixel assertions for the light-theme cutout and dark-theme sun. Build/live integration [52782958212](https://github.com/mamamiagit/Aurorix/actions/runs/52782958212) and CodeQL [52782958104](https://github.com/mamamiagit/Aurorix/actions/runs/52782958104) passed. No blocker found.
- **#241 GitHub release action pin:** reviewed the single immutable SHA update to softprops/action-gh-release v3.1.1. Build/live integration [52692797488](https://github.com/mamamiagit/Aurorix/actions/runs/52692797488) and CodeQL [52692797496](https://github.com/mamamiagit/Aurorix/actions/runs/52692797496) passed. No blocker found.
- **#244 Dependabot cleanup:** reviewed removal of the missing `/rust` Cargo target while preserving NuGet and GitHub Actions update targets. Build/live integration [52692781713](https://github.com/mamamiagit/Aurorix/actions/runs/52692781713) and CodeQL [52692781757](https://github.com/mamamiagit/Aurorix/actions/runs/52692781757) passed. The next scheduled Dependabot run remains the operational confirmation that the missing-manifest failure is gone.
- All three PRs remain open and unmerged. No blocker found in this pass.


### Latest audit and transaction validation update (2026-12-30)

- **Audit PR #243, head `c540998d1789e7e0cd4d87246582e550c3deeb8c`:** Build/live integration [52808402269](https://github.com/mamamiagit/Aurorix/actions/runs/52808402269) passed. The Build job recorded 292 unit tests and 35 Windows UI tests, zero build warnings/errors, NuGet dependency audit, single-file Windows x64 publish/staging, and executable verification. The separate live-integration job also passed. CodeQL [52808402333](https://github.com/mamamiagit/Aurorix/actions/runs/52808402333) passed. These results validate the documentation branch only; they do not alter the main baseline.
- **Multi-install transaction PR #249, head `e90523c06dd22ea403e6b7ad48be6b2e61f2e132`:** direct comparison with main `84c193bda3b494e3be05e1c3090e9fe1bada6850` is 15 commits ahead, zero behind, and exactly three changed files. New deterministic coverage verifies rollback removes a newly created earlier destination if a later install promotion fails, while preserving the later destination byte-for-byte. It joins the existing coverage for restoration of existing destinations, retained recovery snapshots when rollback itself fails, and byte-for-byte backups for multiple damaged assets. CodeQL [52808978780](https://github.com/mamamiagit/Aurorix/actions/runs/52808978780) passed. Build [52808978798](https://github.com/mamamiagit/Aurorix/actions/runs/52808978798) passed restore, build, unit tests, NuGet audit, and single-file publish/staging; Windows UI automation is still running. PR #249 remains open and unmerged.
- PR #247 remains open but its multi-damaged-install test has been ported into #249. No PR was merged or closed, and no version, tag, or release was changed.


### Rollback failure without a prior destination (PR #249, 2026-12-30)

- Source review found that if rollback cannot delete a newly created destination (one that had no pre-save original), the previous error text incorrectly implied an original recovery snapshot existed.
- Updated the failure detail to identify the newly created destination and state that manual cleanup may be needed. The aggregate error now directs users to review rollback details and any retained recovery paths without assuming a snapshot exists.
- Added a Windows failure-injection regression: the first install is initially missing the asset; its promoted file is held open to prevent deletion; the later install promotion is forced to fail. The test verifies the error identifies the path/manual-cleanup condition and the later destination remains byte-for-byte unchanged.
- Current PR #249 head `bc8f1827b33fcc3ebf57f34b7b93de79e2f295de`, 18 commits ahead and zero behind production main `84c193bda3b494e3be05e1c3090e9fe1bada6850`, exactly three files changed. Build [52809975884](https://github.com/mamamiagit/Aurorix/actions/runs/52809975884) and CodeQL [52809976023](https://github.com/mamamiagit/Aurorix/actions/runs/52809976023) are running. PR remains open and unmerged.


### Bundled game-list redistribution review (#262)

- Created follow-up issue [#262](https://github.com/mamamiagit/Aurorix/issues/262) because neither the x360db nor MobCat upstream repository exposed a license file during review.
- The user-approved decision to bundle the new CSV datasets remains in place. This issue does not undo that product decision or change the runtime import precedence.
- Attribution and source provenance do not establish redistribution permission. The issue tracks checking linked upstream terms, obtaining written permission if needed, or replacing the data with a source whose terms permit redistribution. Do not claim a permissive license unless the actual terms are verified.
