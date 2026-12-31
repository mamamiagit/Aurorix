# Aurorix 1.0.0 Release Audit

## Current integration candidate status (2026-12-31)

**Candidate branch:** `integration/pr-246-256-261`  
**Validated application/workflow head:** `fd5f828a7c44863cc7fc307ae6f315fcb6c11aac`  
**Production baseline:** `main` at `84c193bda3b494e3be05e1c3090e9fe1bada6850`  
**Branch comparison at the validated head:** 157 commits ahead of `main`, 0 behind; 114 changed paths.

### Candidate validation

- Build and live-integration run [52921615430](https://github.com/mamamiagit/Aurorix/actions/runs/52921615430) passed on the validated application/workflow head: **316 unit tests**, **33 Windows UI tests**, NuGet dependency audit with 0 moderate/low and 0 high/critical advisories, self-contained Windows x64 publish, staging in a path containing spaces, and executable verification. Build reported 0 warnings and 0 errors.
- Live provider integration passed: XboxUnity returned and decoded three cover images; the forced Internet Archive fallback passed; Original Xbox metadata preview/write/read-back passed; Xbox 360 screenshot gallery and Original Xbox artwork provider checks passed. Artwork network diagnostics were collected.
- Validation artifact: `Aurorix-win-x64.exe`, 62,103,221 bytes; SHA-256 `0e8771db8e3eb2b724dfd85319e34e1ada4264278504406f702777d3aa133488`. The downloaded executable was independently hashed against the packaged `.sha256` sidecar. This is a CI validation artifact, not a published release.
- CodeQL run [52921615351](https://github.com/mamamiagit/Aurorix/actions/runs/52921615351) (PR) passed with security-extended queries, SARIF upload, and 0 open alerts (0 high/critical, 0 moderate). CodeQL now uses manual build tracing and explicitly builds all four C# projects (application, unit tests, UI tests, and integration tests) before analysis. This replaces the earlier autobuild selection that reported 41/92 C# files; the new run does not publish a separate exact extracted-file count.

### Latest settings/theme validation (2026-12-31)

- The candidate adds a dedicated Settings window with Appearance, Artwork, and other preference sections; configurable accent colors; settings import/export; database backup listing/creation/restore/retention; diagnostics ZIP export; and persisted window layout/last-tab preferences.
- Settings persistence failure reporting and theme customization have dedicated unit/UI coverage. The latest Build run passed **316/316 unit tests** and **33/33 Windows UI tests**.
- The standalone executable was downloaded from Build run 52921615430 and its SHA-256 was independently checked against the packaged sidecar. This is still a candidate validation artifact and not a release.
- Build and CodeQL passed on the same validated head. NuGet audit reported zero advisory entries across application, unit-test, UI-test, and integration-test projects.
### Completed candidate work

- PR #261's IGDB removal and settings-persistence changes are present in this branch. The active IGDB client/provider and credential UI are removed. Existing settings files are checked for obsolete IGDB keys and rewritten without those keys while preserving supported preferences. If migration cannot be written, the preferences remain active for the session and a warning is shown.
- Settings load/save failure handling is covered by deterministic unit tests and Windows UI automation. The latest candidate suite passed.
- The GameData discovery tests, offline bundled catalog fallback, multi-install artwork rollback safety, theme icon fix, immutable GitHub Action pin, Dependabot cleanup, and integration-branch CodeQL trigger are included.
- PR #246, #256, and #261 heads are ancestors of this candidate. PR #249's transaction-safety implementation was ported into the candidate as a separate integration commit; its original head is not an ancestor because it was cherry-picked/translated during integration.
- Consolidated draft PR [#264](https://github.com/mamamiagit/Aurorix/pull/264) now targets `main`. Constituent PRs #246, #249, #256, and #261 were closed as integrated into this candidate. PR #257 is intentionally excluded. Its uncompressed A8R8G8B8 change still requires the physical Xbox 360 verification recorded in #234; the PR is based on the former `AuroraAssetTool/AssetFormat` path and must be ported to `Aurorix/AssetFormat` after that check rather than merged directly.

### Focused follow-up PRs (not yet merged)

- [#272](https://github.com/mamamiagit/Aurorix/pull/272) adds the contributor/parallel-agent workflow. Build and live integration [52919436995](https://github.com/mamamiagit/Aurorix/actions/runs/52919436995) and CodeQL [52919436999](https://github.com/mamamiagit/Aurorix/actions/runs/52919436999) passed.
- [#273](https://github.com/mamamiagit/Aurorix/pull/273) documents protected `content.db` fields and the `LiveRating`/`LiveRaters`/`GenreFlag` rules. Build and live integration [52919484562](https://github.com/mamamiagit/Aurorix/actions/runs/52919484562) and CodeQL [52919484549](https://github.com/mamamiagit/Aurorix/actions/runs/52919484549) passed.
- [#274](https://github.com/mamamiagit/Aurorix/pull/274) adds independent weekly/manual provider health checks. Build and live integration [52919554557](https://github.com/mamamiagit/Aurorix/actions/runs/52919554557) and CodeQL [52919554581](https://github.com/mamamiagit/Aurorix/actions/runs/52919554581) passed. The schedule becomes active only after the workflow reaches the default branch.
- [#275](https://github.com/mamamiagit/Aurorix/pull/275) adds the offline feature audit, including the background game-list refresh behavior and the remaining system-wide offline-test gap. Build and live integration [52921621547](https://github.com/mamamiagit/Aurorix/actions/runs/52921621547) and CodeQL [52921621633](https://github.com/mamamiagit/Aurorix/actions/runs/52921621633) passed.
- All four PRs target the integration candidate branch, are ready for review, and remain unmerged. They are separate from PR #264's existing consolidated candidate; no changes were merged into `main`.

### Audit and release gate status

- The source-level end-to-end review and workflow-to-test coverage map in this report have been refreshed for the integration candidate. The separate offline feature audit in PR #275 documents local-feature coverage and explicitly keeps the OS-level network-disabled end-to-end check open. This does **not** satisfy #224's explicit requirement to audit a named, merged `main` commit. That final audit cannot be completed without merging the candidate to `main`; no such merge has been performed or is authorized by this work.
- #228's documentation has been refreshed against the candidate. Final release metadata, supported-Windows claims, and the published checksum must be generated from the exact owner-approved release artifact; the current CI executable is only a validation artifact.
- Owner-controlled checks remain: #214 exact executable smoke testing on Windows 10 and Windows 11; #234 uncompressed artwork color/alpha verification on a physical Xbox 360. Previously completed BC3 hardware validation and actual `content.db` testing remain complete.
- FluentIcons.WinForms remains pinned to the existing prerelease package pending an explicit owner decision. Do not change it without approval.
- Bundled x360db and MobCat catalog attribution/provenance remains documented in #262. No formal upstream license was found in the inspected source files; attribution is not treated as redistribution permission.
- Release recommendation remains **HOLD**. No merge to `main`, version bump, tag, or release publication was performed.

---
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
| Original Xbox metadata | Exact Title ID matching, 64 MiB size cap, SQLite integrity, workbook validation, retries, cancellation, invalid HTML rejection, MobCat website-to-official-GitHub fallback, and last-known-good cache retention | Recheck both MobCat endpoints and cached-database behavior when preparing the final release. |
| Database editor | SQLite table, row key, edit tracking and type tests; populated content.db UI capture | Manually edit a disposable row and inspect the resulting database. |
| Database backup and recovery | SQLite backup API, staged temp backup, `PRAGMA quick_check`, WAL preservation and restore tests | Perform one backup/edit/restore cycle using disposable content.db in the published executable. |
| Unsaved edit tracking | Freshly loaded DataTable rows now call `AcceptChanges()`; regression verifies loaded rows are Unchanged until edited | Confirm in the user's published build during manual database workflow test. |
| Settings preferences | Dark mode, cover resize, compression, atomic settings write, and removal of obsolete IGDB credential fields from older settings files | Verify supported preferences persist across restart under the user's Windows account. |
| Provider/network security | Size caps, HTTPS/same-host redirect restrictions, malformed response rejection, image decode checks, fallback diagnostics | Keep live checks visible and investigate provider outages as they occur. |

## Provider and network safeguards

The production clients reject malformed and oversized payloads, validate downloaded images before reporting success, constrain redirects to trusted HTTPS hosts, and preserve existing validated cache entries when refresh fails.

The Original Xbox Title ID client uses the MobCat XboxIDs website endpoint first for runtime SQLite metadata. If that endpoint is unavailable or returns invalid content, it tries the same database published in MobCat's own official GitHub repository. Both sources are subject to the 64 MiB response limit, SQLite header/schema checks, and `PRAGMA quick_check`. A previously valid cache is retained if both sources fail. This runtime database is separate from the bundled MobCat CSV game-name fallback and is not bundled with Aurorix.

XboxUnity redirects are followed explicitly. A legacy HTTP URL is upgraded only when the destination is already on the trusted provider/archive host; untrusted HTTP destinations are rejected. Other provider clients enforce their own trusted-host and HTTPS policies.

## Data integrity safeguards

The audit now includes regression coverage for these behaviors:
- Artwork assets are written to a temporary file and only replace the destination after the output is complete. A locked-destination test verifies the old file remains byte-for-byte intact and temporary files are cleaned up.
- SQLite backups are created under a temporary name, validated with `PRAGMA quick_check`, and then promoted to the final backup name.
- WAL-backed backups retain committed records that have not yet been checkpointed.
- A backup restore test checks that the restored database contains the pre-change values while the original retains post-change values.
- Database tables loaded into the editor are accepted as the unchanged baseline. User cell edits still mark the DataTable as modified.
- Metadata updates retain preview validation, stale-change checks, transaction rollback, and backup-before-write behavior.
- Settings writes use a temporary file. Obsolete IGDB credential fields are removed when older settings files are loaded, while supported preferences are retained.

Automated coverage is not a replacement for testing against copies of the user's actual data.

## Security and dependency review

The NuGet workflow audits transitive dependencies for the application and all three test projects. The final run reported zero vulnerable package advisories and uploaded its JSON audit and complete package inventory. The release workflow includes the project MIT license and applicable third-party license notices.

The application uses FluentIcons.WinForms 2.1.348-preview and transitive FluentIcons.Common 2.1.348 to render Microsoft Fluent UI System Icons. The wrapper and upstream icon set are MIT-licensed, with both license texts bundled in the release package. The WinForms package remains prerelease and no stable WinForms version was listed on NuGet at the time of this audit. This remains a pinned dependency risk. SkiaSharp remains a runtime dependency for image processing and rasterization.

A separate GitHub CodeQL workflow now analyzes the C# source with the security-extended query suite. The PR CodeQL run [52146489521](https://github.com/mamamiagit/Aurorix/actions/runs/52146489521) completed successfully and uploaded SARIF. The repository alerts API returned 0 open alerts, including 0 high/critical and 0 moderate alerts. This is a point-in-time result, not a guarantee that future code changes will remain clean. The zero-advisory NuGet report is a separate dependency check.

The MobCat Original Xbox game-list repository describes its data as downloadable and intended for use in Xbox projects; no separate repository license file was found during review. Aurorix credits and uses the repository as a source for its bundled tab-delimited offline game-name fallback. The separate MobCat XboxIDs SQLite service remains a runtime metadata source and is downloaded/cached independently. x360db likewise describes itself as an open-source archive and is credited as the Xbox 360 fallback-list source. No specific license is asserted for either bundled dataset, and attribution does not establish ownership of underlying third-party material. The current project decision is to retain both attributed catalogs, monitor maintainer feedback, and remove or replace an affected dataset if its maintainer objects. See issue #262 and `Aurorix/Resources/SOURCES.md`.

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
7. **#227:** The transitive NuGet audit is clean, license notices are bundled, and CodeQL security-extended analysis completed successfully with SARIF uploaded. The repository alerts API returned 0 open CodeQL alerts on the audited commit. The separate MobCat XboxIDs SQLite service is used for runtime metadata lookup and is not bundled; any future plan to redistribute that database would be reviewed separately.
8. **#228:** Documentation now records the actual providers, supported Windows caveats, credential storage, and release limitations. Owner must approve final support claims.
9. **Release approval:** PR #222 is merged. PR #229 remains unmerged pending final validation. Setting version 1.0.0, tagging, and publishing remain separate owner-approved release actions.

## Stage 1 detailed workflow and regression audit

This coverage map distinguishes direct automated evidence from partial coverage and manual-only behavior. A passing CI workflow does not by itself verify every feature.

| User workflow | Expected behavior | Evidence | Coverage status |
|---|---|---|---|
| Startup and primary navigation | Launch the WinForms application, show the main tabs, and open core workflows without an installed .NET runtime when using the self-contained executable. | `MainWindowSmokeTests.Application_launches_and_exposes_primary_workflows`; published-executable UI run in 52146489522. | Verified for the CI Windows runner. |
| Settings preferences | Persist dark mode, cover resize, and compression preferences; strip obsolete IGDB credential fields from older settings files. | `AppSettingsTests.Load_RemovesObsoleteIgdbCredentialsAndPreservesPreferences`; `AppSettingsTests.JsonSerialization_PreservesSupportedPreferencesOnly`. | Unit coverage. Restart persistence in a normal user session remains manual. |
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
| Single-game screenshots | Retrieve title-specific images only from the selected console's archive, validate downloads, preserve gallery order, report individual failures, and do not query a supplemental catalogue when the archive fails. | `OnlineArtworkWorkflowTests.ScreenshotProviderService_ReportsPrimaryProviderFailureWithoutSupplementalLookup`; `ScreenshotProviderService_PreservesGalleryOrderAndReportsIndividualFailures`; `ScreenshotProviderService_ContinuesWhenGalleryImageProviderTimesOutIndependently`; `ScreenshotProviderService_UsesMobCatTitleIdArchiveAndReportsPartialFailures`; `ScreenshotProviderService_PropagatesCallerCancellation`; archive-only WinForms orchestration tests for unavailable galleries, duplicate images, and partial failures. | Service-level and WinForms orchestration coverage. |
| Batch screenshot progress and cancellation | Show per-game progress and counts, report failures, accept one cancellation request, and finish with an accurate terminal state. | `ScreenshotBatchProgressFormTests.ProgressDialog_ReportsCountsProgressFailuresAndCompletion`; `ScreenshotBatchCancellationWorkflowTests.Multi_game_batch_cancel_button_stops_the_active_provider_stage` with `primary-lookup` and `primary-image` cases. | Published-executable multi-game cancellation is covered for archive lookup and image download. |
| Metadata lookup and preview | Retrieve Xbox 360 and Original Xbox metadata, compare current values, and show only proposed changes before writing. | `MetadataWorkflowTests.Metadata_preview_can_be_cancelled_and_batch_field_selection_applies_only_selected_fields`; provider and preview-model tests. | Deterministic WinForms preview and cancel coverage. |
| Metadata field selection and batch apply | Let the user select fields, inspect changes, cancel safely, and apply selected changes atomically. | `MetadataWorkflowTests.Metadata_preview_can_be_cancelled_and_batch_field_selection_applies_only_selected_fields`; `ContentDbUpdaterTests.ApplyPreviewBatch_RejectsExternalEditsAndRollsBackTheWholeBatch`; `ApplyBatch_FailsAsAWhole_AndLeavesTheDatabaseUnchanged`. | WinForms selection/cancel/apply and writer rollback are covered. |
| content.db browsing and editing | Load tables, preserve SQLite types, edit only changed cells, detect external changes, and read saved values back. | `SqliteTableEditorTests`; `SqliteTableEditorTypeTests.LoadAndSave_PreservesNumericAndBlobColumnTypes`; `DatabaseWorkflowTests.Database_tab_edits_fixture_and_persists_change`. | Unit and one UI edit workflow verified. |
| Database backups and recovery | Create a consistent backup including WAL data, validate it, restore the exact pre-change state, and roll back failed transactions. | `ContentDbUpdaterTests.BackupDatabase_IncludesCommittedWalDataAndProducesHealthyCopy`; `BackupDatabase_CanRestoreTheExactPreChangeDatabase`; `BackupDatabase_WhenPromotionFails_PreservesSourceAndRemovesTemporaryBackup`; `ApplyPreviewBatch_WhenDatabaseWriteFails_RollsBackAllChangesAndKeepsRestorableBackup`; `ApplyPreviewBatch_WhenChildProcessTerminatesBeforeCommit_RollsBackAndKeepsRestorableBackup`. | Automated WAL, restore, promotion failure, malformed/missing source, and interrupted-transaction recovery coverage. #232 is closed. |
| Asset write failure handling | Preserve the original asset if a write is interrupted or a destination cannot be promoted. | `AssetFilePersistenceTests.Save_WhenDestinationIsLocked_PreservesOriginalAndRemovesTemporaryFile`; `Save_WhenTemporaryWriteIsInterrupted_PreservesOriginalAndRemovesTemporaryFile`; `Save_WhenPromotionIsDenied_PreservesOriginalAndRemovesTemporaryFile`; `Save_WhenDestinationDirectoryIsUnavailable_PreservesExistingDirectoryAndCleansTemporaryFile`. | Injected write interruption, locked file, denied promotion, and unavailable destination are covered with original-file preservation and temp cleanup. |
| Unsaved changes and navigation | Save, discard, or cancel when leaving an edited table without losing pending edits. | `DatabaseNavigationWorkflowTests.Unsaved_database_navigation_supports_cancel_discard_and_save`; `SqliteTableEditorTests.LoadTable_MarksDatabaseRowsAsUnchangedUntilTheUserEditsThem`. | WinForms Save/Discard/Cancel navigation is covered. |
| Provider cancellation | Stop in-flight archive metadata and image requests when screenshot work is cancelled. | `ScreenshotBatchCancellationWorkflowTests.Multi_game_batch_cancel_button_stops_the_active_provider_stage`; `OnlineArtworkWorkflowTests.ScreenshotProviderService_PropagatesCallerCancellation`; `ArtworkGameResolver_PropagatesCallerCancellation`; `X360DbClientTests.GetGameInfoAsync_HonorsCallerCancellationWithoutTryingFallback`. | Archive lookup and image download cancellation are covered in the published-executable UI workflow. XboxUnity cover search still relies on bounded timeouts and stale-result checks. |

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


## Integrated branch follow-up (2026-12-30)

This section records the current integration candidate separately from the production `main` baseline. It does not replace the required final audit against the merged, named `main` commit.

- Integration branch: `integration/pr-246-256-261`.
- The last fully verified CI commit before this follow-up was `91fdecaa768f7f34eed287e96deb79488519232f`. Build run [52875700466](https://github.com/mamamiagit/Aurorix/actions/runs/52875700466) passed 297 unit tests, 35 Windows UI tests, NuGet audit, single-file Windows x64 publish and staging, and the configured live integration steps. The release job was skipped.
- After that run, the grouped-selector rebuild path was extracted into `MainForm.UpdateGameEntriesFromOfflineLists` and `GameSelectorOfflineUpdateTests` was added. The regression test verifies that newly imported names can change platform classification, the selector is rebuilt into the correct Xbox 360 / Original Xbox groups, unresolved entries retain their existing name/platform, and the selected title remains recoverable by Title ID. A second test verifies unchanged imports do not report an update.
- **Historical validation note:** at the time this entry was written, the latest selector-test commits had not yet completed Windows CI. That temporary limitation was superseded by the subsequent integration review completion section below, which records the final Build and CodeQL results.
- The screenshot gallery cancellation fix excludes caller-cancelled requests from completed progress, with a mid-flight cancellation regression test.
- Settings migration persistence is injectable for deterministic failure testing; the new test confirms supported preferences survive a failed cleanup write and the warning reports the failure without changing the source file.
- The integrated selector update retains the grouped display by calling `BuildGameSelectorItems`; the earlier one-line flattening regression is covered by the new pure update/grouping test.

### Updated release and manual gates

- **GameData automated regression:** implemented on the integration branch; fresh CI verification is still required.
- **Catalog sourcing (#262):** x360db describes itself as an open-source archive and MobCat describes its game list as downloadable and intended for use in Xbox projects. No separate standard license file was found in either repository during review. The owner has decided to continue using and crediting both projects as sources for the bundled tab-delimited offline catalogs. The documentation does not assign a license or claim ownership of underlying third-party material. The project will monitor maintainer feedback and remove or replace an affected dataset if its maintainer objects. This is a provenance/feedback tracking item, not a current development blocker. See [x360db](https://github.com/xenia-manager/x360db), [MobCat source](https://github.com/MobCat/MobCats-original-xbox-game-list), and [issue #262](https://github.com/mamamiagit/Aurorix/issues/262).
- **Uncompressed artwork hardware test (#234 / PR #257):** still requires the actual Xbox 360 test with BC3 disabled, using a test image with distinct red/blue regions and transparency. Automated byte/header tests do not replace the console display check.
- **Windows owner smoke test (#214):** still requires running the exact release executable on the user's Windows 10 and Windows 11 PCs, recording OS build, artifact, SHA-256, and results. The hosted Windows CI runner is not a substitute.
- **Documentation/package review (#228):** README compatibility caveats, self-contained single-file instructions, provider limitations, data safety notes, third-party notices, and release draft are present. The changelog's stale statement that no game list is bundled was corrected to describe the imported/downloaded-first, bundled-fallback precedence. Final checksum and artifact metadata must be generated from the final approved artifact; no final 1.0.0 artifact exists yet.
- No change to `main`, application version, release tag, or published release was made.


### Latest verification update (2026-12-31)

- The first fresh candidate run [52877363787](https://github.com/mamamiagit/Aurorix/actions/runs/52877363787) built successfully, passed **303 unit tests** and **30 Windows UI tests**, passed NuGet audit, published/staged the single-file Windows executable, and passed executable verification. Its live-integration job was cancelled when the validation branch was updated; do not count that run as live-provider verification.
- That run surfaced xUnit analyzer warning **xUnit2031** in the new regression test. The test was corrected to use the predicate overload of `Assert.Single`, and the fix was committed to both the integration branch and the validation branch. No application behavior changed in that warning-only correction.
- The corrected selector-test candidate passed the full Build job in [run 52877974171](https://github.com/mamamiagit/Aurorix/actions/runs/52877974171): **303 unit tests passed, 0 failed, 0 skipped**; **30 Windows UI tests passed, 0 failed, 0 skipped**; NuGet audit, single-file Windows x64 publish, staging in a path containing spaces, and executable verification all passed. The test run emitted 0 build warnings and the xUnit2031 warning is gone.
- Follow-up CodeQL [52877974127](https://github.com/mamamiagit/Aurorix/actions/runs/52877974127) completed successfully.
- The same run's live-integration job passed XboxUnity live cover, Internet Archive fallback, Original Xbox metadata, and Xbox 360 / Original Xbox artwork provider smoke tests, plus diagnostics artifact collection. The release job was skipped as intended because no release version was supplied.
- The validation run used branch `ui/integration-pr-246-256-261-validation` at `377a887a4ce73074e8efd41682fe666fadb0ea3c`. Its application and test source matches the integration candidate; subsequent integration-branch commits changed documentation only. Integration branch head at the time of this validation note: `d202ee6098d7e1af2087cdade253c430f8329fbb`.
- The current source branch includes the expanded upstream catalog terms review in `Aurorix/Resources/SOURCES.md` and an explicit separation of BC3 versus uncompressed hardware verification in `docs/HARDWARE_VALIDATION_BC3.md`.


## Integration readiness review update (2026-12-31)

- Reviewed the integration candidate against production `main` at base `84c193bda3b494e3be05e1c3090e9fe1bada6850`. The integration branch was 129 commits ahead and 0 behind before this review's CodeQL workflow update. The compare includes the Aurorix project/namespace rename, offline game catalogs, artwork workflow orchestration, settings migration and persistence, GameData selector updates, UI automation, and release documentation.
- Focused source review covered the settings load/save migration path, offline catalog parser and embedded resource names, grouped GameData selector rebuild and Title ID restoration, artwork provider resolution/cancellation/progress handling, and the associated unit/UI regression tests. No confirmed new functional defect was identified in these reviewed paths. This is not a substitute for the separate full end-to-end audit against merged `main` required by #224.
- The latest application/test candidate before this documentation and workflow-only follow-up is `d202ee6098d7e1af2087cdade253c430f8329fbb`. Build run [52888621793](https://github.com/mamamiagit/Aurorix/actions/runs/52888621793) passed: 307 unit tests, 30 Windows UI tests, live provider integration, NuGet audit, single-file Windows x64 publish, staging in a path containing spaces, and executable verification. The build reported 0 warnings. The release job was skipped because no release version was supplied.
- CodeQL previously did not trigger for the `integration/**` branch pattern. The workflow now includes `integration/**` in both push and pull-request filters. CodeQL run [52898129466](https://github.com/mamamiagit/Aurorix/actions/runs/52898129466) completed successfully, uploaded SARIF, and exported **0 open alerts** (0 high/critical and 0 moderate). The analysis log reports 41 of 92 C# files scanned in this invocation; retain that coverage limitation when interpreting the result.
- Current project metadata remains version `0.9.5`; the 1.0.0 release notes remain a draft. No final 1.0.0 artifact, checksum, version bump, tag, or published release exists.
- Remaining owner/hardware gates are unchanged: exact release executable smoke test on Windows 10 and Windows 11 under #214, and uncompressed artwork channel-order verification on physical Xbox 360 under #234. Previously completed BC3 hardware verification and real `content.db` testing are not pending.
- Catalog source provenance remains documented under #262 and is a tracked sourcing decision, not a code/CI blocker. The upstream datasets have no separately identified standard license in the reviewed source repositories; attribution is not represented as a license grant.
- No merge to `main`, release tag, or publication was performed.


## Integration review completion (2026-12-31)

- Final reviewed candidate commit: `7eba790195994c39c54b73eab32f3743acd69ffe`. Compared with production `main` at `84c193bda3b494e3be05e1c3090e9fe1bada6850`, the integration branch is 138 commits ahead and 0 behind, with 110 changed paths. Most path-level churn is the Aurorix project/folder/namespace rename; the candidate tree contains no paths using the legacy `AuroraAssetTool` project name.
- The focused end-to-end source review covered settings load/save and legacy migration, imported/downloaded/bundled catalog precedence and parsing, MobCat runtime metadata fallback, GameData discovery and grouped-selector updates, artwork provider resolution/download/cancellation, local multi-install repair and rollback, and the corresponding unit/UI regression tests. No confirmed functional defect was found in the reviewed paths. The coverage matrix above maps the user-facing workflows to named tests; manual checks remain separately tracked.
- Integrated PR #249's rollback-safe multi-install repair implementation into the renamed Aurorix source tree. Replacement assets are staged before promotion, existing destinations are snapshotted, failed promotions roll back in reverse order, and recovery snapshots are retained when rollback itself fails. The candidate includes four failure-injection transaction tests plus the multiple-damaged-install backup regression.
- Also ported the independent fixes from PR #239 (transparent theme-toggle crescent and two UI tests), PR #241 (immutable softprops release-action SHA update to v3.1.1), and PR #244 (remove the obsolete Cargo Dependabot target). These were validated with the same candidate Build run.
- Build run [52898129519](https://github.com/mamamiagit/Aurorix/actions/runs/52898129519) completed successfully: **312 unit tests passed**, **32 Windows UI tests passed**, 0 build warnings and 0 errors, NuGet dependency audit passed, single-file Windows x64 publish passed, staging in a path containing spaces passed, and executable verification passed. The CI artifact was 62,095,426 bytes with SHA-256 `e2c623a7090ab5738ba13dd8dec99a28d571d0f48d56c1d5686f9f73b6356c63`; it is a validation artifact, not a published 1.0.0 release.
- The same Build run's live-provider integration passed: XboxUnity cover retrieval (three verified covers), Internet Archive XboxUnity fallback, Original Xbox metadata lookup, Xbox 360 screenshot gallery, and Original Xbox artwork provider checks. The release job was skipped because no release version was supplied.
- CodeQL run [52898129466](https://github.com/mamamiagit/Aurorix/actions/runs/52898129466) completed successfully with security-extended queries, SARIF upload, and an alert export of **0 open alerts** (0 high/critical, 0 moderate). Its log reports 41/92 C# files scanned in that invocation, so the zero-alert result should not be interpreted as coverage of every C# file.
- PRs #247, #258, #255, and #260 were closed as superseded duplicates. PRs #239, #241, and #244 were ported into this candidate and closed after validation. PRs #246, #249, #256, and #261 remain open as constituent review records pending a future consolidated integration decision. PR #257 remains a draft pending physical Xbox 360 uncompressed-artwork channel-order verification. The audit documentation PR #243 is superseded by this refreshed report.
- Remaining owner/hardware gates: exact executable smoke tests on the owner's Windows 10 and Windows 11 systems under #214, and physical Xbox 360 uncompressed-artwork channel-order verification under #234/#257. Completed BC3 hardware verification and real `content.db` testing remain complete.
- No merge to `main`, version bump, release tag, or publication was performed.
