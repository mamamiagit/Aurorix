# Aurorix 1.0.0 Release Audit

**Release recommendation: HOLD.** The integration candidate is green in CI, but the uncompressed-artwork console check and owner acceptance gates remain.

## Current repository state

- Production `main`: `84c193bda3b494e3be05e1c3090e9fe1bada6850`.
- Validated application/test source: `f369ebbcb931668a9f87fb8a35bbd468f4de4665`.
- Candidate branch: `integration/pr-246-256-261`; at the validated source commit it was 221 commits ahead of `main`, 0 behind. PR #264 contains 121 changed paths.
- PR #264 is open and draft, based on `main`. PR #257 is separately open and draft for the uncompressed A8R8G8B8 hardware fix.
- PRs #272–#275 were merged into the integration branch, not into `main`.
- Project version remains 0.9.5. No production merge, version bump, tag, or release publication was made.

## Latest validation evidence — December 31, 2026

- PR Build and live integration [run 53023954093](https://github.com/mamamiagit/Aurorix/actions/runs/53023954093) passed:
  - 341/341 unit tests.
  - 33/33 Windows UI automation tests.
  - 1/1 separate published-executable offline startup/settings-retention/replacement test.
  - 0 build warnings and 0 build errors.
  - Live XboxUnity, Internet Archive fallback, Original Xbox metadata, Xbox 360 artwork, and Original Xbox artwork/screenshot checks all passed.
- Push Build and live integration [run 53023947142](https://github.com/mamamiagit/Aurorix/actions/runs/53023947142) also passed.
- NuGet audit: 0 moderate/low advisory entries and 0 high/critical entries across the application and test projects.
- CodeQL [PR run 53023954073](https://github.com/mamamiagit/Aurorix/actions/runs/53023954073) and push run 53023947159 passed. SARIF upload succeeded; the repository alert export reported 0 open alerts (0 high/critical, 0 moderate).
- Live provider results: XboxUnity returned 3 verified covers; Internet Archive fallback returned a valid 900×600 cover; Original Xbox metadata resolved Halo: Combat Evolved and passed content.db preview/write/read-back; Modern Warfare 2 returned 20 verified screenshots, all saved and reopened; Halo 3 returned 3 verified images; Halo, Fable, and Project Gotham each returned 4 valid Original Xbox screenshots. Halo's native LaunchBox banner was verified at 760×140. Missing exact-title banners for Fable, Project Gotham, and Grand Theft Auto, and missing GTA background/screenshot files, were reported as unavailable rather than substituted with unrelated art.
- Exact PR #264 CI executable: `Aurorix-win-x64.exe`, 62,104,260 bytes, SHA-256 `ff8d7366efd16dd7b11d04c53880d41a169d9ed3abffc282a46f075a651d9141`. The artifact sidecar was independently verified. It includes the MIT license, third-party notices, and runtime license files. The PE certificate table is empty: this executable is not Authenticode-signed.
- The PR #264 executable is a validation artifact, not a published release.

## Changes completed in the candidate

- Added PNG, JPEG, BMP, GIF, and WebP decode coverage, supported/unsupported extension filtering, and transparent aspect-ratio-preserving resize tests.
- Fixed Explorer argument quoting for settings, cache, and backup folders whose paths contain spaces.
- Added first-run migration from `%APPDATA%\AuroraAssetTool\settings.json` to `%APPDATA%\Aurorix\settings.json`. Supported preferences are retained; obsolete IGDB credential fields are scrubbed after a successful migration. A failed migration preserves the old file and reports a warning.
- Migrated the two known Original Xbox offline metadata caches from `%LOCALAPPDATA%\AuroraAssetTool\MetadataCache` to the new Aurorix cache folder without overwriting existing current cache files.
- Made settings and diagnostics exports use same-directory temporary files and atomic promotion. Failed promotion preserves the previous export; diagnostics archives exclude their own destination/temp file when saved inside the log directory.
- The published-executable offline test now covers old settings-folder migration, obsolete credential removal, cache migration, executable replacement, and settings retention while outbound traffic is blocked for the Aurorix process.
- The separate uncompressed-artwork fix remains isolated in PR #257 until its Xbox 360 result is known.

## Workflow-to-test coverage

| Workflow | Automated evidence | Remaining limitation |
|---|---|---|
| Startup and primary navigation | `MainWindowSmokeTests`; packaged executable startup test | CI runner is not the owner's Windows desktop. |
| Settings persistence and upgrade | `AppSettingsTests`; `SettingsPersistenceWorkflowTests`; `OfflinePackagedStartupTests.Published_executable_starts_offline_and_retains_settings_after_replacement` | Normal-user Windows 11 smoke test remains owner-side. |
| Legacy settings migration | `AppSettingsTests.LoadFromFile_MigratesLegacyAuroraAssetToolSettingsAndLeavesOriginalUntouched`; migration write/scrub failure and current-file-precedence tests | Covered in the packaged offline startup/replacement test; legacy file is retained but sanitized when obsolete IGDB fields are present. |
| Original Xbox metadata cache migration | `OriginalXboxMetadataClientTests.MigrateLegacyCache_CopiesKnownOfflineMetadataFilesAndPreservesLegacyFiles`; `MigrateLegacyCache_DoesNotOverwriteCurrentCacheAndIgnoresMissingLegacyDirectory` | Cache migration copies the two known files; later client validation still determines whether a cache is usable. |
| Settings and diagnostics export | `SettingsManagementServiceTests.ExportDiagnostics_WritesLogsAndRuntimeSummaryToZip`; locked-destination tests for settings/diagnostics; diagnostics-inside-log-directory test | No dedicated full SettingsForm backup/restore UI automation. |
| GameData discovery and Title IDs | `GameDataDiscoveryWorkflowTests`; `MainFormTitleIdValidationTests`; `GetGameTitleIds_ReturnsUniqueSortedValidTitleIds` | Physical USB hot-unplug and owner-specific folder layouts remain manual. |
| Asset file parsing and preservation | `AssetFilePersistenceTests`, `AssetFileSharedDataTests`, `AssetFileTextureValidationTests` | Uncompressed A8R8G8B8 hardware rendering is not validated by desktop unit tests. |
| Image decoding and resizing | `ImageIOTests.LoadBitmapFromBytes_DecodesEveryAdvertisedImageFormat`; extension allow/deny tests; `ResizeToFit_PreservesAspectRatioAndCentersOnTransparentCanvas` | 15 new cases are included in the 341-test suite. |
| Local artwork import and repair | `ArtworkWorkflowTests`; `RemainingArtworkWorkflowTests`; `AssetFileRepairWorkflowTests` | Owner should continue using disposable GameData copies for desktop smoke testing. |
| Xbox 360 online artwork | `XboxUnityClientTests`; `X360DbClientTests`; `OnlineAssetsWorkflowTests`; live provider smoke tests | Provider availability and coverage can change independently of the app. |
| Original Xbox metadata and artwork | `OriginalXboxMetadataClientTests`; `OriginalXboxArtworkClientTests`; `ScreenshotProviderOrchestrationTests`; live MobCat/LaunchBox smoke tests | No dedicated full published-executable Original Xbox online-artwork UI workflow test. Provider and service layers are covered. |
| Screenshot gallery and batch cancellation | `ScreenshotBatchProgressFormTests`; `ScreenshotBatchCancellationWorkflowTests`; `OnlineArtworkWorkflowTests` | Owner should verify the UX on the supported Windows desktop. |
| Metadata preview and write | `MetadataWorkflowTests`; `ContentDbUpdaterTests`; live Original Xbox metadata preview/write/read-back | Real content.db testing has already been completed by the owner; do not repeat it as a blocker. |
| SQLite editor, backup, and recovery | `SqliteTableEditorTests`; `SqliteTableEditorTypeTests`; `ContentDbUpdaterTests`; `DatabaseWorkflowTests` | Full SettingsForm backup listing/restore/retention UI is not separately automated. The owner has already completed physical content.db testing. |
| Offline startup and replacement | Published-executable test with app-process outbound firewall block; settings and metadata-cache migration included | This is process-scoped blocking, not full OS-wide disconnection. |
| Dependency and static security | NuGet audit and CodeQL security-extended scan | Catalog redistribution and prerelease dependency decisions remain owner/legal matters. |

## Separate uncompressed-artwork hardware build

PR #257 contains the A8R8G8B8 channel-order fix and exact texture-header tests. Its latest verified hardware-test artifact is:

- Build run [53019314545](https://github.com/mamamiagit/Aurorix/actions/runs/53019314545).
- 296/296 unit tests and 35/35 UI tests passed; live provider checks passed; CodeQL reported 0 open alerts.
- Executable: `Aurorix-win-x64.exe`, 62,011,489 bytes, SHA-256 `bb6884870626bf9dba5fdd30cf28666de67c3f254e47f8662afcd5894ff1ad6c`. Its checksum sidecar was independently verified.
- Tests assert the A8R8G8B8 format, 8-in-32 endian mode, 64-texel pitch, dimensions, BGRA swizzle, stored pixel bytes, large-cover row alignment/padded surface height, screenshot copy/move/compaction, and legacy RGBA8 identity-swizzle compatibility.
- Use this PR #257 build—not the PR #264 executable—for the physical uncompressed-artwork test. PR #257 is a separate older project-tree candidate; after hardware verification, its fix must be ported into the current Aurorix source before integration.
- The six BC3 test PNGs referenced in the older hardware record are not committed in the repository. Use local copies from the previous test session or an equivalent test image.

## Remaining owner and external gates

1. **Physical Xbox 360 test:** verify the PR #257 uncompressed A8R8G8B8 image renders with correct red/blue channels, transparency, row alignment, and no corruption. The completed BC3 physical test does not validate this format.
2. **Windows 11 desktop smoke test:** run the exact PR #264 executable as a standard non-admin user using disposable GameData and content.db copies, including a path with spaces. The owner's Windows 10 Home/Pro 22H2 machine is outside the documented .NET 10 support baseline; supported Enterprise/LTSC editions remain unverified.
3. **Full OS-wide offline acceptance:** CI blocks outbound traffic for the Aurorix process only. A disconnected OS/network-adapter test is still distinct.
4. **Manual UI gaps:** no dedicated full Original Xbox online-artwork UI automation and no dedicated SettingsForm backup/restore/retention UI automation. Provider/service and backup/database layers have unit/integration coverage.
5. **Dependency decision:** FluentIcons.WinForms remains pinned to 2.1.348-preview pending owner approval.
6. **Catalog redistribution:** confirm maintainer/legal position for bundled x360db and MobCat datasets. Attribution is present; no separate standard redistribution license was identified.
7. **Code signing:** decide whether public release requires Authenticode signing. No signing certificate or signing workflow is configured; current CI executables are unsigned.
8. **Final main audit:** repeat the final audit against the actual merged `main` commit after owner-approved integration. This report audits the candidate branch, not a merged production commit.

The owner has already completed physical BC3 verification and real `content.db` testing. Those are completed checks, not remaining blockers.

## Release decision

**HOLD.** Keep PR #264 and PR #257 unmerged, keep the project version at 0.9.5, and do not tag or publish 1.0.0 until the uncompressed-artwork hardware result and the owner gates above are resolved.
