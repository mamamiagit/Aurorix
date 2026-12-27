# Aurorix 1.0.0 Release Audit

**Audit target:** C# WinForms production application  
**Audited commit:** `ad4bc6dbe89720e957d0b59afb1d096dfc6499e7`  
**CI workflow:** [Run 52135003568](https://github.com/mamamiagit/Aurorix/actions/runs/52135003568)  
**Status:** Automated build, unit tests, UI automation, dependency audit, live provider smoke tests, and single-file publish passed. Manual owner and end-user acceptance gates remain open.

## Product and release boundary

The 1.0.0 target remains the established C# WinForms application. The Rust rewrite remains separate and is not the 1.0.0 release target. The project and changelog still report version 0.9.5. This work does not bump the version, create a tag, publish a GitHub release, or merge a pull request.

PR #222 is the UI refinement draft based on `main`. PR #229 is the release-hardening draft based on the latest PR #222 head. GitHub reports both PRs as mergeable. Both remain draft and unmerged.

## Automated evidence

For commit `ad4bc6dbe89720e957d0b59afb1d096dfc6499e7`, CI run [52135003568](https://github.com/mamamiagit/Aurorix/actions/runs/52135003568) reports:

- Windows x64 build: passed, 0 warnings and 0 errors.
- Unit tests: 232 passed, 0 failed, 0 skipped.
- Windows UI automation: 15 passed, 0 failed, 0 skipped. The UI suite ran against the self-contained executable produced by the same publish job, not the ordinary build output.
- NuGet transitive vulnerability audit: zero vulnerable package advisory entries across the application, unit-test, UI-test, and integration-test projects. Zero moderate/low and zero high/critical advisory entries.
- Self-contained single-file Windows x64 publish: passed.
- Live integration job: passed, including XboxUnity, Original Xbox metadata, content.db preview/write/read-back, and artwork-provider smoke tests.
- Artifact staging: passed. The executable is `Aurorix-win-x64.exe`, 58,590,634 bytes.
- SHA-256: `24a3aa9a085bd603c247dd45829e6f9ef7ee92b3bf9e1661d791e90d96cabfa8`.

The executable was downloaded from the CI artifact, extracted, and checked independently with SHA-256. Its file signature is PE32+ x86-64 for Windows GUI. The archive was inspected and contains:
- `Aurorix-win-x64.exe`
- `Aurorix-win-x64.exe.sha256`
- The project root `LICENSE`
- `THIRD-PARTY-NOTICES.md`
- License and third-party notice files for SkiaSharp, Microsoft.Data.Sqlite, .NET 10 runtime, SQLitePCLRaw, and SQLite.

The preview artifact was extracted and inspected. Populated Light and Dark captures show named test titles, Title IDs, cover/background/icon/banner assets, screenshot slots, the local Online Assets cover result, the Advanced Database grid, and the Metadata tab. The capture test now maximizes the application before taking screenshots, so the complete client area and bottom status bar are visible. The Database-to-Metadata transition no longer shows the false unsaved-changes prompt.

The release job was correctly skipped because this was a branch CI run, not a release tag or approved release-dispatch event. No version, tag, or published GitHub release was changed.

## Live provider evidence

The successful live-provider job in run 52135003568 reported:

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

The application no longer references the prerelease FluentIcons.WinForms package. Its 22 WinForms interface icons are rendered with original vector-style System.Drawing shapes. No external symbol font or icon package is required. SkiaSharp remains a runtime dependency for image processing and rasterization.

A separate GitHub CodeQL workflow now analyzes the C# source with the security-extended query suite. The PR CodeQL run [52135003574](https://github.com/mamamiagit/Aurorix/actions/runs/52135003574) completed successfully and uploaded SARIF. This confirms the scan completed, but it must not be interpreted as proof that the source contains no security findings. Review any reported alerts in GitHub Code Scanning before release approval. The zero-advisory NuGet report is a separate dependency check.

MobCat's repository does not publish a standard license file. Its README describes the database as downloadable for use in Xbox projects, but that is not a formal open-source license. The current application attributes the source and uses the website endpoint only. Obtain direct maintainer clarification before any future bundling, mirroring, or redistribution.

## Supported Windows baseline

The app targets `net10.0-windows` and publishes a self-contained x64 executable. Microsoft's current .NET 10 Windows support table lists Windows 11 and specific Windows 10 Enterprise/LTSC releases. Windows 10 Home/Pro 22H2 is not listed as a supported .NET 10 baseline. A successful run on one unsupported Windows configuration would establish empirical compatibility only, not official platform support.

Record the exact Windows edition, build, architecture, and result in #214. The user's previously reported Windows 10 build 19045 is Windows 10 22H2, which is not listed in Microsoft's .NET 10 supported Windows table. Do not claim it is officially supported for the 1.0.0 release without an explicit compatibility decision.

References:
- https://learn.microsoft.com/dotnet/core/install/windows
- https://learn.microsoft.com/en-us/windows/release-health/supported-versions-windows-client

## Manual and owner gates still open

1. **#214:** Run the exact published executable on a supported Windows baseline. Use copies of GameData and content.db. Record Windows edition/build, first launch, scan, artwork, batch screenshot progress/cancellation, database edit, backup/restore, settings persistence, paths with spaces, non-admin operation, and upgrade from v0.9.3.
2. **#215 / PR #222:** Owner visually reviews the published Light/Dark populated UI previews, including main artwork, Online Assets, Advanced Database, Metadata, and batch screenshot progress dialog. Owner approval is still required before merge.
3. **#223:** Release epic remains open until manual and owner gates are evidenced.
4. **#224:** Automated C# audit and coverage map are recorded here. The remaining manual executable/data workflows must be completed in #214.
5. **#225:** Final CI live provider and deterministic validation passed. Recheck providers when preparing the release; their availability remains external.
6. **#226:** Automated asset/SQLite safeguards and restore tests passed. Published-executable backup/restore with disposable user data remains in #214.
7. **#227:** The transitive NuGet audit is clean, license notices are bundled, and CodeQL security-extended analysis completed successfully with SARIF uploaded. Review and triage any Code Scanning alerts before closing this issue. Future MobCat database redistribution requires maintainer clarification.
8. **#228:** Documentation now records the actual providers, supported Windows caveats, credential storage, and release limitations. Owner must approve final support claims.
9. **Release approval:** Owner explicitly approves merging PR #222 and PR #229, setting version 1.0.0, tagging, and publishing. None of these actions has been performed.

## Current conclusion

The reviewed source commit `ad4bc6dbe89720e957d0b59afb1d096dfc6499e7` passed the Windows build, 232 unit tests, 15 UI tests against the published self-contained executable, the NuGet vulnerability audit, CodeQL security-extended analysis, live provider smoke tests, and executable staging/checksum validation. The UI preview capture was corrected to show the full application window. PR #229 is stacked on the latest PR #222 head and GitHub reports it as mergeable. Both PRs remain draft and unmerged. Issues #214, #215, and #223–#228 remain open until manual acceptance, owner review, security-alert triage, and release approval are completed.
