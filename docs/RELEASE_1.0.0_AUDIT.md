# Aurorix 1.0.0 Release Audit

**Audit target:** C# WinForms production application  
**Snapshot commit:** `9ad5800e7a0f2f40f7b89e1b18d2a0ec1ebfbd2e`  
**CI workflow:** [Run 52049309664](https://github.com/mamamiagit/Aurorix/actions/runs/52049309664)  
**Status:** Automated build and test gates pass. Manual release and owner approval gates remain open.

## Product and release boundary

The 1.0.0 target remains the established C# WinForms application. The Rust rewrite remains paused and tracked separately under #160–#187. This audit does not change the project version or authorize a release.

The audited branch still reports application version 0.9.5 in the project and changelog. This work does not bump the version, create a tag, publish a release, or merge a pull request.

## Automated evidence

For commit `9ad5800e7a0f2f40f7b89e1b18d2a0ec1ebfbd2e`:

- Windows x64 application build: passed, 0 warnings and 0 errors.
- Unit tests: 227 passed, 0 failed, 0 skipped.
- Windows UI automation: 14 passed, 0 failed, 0 skipped.
- NuGet vulnerability audit: zero vulnerable package advisories across the application, unit-test, UI-test, and integration-test projects. No moderate/low or high/critical advisory entries were reported.
- Self-contained single-file Windows x64 publish and artifact staging: passed.
- Executable: `Aurorix-win-x64.exe`, 61,950,652 bytes.
- SHA-256: `f609ccfcc5207e7ece3c54ce0e0b945cdadaf013a8ac66ca0befb093a8a1be79`.
- The executable checksum was independently verified after downloading and extracting the CI artifact.
- Live provider integration: passed. XboxUnity returned and verified 3 cover images for the smoke-test title. Original Xbox metadata lookup for Halo: Combat Evolved and the content.db preview/write/read-back checks passed. Artwork-provider smoke tests passed, including all 20 Modern Warfare 2 screenshots saved and reopened from `SS41560817.asset`. Other live checks verified 3 screenshots each for GTA V, Halo 3 and Forza Motorsport 4, four screenshots each for Halo and Fable (Original Xbox), and Halo's 760 x 140 native LaunchBox banner. Missing Fable/GTA assets were reported as unavailable rather than substituting unrelated art.

The CI artifact includes the executable, checksum file, third-party notices, SkiaSharp license and dependency notices, and SQLitePCLRaw/SQLite notices. The actual package contents and checksum were inspected independently.

The separate release job was correctly skipped because this was a branch build, not a release-tag or release-dispatch event. No version, tag, or published release was changed.

## Feature coverage map

| Area | Automated evidence | Remaining verification |
|---|---|---|
| Startup and primary navigation | `MainWindowSmokeTests.Application_launches_and_exposes_primary_workflows`; WinForms preview capture | Inspect actual release build in Light and Dark modes. |
| GameData path and Title IDs | `MainFormTitleIdValidationTests.FindGameDataRootPath_RecognizesAuroraUsbFolderLayout`; `GetGameTitleIds_ReturnsUniqueSortedValidTitleIds` | Test real local and USB folder paths, disconnected drive, and permissions. |
| Local asset serialization | `AssetFilePersistenceTests` round-trip, sparse screenshot, all 20 slots, opaque-header preservation; `AssetFileSharedDataTests` alias safety | Run the exact release executable against disposable GameData. |
| Texture validation and BC3 | `AssetFileTextureValidationTests`; `Bc3CodecTests`; `Bc3AlphaDecodeTests`; `Bc3ColorQualityTests` | Confirm release candidate output on physical Xbox 360 hardware before making a console-compatibility claim. |
| Artwork providers | `XboxUnityClientTests`; `X360DbClientTests`; `OriginalXboxArtworkClientTests`; `IgdbClientTests` | Live smoke coverage passed for the titles listed above. Provider availability and per-title asset completeness remain external and time-dependent. |
| Original Xbox metadata | `OriginalXboxMetadataClientTests` covers exact match, invalid SQLite, cache, size limits, workbook validation, retry and cancellation | Live MobCat-backed metadata lookup passed in the earlier provider run. The current hardening removes the GitHub repository mirror fallback because the repository has no standard license file. A deterministic regression now confirms invalid HTML from the MobCat website is rejected and no mirror request is attempted. |
| Screenshot handling | `MainFormTitleIdValidationTests` covers sparse slots, appending, pre-encoded images and retry duplicate suppression | Manual check of single-game and library-wide batch progress, counters, cancellation and saved assets. |
| Database editor and metadata writes | `SqliteTableEditorTests`; `ContentDbBatchTests`; `ContentDbUpdaterTests` | Exercise copied `content.db` with actual executable, including backup restore. |
| Database backup and recovery | Backup, rollback, stale-preview and WAL backup tests; backup staged and checked with `PRAGMA quick_check` | Perform executable-level backup/restore using disposable database. |
| Settings and credentials | `AppSettingsTests` verifies DPAPI-protected secret round-trip, plaintext migration and corrupt secret handling | Check settings persistence and IGDB configuration in the standalone build. |
| Batch metadata and preview | `ContentDbBatchTests` and `ContentDbUpdaterTests` cover duplicate rows, stale changes, atomic rollback and write previews | Test representative database fixtures with the standalone build. |

## Provider and network safeguards

The clients are tested for malformed responses, invalid Title IDs, timeouts, size caps, redirects, and provider fallback. The hardening PR adds:
- MobCat Title ID metadata is fetched from the existing XboxIDs website endpoint only. Invalid HTML, including HTTP 200 error pages, is rejected; no repository mirror is used.
- HTTPS-only, same-host redirect handling for Original Xbox metadata downloads.
- XboxUnity redirect normalization that upgrades HTTP links only when the destination is already on a trusted provider/archive host. Untrusted HTTP destinations are rejected.
- SQLite backup staging and integrity validation before the backup becomes visible at its final path.

The live-provider smoke checks for this snapshot passed. They are point-in-time provider checks, not a guarantee of future availability. Provider outages must be reported as external failures, not concealed as test success.

## Data safety

Existing safeguards found during the audit include asset round-trip tests preserving other slots, aliased image data and opaque header bytes; stale-preview checks and transactional rollback for database updates; SQLite backups with WAL-aware backup API and integrity read-back; and temporary-file settings writes with Windows DPAPI protection for the IGDB Client Secret.

The exact release executable still needs a manual copied-data test. Unit and UI tests do not replace #214.

## Security and dependency review

The build workflow now runs a NuGet vulnerability report with transitive dependencies for the application, unit tests, UI tests, and integration tests. It fails the build if the report contains a high or critical advisory and uploads the JSON reports as a CI artifact. Review that report and retain it with release evidence.

The Windows release bundle is configured to include the project third-party notice, SkiaSharp 4.159.0 MIT license and upstream native dependency notices, and SQLitePCLRaw Apache 2.0 license.

Known review items:
- The prerelease `FluentIcons.WinForms` dependency was removed. All 22 interface icons now use original vector-style shapes rendered directly with System.Drawing, with no optional symbol font or additional icon package. The Windows UI test suite must pass on the final commit.
- MobCat's repository has no standard license file. Its README says the database is provided for download and use in Xbox projects. Aurorix uses the existing MobCat XboxIDs website endpoint at runtime, attributes the source, and does not bundle, mirror, or redistribute the database. Treat the README as source-specific usage guidance, not a formal open-source license; request maintainer clarification before future bundling or redistribution.
- The current CI dependency report lists zero vulnerable packages across all four audited projects. Continue running this check on the final release commit. High/critical findings block release.

## Supported Windows baseline

The application targets `net10.0-windows` and publishes a self-contained x64 executable. Microsoft's .NET 10 runtime support table lists Windows 11 and Windows 10 21H2, 1809, and 1607 LTSC/Enterprise editions, and Windows 10 support is limited to LTSC and Enterprise. However, Windows 10 LTSB 2016 (1607) reached end of updates on October 13, 2026. Windows 10 Enterprise LTSC 2019 (1809) remains in extended support until January 9, 2029. Windows 10 Enterprise LTSC 2021 (21H2) reaches end of updates on January 12, 2027, while IoT Enterprise LTSC 2021 has a longer lifecycle. Do not advertise Windows 10 1607 or Home/Pro as currently supported baselines. The runtime compatibility table is not proof that every Aurorix workflow has been manually tested on each edition.

Before 1.0.0, record the exact Windows edition, version, build and architecture in #214. Do not advertise unsupported Windows 10 editions as officially supported based only on CI.

Reference: https://learn.microsoft.com/dotnet/core/install/windows?tabs=netcore2x

## Manual and owner gates still open

1. **#214:** Launch the exact standalone release candidate on a supported Windows machine. Record executable hash, Windows edition/build, launch, scan, artwork, database, backup/restore, settings and upgrade evidence using copies of user data.
2. **#215 / PR #222:** Owner visually reviews Light/Dark main window, Advanced area and representative artwork flow before merge.
3. **#225:** Current tests reject invalid HTML served with HTTP 200 and verify the client does not switch to an unlicensed repository mirror. Repeat deterministic and live provider checks on the final commit.
4. **#227:** The prerelease icon dependency has been removed. Review the refreshed dependency audit and obtain/record maintainer clarification for any future MobCat database redistribution; the current app does not bundle or mirror that database.
5. **#228:** Owner review of supported Windows claims and release-facing docs.
6. **Release approval:** Owner explicitly approves final commit, artifact, checksums, release notes and publication. No merge or release is authorized by this report.

## Current conclusion

The deterministic C# build, unit/UI tests and self-contained publish passed on the audited hardening branch. This is a substantial automated baseline, not full 1.0.0 sign-off. Issues #214, #215 and #223–#228 remain open until their acceptance criteria and evidence are complete.
