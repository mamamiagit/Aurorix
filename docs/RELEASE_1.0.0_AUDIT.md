# Aurorix 1.0.0 Release Audit

## Current C# priority review (2026-12-28)

The validation snapshot is `ui/csharp-priority-finalization-v2` at `3f7950de31cf1d569c68abbef71ae919e264862f`. It is a fast-forward descendant of PR #229's release-hardening branch. The successful CI run tested this exact code commit.

- Unit tests: **286 passed, 0 failed, 0 skipped**.
- Windows UI automation: **34 passed, 0 failed, 0 skipped**. The four multi-game screenshot-batch cancellation stages all passed: `primary-lookup`, `primary-image`, `igdb-search`, and `igdb-image`. The mixed-result Download All Artwork workflow also passed.
- NuGet vulnerability audit: **0 moderate/low and 0 high/critical advisory entries** across the application, unit-test, UI-test, and integration-test projects.
- CodeQL: completed successfully. The exported SARIF contains **0 findings**, and the repository alert export reports 0 open alerts.
- Single-file Windows x64 publish and staging passed. `Aurorix-win-x64.exe` is 62,010,777 bytes. SHA-256: `2e7db27ffc19da7605cd70609eba29afa549fd7e5a8d03965c5ab2bf23436d25`. The checksum was independently recomputed and matched the staged `.sha256` file.
- Live integration passed: XboxUnity live cover retrieval, Internet Archive fallback, Original Xbox metadata integration, and the multi-provider Xbox 360/Original Xbox artwork smoke tests.
  - XboxUnity cover smoke: 2.55 seconds, 7 requests, 7 responses, no transport or HTTP failures, 1 cache hit.
  - Internet Archive fallback: 8.42 seconds, 11 request attempts, 6 responses, 1 retry. The smoke intentionally disables XboxUnity via localhost port 1. The two XboxUnity connection failures and three redundant Archive probes cancelled after a result was found were expected. Fallback completed successfully.
  - Multi-provider smoke: 7.88 seconds, 80 requests, 80 responses, no transport failures or retries. Nine 404s were expected missing MobCat screenshot files; the overall smoke passed.
- FluentIcons.WinForms 2.1.348-preview and FluentIcons.Common 2.1.348 remain pinned dependencies. Both the wrapper and upstream Microsoft Fluent UI System Icons have MIT license files bundled in the executable package. The WinForms package remains prerelease, with no stable WinForms version listed on NuGet at audit time.
- Routine UI video recordings are not generated or required. The UI artifact contains the TRX results and selected screenshots only. The historical one-time recording remains historical evidence.
- CI evidence: [Build and live integration](https://github.com/mamamiagit/Aurorix/actions/runs/52221904299), [CodeQL](https://github.com/mamamiagit/Aurorix/actions/runs/52221904355), [Windows UI results and screenshots](https://github.com/mamamiagit/Aurorix/actions/runs/52221904299/artifacts/18020936193), [NuGet audit](https://github.com/mamamiagit/Aurorix/actions/runs/52221904299/artifacts/18021430583), [network diagnostics](https://github.com/mamamiagit/Aurorix/actions/runs/52221904299/artifacts/18021705053), [Windows x64 executable package](https://github.com/mamamiagit/Aurorix/actions/runs/52221904299/artifacts/18020342598), and [CodeQL SARIF audit](https://github.com/mamamiagit/Aurorix/actions/runs/52221904355/artifacts/18019254563).
- The current branch remains unmerged. No version bump, tag, GitHub release, or merge to `main` was performed. Windows 10/11 owner-desktop verification and final visual review still require your PC.

**Audit target:** C# WinForms 1.0.0 candidate, validated on `ui/csharp-priority-finalization-v2`  
**Validated code commit:** `3f7950de31cf1d569c68abbef71ae919e264862f`  
**Release-hardening base:** `release/1.0.0-hardening` at `d86b72d8f61386d6832be206555dddaf4596081e` before this fast-forward  
**Base `main` commit at review:** `1a2429d484ac0b188439f56a153e9618005e7b45`  
**Branch relationship:** The validation branch is a fast-forward descendant of PR #229's release-hardening branch and includes the C# priority fixes. PR #229 remains draft and unmerged. No changes are merged into `main`.  
**Build and live-integration CI:** [Run 52221904299](https://github.com/mamamiagit/Aurorix/actions/runs/52221904299)  
**CodeQL CI:** [Run 52221904355](https://github.com/mamamiagit/Aurorix/actions/runs/52221904355)  
**Status:** 286 unit tests, 34 Windows UI tests, NuGet audit, CodeQL, single-file publish, and all live-provider integration smoke tests passed. Windows 10/11 owner-desktop verification and final visual review remain open.

## Additional review-branch verification (2026-12-28)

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
- Stage 1 security/dependency/license review #227 is complete and closed. Screenshot-provider orchestration #231 is complete and closed. #230 remains open for full Download All Artwork orchestration and multi-game screenshot batch cancellation. #232 remains open for deterministic SQLite backup-promotion failure injection. Synchronous asset/database write methods do not expose cancellation tokens, so once a write starts it completes or fails through atomic asset replacement or SQLite transaction rollback.
- The owner has already completed physical Xbox 360 verification and actual `content.db` testing. Windows 10/11 verification of the exact release executable remains open under #214. Final review of the draft UI PR remains open under #215, and #224 still requires the final audit against merged `main`.

The previous candidate and historical provider results below remain useful as earlier evidence. The build, UI, security, live-provider results, and executable checksum above supersede earlier candidate values.

## Product and release boundary

The 1.0.0 target remains the established C# WinForms application. The Rust rewrite remains separate and is not the 1.0.0 release target. The project and changelog still report version 0.9.5. This work does not bump the version, create a tag, publish a GitHub release, or merge a pull request.

PR #222 is the UI refinement draft based on `main`. PR #229 is the release-hardening draft based on the latest PR #222 head. GitHub reports both PRs as mergeable. Both remain draft and unmerged.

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
2. **#215 / PR #222:** Owner visually reviews the published Light/Dark populated UI previews, including main artwork, Online Assets, Advanced Database, Metadata, and batch screenshot progress dialog. Owner approval is still required before merge.
3. **#223:** Release epic remains open until manual and owner gates are evidenced.
4. **#224:** The candidate-branch audit and granular coverage map are recorded here. Remaining UI automation gaps are listed below. Final audit against merged main is still required.
5. **#225:** Deterministic provider tests and live provider checks passed on the audited candidate. Screenshot-batch cancellation now reaches IGDB and x360db metadata/gallery requests. XboxUnity cover search still relies on bounded timeouts and stale-result checks rather than immediate caller cancellation. Recheck providers when preparing the release because availability remains external.
6. **#226:** Automated asset/SQLite safeguards, WAL backup, restore, transaction rollback, and semicolon-path regression tests passed. The owner has already completed real content.db testing. Keep this issue open for final PR review and merged-main verification, not for repeating the completed console/database checks.
7. **#227:** The transitive NuGet audit is clean, license notices are bundled, and CodeQL security-extended analysis completed successfully with SARIF uploaded. The repository alerts API returned 0 open CodeQL alerts on the audited commit. Future MobCat database redistribution requires maintainer clarification.
8. **#228:** Documentation now records the actual providers, supported Windows caveats, credential storage, and release limitations. Owner must approve final support claims.
9. **Release approval:** Owner explicitly approves merging PR #222 and PR #229, setting version 1.0.0, tagging, and publishing. None of these actions has been performed.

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
| Asset format and preservation | Read/write asset headers and image slots, preserve opaque bytes and unrelated slots, handle aliases, and retain all 20 screenshot slots. | `AssetFilePersistenceTests`, `AssetFileSharedDataTests`, and `AssetFileTextureValidationTests`. | Strong unit coverage, including sparse screenshots and damaged-file rejection. |
| Local asset import | Import/replace cover, background, icon, banner, and screenshots into matching game folders. | `ArtworkWorkflowTests.Cover_import_through_file_picker_saves_asset_to_every_matching_game_folder`; `RemainingArtworkWorkflowTests.Background_icon_banner_and_screenshot_imports_save_to_all_matching_folders`. | UI automation covers the main import paths. |
| Online cover search and selection | Search by Title ID, browse returned covers, preview a result, and apply it to matching folders. | `XboxUnityClientTests`; `OnlineAssetsWorkflowTests.XboxUnity_search_browse_and_apply_cover_uses_fixture_server_and_saves_to_all_matching_folders`. | Provider and UI fixture coverage. Live provider check also passed. |
| Xbox 360 artwork | Retrieve and validate icon, banner, background, and gallery images, with provider fallback and safe save behavior. | `X360DbClientTests`; `OnlineAssetsWorkflowTests.X360Db_download_saves_background_icon_and_banner_to_every_matching_folder`; live gallery checks. | Provider and selected UI paths verified. |
| Original Xbox artwork | Resolve exact Title IDs, retrieve valid icons/backgrounds/screenshots, use exact-platform LaunchBox matches, and reject unrelated banners or corrupt images. | `OriginalXboxArtworkClientTests`; live Halo, Fable, Project Gotham, and LaunchBox checks. | Provider tests and live smoke coverage. No dedicated full Original Xbox UI automation test. |
| Download All Artwork | Process all available asset types, retain partial successes, and report unavailable types and folder errors. | Provider unit tests and the individual artwork UI workflows. | Partial. No dedicated end-to-end UI test exercises the complete Download All orchestration and partial-failure flow. |
| Single-game screenshots and provider fallback | Gather title-specific gallery images, validate them, suppress duplicates, preserve order, save valid results, report partial failures, and stop on caller cancellation. | Eight `ScreenshotProviderOrchestrationTests` covering primary failure/IGDB fallback, malformed IGDB, cross-provider and existing-slot duplicates, mixed failures, and cancellation during primary lookup, primary download, IGDB fallback, and IGDB image download. | Deterministic in-process WinForms orchestration coverage plus live integration. |
| Batch screenshot progress and cancellation | Show per-game progress and counts, report failures, accept one cancellation request, and finish with an accurate terminal state. | `ScreenshotBatchProgressFormTests.ProgressDialog_ReportsCountsProgressFailuresAndCompletion`; `ProgressDialog_CancelButtonRaisesOneRequestAndWaitsForBatchCompletion`. | Progress-dialog behavior is tested. A full multi-game UI run with a real cancellation during each provider stage is not automated. |
| Metadata lookup and preview | Retrieve Xbox 360 and Original Xbox metadata, compare current values, and show only proposed changes before writing. | `MetadataWorkflowTests.Metadata_preview_can_be_cancelled_and_batch_field_selection_applies_only_selected_fields`; provider and preview-model tests. | Deterministic WinForms preview and cancel coverage. |
| Metadata field selection and batch apply | Let the user select fields, inspect changes, cancel safely, and apply selected changes atomically. | `MetadataWorkflowTests.Metadata_preview_can_be_cancelled_and_batch_field_selection_applies_only_selected_fields`; `ContentDbUpdaterTests.ApplyPreviewBatch_RejectsExternalEditsAndRollsBackTheWholeBatch`; `ApplyBatch_FailsAsAWhole_AndLeavesTheDatabaseUnchanged`. | WinForms selection/cancel/apply and writer rollback are covered. |
| content.db browsing and editing | Load tables, preserve SQLite types, edit only changed cells, detect external changes, and read saved values back. | `SqliteTableEditorTests`; `SqliteTableEditorTypeTests.LoadAndSave_PreservesNumericAndBlobColumnTypes`; `DatabaseWorkflowTests.Database_tab_edits_fixture_and_persists_change`. | Unit and one UI edit workflow verified. |
| Database backups and recovery | Create a consistent backup including WAL data, validate it, restore the exact pre-change state, and roll back failed transactions. | `ContentDbUpdaterTests.BackupDatabase_IncludesCommittedWalDataAndProducesHealthyCopy`; `BackupDatabase_CanRestoreTheExactPreChangeDatabase`; `BackupDatabase_RejectsMissingSourceWithoutCreatingAnEmptyDatabase`; `BackupDatabase_WhenSourceIsMalformed_PreservesSourceAndRemovesTemporaryBackup`; `ApplyPreviewBatch_WhenDatabaseWriteFails_RollsBackAllChangesAndKeepsRestorableBackup`. | Automated WAL, restore, malformed/missing source, and mid-batch rollback coverage. Backup-promotion failure injection remains tracked in #232. |
| Asset write failure handling | Preserve the original asset if a write is interrupted or a destination cannot be promoted. | `AssetFilePersistenceTests.Save_WhenDestinationIsLocked_PreservesOriginalAndRemovesTemporaryFile`; `Save_WhenTemporaryWriteIsInterrupted_PreservesOriginalAndRemovesTemporaryFile`; `Save_WhenPromotionIsDenied_PreservesOriginalAndRemovesTemporaryFile`; `Save_WhenDestinationDirectoryIsUnavailable_PreservesExistingDirectoryAndCleansTemporaryFile`. | Injected write interruption, locked file, denied promotion, and unavailable destination are covered with original-file preservation and temp cleanup. |
| Unsaved changes and navigation | Save, discard, or cancel when leaving an edited table without losing pending edits. | `DatabaseNavigationWorkflowTests.Unsaved_database_navigation_supports_cancel_discard_and_save`; `SqliteTableEditorTests.LoadTable_MarksDatabaseRowsAsUnchangedUntilTheUserEditsThem`. | WinForms Save/Discard/Cancel navigation is covered. |
| Provider cancellation | Stop in-flight screenshot metadata, search, and image requests when screenshot work is cancelled. | `ScreenshotProviderOrchestrationTests.CancellationDuringPrimaryLookup_StopsBeforeIgdbFallback`; `CancellationDuringPrimaryImageDownload_StopsBeforeIgdbFallback`; `CancellationDuringIgdbFallback_StopsBeforeImageDownloadAndDoesNotSave`; `CancellationDuringIgdbImageDownload_StopsBeforeSavingTheScreenshot`; `IgdbClientTests` cancellation tests; `X360DbClientTests.GetGameInfoAsync_HonorsCallerCancellationWithoutTryingFallback`. | IGDB and x360db screenshot paths propagate caller cancellation. XboxUnity cover search still relies on bounded timeouts and stale-result checks. |

### Stage 1 defects fixed

- **SQLite path parsing:** database paths were interpolated into SQLite connection strings. A valid path containing a semicolon could be parsed as connection options. `ContentDbUpdater` and `SqliteTableEditor` now use `SqliteConnectionStringBuilder`. Regression tests cover database preview, backup, update, and editor opening with semicolons in the path.
- **IGDB cancellation propagation:** the screenshot UI did not pass its cancellation token to IGDB search and image requests. The token now flows through Twitch token acquisition, IGDB search, and image download.
- **x360db screenshot cancellation propagation:** the screenshot UI now passes its cancellation token to x360db metadata and Marketplace gallery downloads. Caller cancellation is not swallowed as a reason to try another provider host.

### Remaining automated coverage gaps

1. No dedicated UI automation for the full Download All Artwork orchestration and its partial-failure reporting.
2. No end-to-end multi-game screenshot batch UI test that cancels during each provider stage. The progress dialog and single-game provider cancellation paths are tested separately.
3. XboxUnity cover search and thumbnail loading still rely on bounded request timeouts and stale-result checks rather than immediate caller cancellation.
4. A deterministic SQLite backup-promotion failure test remains open under #232. Asset write interruption, locked destination, denied promotion, and unavailable destination paths are covered.
5. Owner verification of the published executable on the Windows 10 PC and Windows 11 main PC remains open. The user has already completed physical Xbox 360 verification and real content.db testing, so those are not outstanding tasks.

The source-level audit is for the release candidate branch and does not close #224's final merged-main requirement. These coverage gaps must be either addressed with tests or explicitly accepted/tracked before the release-readiness issue is closed.

## Current conclusion

The current candidate commit `41b1749e4e289d1c56e9a0da0e64f490092f1ab8` passed the Windows build, 246 unit tests, 27 UI tests, NuGet vulnerability audit, CodeQL security-extended analysis with 0 open alerts, live provider integration, and standalone executable staging/checksum validation. The runner was Windows Server 2025 at 1920 × 1080, not an owner Windows 10/11 desktop. PR #222 and PR #229 remain draft, open, and mergeable. #227 and #225 are closed. #231 is closed after the deterministic screenshot-provider suite passed. #230, #232, #224, #226, #228, #214, and #215 remain open for the specific gaps or owner gates listed above. No version bump, merge, tag, or release publication was performed.
