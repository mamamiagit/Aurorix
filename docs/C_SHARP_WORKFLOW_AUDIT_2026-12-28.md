# C# workflow audit snapshot

**Reviewed branch:** `main`  
**Reviewed commit:** `84c193bda3b494e3be05e1c3090e9fe1bada6850`  
**Project version:** `0.9.5`  
**Audit date:** 2026-12-30  
**Scope:** Automated evidence and static workflow review of the production C# WinForms application. This snapshot does not claim that every manual or hardware-dependent behavior has been verified.

## Automated baseline

The exact reviewed `main` commit has successful Windows CI and CodeQL runs:

- [Build and live integration, run 52684535930](https://github.com/mamamiagit/Aurorix/actions/runs/52684535930)
  - Application restore and Release build: passed, 0 warnings and 0 errors.
  - Unit tests: 292 passed, 0 failed, 0 skipped.
  - Windows UI automation: 35 passed, 0 failed, 0 skipped.
  - NuGet vulnerability audit: 0 advisory entries across the application, unit tests, UI tests, and integration tests.
  - Self-contained single-file Windows x64 publish, staging in a path containing spaces, and SHA-256 verification: passed.
  - Live provider integration: XboxUnity cover, Internet Archive fallback, Original Xbox metadata, and Xbox 360 / Original Xbox artwork smoke tests all passed.
- [CodeQL, run 52684535933](https://github.com/mamamiagit/Aurorix/actions/runs/52684535933): passed.

These results establish that the reviewed commit builds, passes its current automated suites, packages, and completes the configured live-provider checks. They do not prove that every workflow or every Windows installation environment has been manually exercised.

## Workflow coverage inventory

| Area | Evidence on reviewed commit | Assessment |
|---|---|---|
| Startup and primary navigation | `MainWindowSmokeTests.Application_launches_and_exposes_primary_workflows` | **VERIFIED (automated)** for startup and primary workflow availability; full published-executable launch remains manual under #214. |
| Settings and provider credentials | `AppSettingsTests.ProtectedSecret_RoundTripsForCurrentUser`, `Deserialize_LegacyPlaintextSecretCanBeMigratedOnNextSave`, `Load_ImmediatelyMigratesLegacyPlaintextSecret`, `Deserialize_MissingOrCorruptProtectedSecretDoesNotThrow`; `OnlineAssetsWorkflowTests.Igdb_credentials_dialog_saves_client_id_and_protects_secret` | **PARTIAL**: serialization, secret protection, legacy migration, and credential dialog are covered; full preference UX and every filesystem/DPAPI failure mode are not exhaustively covered. |
| Theme and visual layout | `IconContactSheetTests`, `WinFormsPreviewArtifactTests.Captures_light_dark_advanced_and_game_selector_previews`, `PopulatedWinFormsPreviewArtifactTests.Captures_populated_game_artwork_online_assets_and_advanced_views_in_both_themes` | **VERIFIED (automated)** for theme rendering and populated previews; PR #239 adds a separate theme-toggle crescent correction and is under fresh post-sync CI. |
| GameData discovery and scanning | Main: `GameDataAvailabilityWorkflowTests.Scan_reports_a_GameData_path_that_disappears_after_a_successful_scan`. PR #246: `GameDataDiscoveryWorkflowTests.Auto_detect_finds_fixture_drive_and_loads_duplicate_title_ids_once`, `GameDataDiscoveryWorkflowTests.Auto_detect_rejects_malformed_layout_with_actionable_feedback` | **PARTIAL on main; expanded coverage verified on unmerged PR #246.** Main covers disconnected-path reset. PR #246 covers fixture auto-detection, duplicate installs, malformed layouts, platform grouping/precedence, and selected-game multi-install import. |
| Local artwork import and save | `ArtworkWorkflowTests.Cover_import_through_file_picker_saves_asset_to_every_matching_game_folder`; `RemainingArtworkWorkflowTests.Background_icon_banner_and_screenshot_imports_save_to_all_matching_folders` | **VERIFIED (automated)** for cover, background, icon, banner, screenshot, and multi-install import paths. Preview/replace permutations are not exhaustively covered. |
| Asset file integrity | `AssetFilePersistenceTests.Save_WhenDestinationIsLocked_PreservesOriginalAndRemovesTemporaryFile`, `Save_WhenTemporaryWriteIsInterrupted_PreservesOriginalAndRemovesTemporaryFile`, `LoadAndSave_PreservesOpaqueHeaderAndSlotBytes`, `ReplaceImage_PreservesOtherSlotsOpaqueHeaderBytesAndReservedHeader`; `AssetFileRepairWorkflowTests.SaveImagesToFolders_WhenRepairConfirmed_BackupsOriginalAndWritesReplacement`, `SaveImagesToFolders_WhenRepairDeclined_LeavesOriginalBytesUntouched` | **VERIFIED (automated)** for persistence, interrupted writes, temporary-file cleanup, repair backups, slot preservation, and codec behavior. Physical console interpretation of uncompressed artwork remains a separate hardware check (#234/#257). |
| Online artwork and provider reliability | `OnlineAssetsWorkflowTests`, `DownloadAllArtworkWorkflowTests.DownloadAllArtwork_keeps_successful_slots_and_reports_the_failed_slot`, `ArtworkNetworkCacheTests`, and provider client unit tests | **VERIFIED (automated + configured live smoke tests)** for provider search/download, retry, cache, cancellation, partial failures, and fallback. Every provider/response permutation is not exhaustively covered in the UI. |
| Screenshot workflows | `ScreenshotProviderOrchestrationTests.PrimaryGalleryFailure_UsesIgdbFallbackAndSavesTheReturnedScreenshot`, `MalformedIgdbResponse_KeepsAndSavesValidPrimaryScreenshots`, `DuplicateScreenshotsAcrossProvidersAndExistingAsset_AreStoredOnlyOnce`, `MixedProviderFailures_SaveValidImagesAndReportExactFailureCount`, cancellation cases; `ScreenshotBatchCancellationWorkflowTests.Multi_game_batch_cancel_button_stops_the_active_provider_stage`; `ScreenshotMergeTests.ScreenshotPreparationAndMergeSkipDuplicatesAcrossProviderResultsAndExistingSlots` | **VERIFIED (automated)** for fallback, malformed provider data, duplicates, mixed failures, and cancellation. |
| Metadata preview and batch apply | `MetadataWorkflowTests.Metadata_preview_can_be_cancelled_and_batch_field_selection_applies_only_selected_fields`; `ContentDbUpdaterTests.PreviewChanges_IncludesEveryMatchingRowAcrossBothTables`, `ApplyPreviewChanges_RejectsExternalEditsMadeAfterPreview`, `ApplyPreviewBatch_RejectsExternalEditsAndRollsBackTheWholeBatch`; Original Xbox metadata client tests | **VERIFIED (automated)** for preview cancellation, selected-field application, duplicate rows, stale-preview detection, provider parsing, and batch rollback. |
| content.db editing and recovery | `DatabaseWorkflowTests.Database_tab_edits_fixture_and_persists_change`; `DatabaseNavigationWorkflowTests.Unsaved_database_navigation_supports_cancel_discard_and_save`; `ContentDbUpdaterTests.BackupDatabase_IncludesCommittedWalDataAndProducesHealthyCopy`, `BackupDatabase_CanRestoreTheExactPreChangeDatabase`, `ApplyPreviewBatch_WhenDatabaseWriteFails_RollsBackAllChangesAndKeepsRestorableBackup`; `SqliteTableEditorTests.SaveChanges_RejectsAChangedCellThatWasModifiedExternally` | **VERIFIED (automated)** for fixture editing, save/read-back, unsaved navigation, validated backups, WAL consistency, rollback, and optimistic conflict checks. Physical content.db validation is already complete. |
| Application shutdown and cancellation | `AssetFilePersistenceTests.Save_WhenChildProcessTerminatesBeforePromotion_PreservesOriginalAndLeavesUnpromotedTemporaryFile`; provider and batch cancellation cases; `DatabaseNavigationWorkflowTests.Unsaved_database_navigation_supports_cancel_discard_and_save` | **PARTIAL**: active provider cancellation, interrupted writes, teardown hardening, and database navigation are covered. A full UI matrix for every close/navigation/progress/error combination is not present. Artwork imports save immediately, so no pending unsaved artwork-edit state is assumed. |

## Findings and tracked follow-up

1. **Uncompressed texture channel order (#234):** This is explicitly a physical Xbox 360 verification task and is not safe to mark fixed from a round-trip unit test alone. The issue states that another agent owns the investigation. No duplicate implementation change is made here.
2. **Exact standalone executable smoke test (#214):** The CI publish and staging checks pass, but they do not replace the owner's Windows 10/11 desktop launch and disposable-data smoke test.
3. **Final end-to-end audit (#224):** This document records the automated coverage snapshot against the named `main` commit. The GameData auto-detection, malformed-layout, duplicate-install, selector reset, platform grouping, and multi-install import regressions have automated coverage on PR [#246](https://github.com/mamamiagit/Aurorix/pull/246). Its latest pre-sync head passed all 37 Windows UI tests and CodeQL, but it remains unmerged, so those tests are not counted in the reviewed `main` baseline. Remaining gaps are explicitly listed in the manual and coverage follow-up section below.
4. **Release documentation and metadata (#228):** The project file currently reports `0.9.5`. This audit does not change the version, changelog, release tag, or published release. Final 1.0.0 metadata must be reconciled against an owner-approved release candidate.
5. **Rust rewrite:** Rust feature parity remains a separate paused workstream and is not part of this C# production audit.

## Open pull requests reviewed separately

These changes are not included in the reviewed `main` commit and are not counted as baseline evidence:

- [#239 Fix compressed moon icon in theme toggle](https://github.com/mamamiagit/Aurorix/pull/239): Build and CodeQL passed on its latest head.
- [#240 Add official MobCat database fallback](https://github.com/mamamiagit/Aurorix/pull/240): Build and CodeQL passed.
- [#241 Update softprops/action-gh-release](https://github.com/mamamiagit/Aurorix/pull/241): Build and CodeQL passed.
- [#242 Update xunit.runner.visualstudio](https://github.com/mamamiagit/Aurorix/pull/242): Build and CodeQL passed. The 4.0.2 adapter supports xUnit v1, v2, and v3 and .NET 8 or later.
- [#244 Remove stale Rust Dependabot configuration](https://github.com/mamamiagit/Aurorix/pull/244): Build and CodeQL passed. Removes only the Cargo update target for a Rust project directory that is absent from `main`.
- [#246 GameData discovery UI regression coverage](https://github.com/mamamiagit/Aurorix/pull/246): latest head `4b0689941c5e5d3133089b95069ee50f81899e4b` is based on current `main` commit `84c193bda3b494e3be05e1c3090e9fe1bada6850`. It adds an explicit UI regression that presses Up and Down across the Xbox 360 / Original Xbox group boundary and verifies the Title ID field always selects a game rather than a group header. Build run [52782866724](https://github.com/mamamiagit/Aurorix/actions/runs/52782866724) passed with 292 unit tests and 37 Windows UI tests; NuGet audit, single-file publish/staging, and live integration passed. CodeQL run [52782866735](https://github.com/mamamiagit/Aurorix/actions/runs/52782866735) passed. This test/regression branch remains unmerged and is not part of the reviewed `main` baseline.

No pull request is merged by this audit. No release version, tag, or publication is changed.

## Overall result

**Automated baseline: PASS.** No build, unit-test, UI-test, packaging, dependency-audit, live-provider, or CodeQL failure was found on the reviewed `main` commit.

**Full release sign-off: NOT CLAIMED.** The specific manual Windows executable check, hardware-only texture verification, final documentation/metadata review, and owner approval remain separate gates. The audit distinguishes these from automated software failures and does not request physical console testing as part of this work.


## Follow-up validation after the baseline snapshot (2026-12-29)

The original baseline above remains tied to the exact reviewed `main` commit and its 35-test UI suite. A separate test-only branch adds two GameData discovery UI tests without changing production code or `main`:

- [GameData discovery UI regression coverage](https://github.com/mamamiagit/Aurorix/pull/246)
- Build and live-integration run [52582869239](https://github.com/mamamiagit/Aurorix/actions/runs/52582869239): passed, including the new Windows UI tests, single-file publish/staging, dependency audit, and configured live-provider checks.
- Windows UI results artifact: 37 passed, 0 failed, 0 skipped. The two added tests cover USB auto-detection against a fixture drive, duplicate Title IDs across separate install folders, fixture title-name/platform resolution, and malformed Aurora layout feedback.
- CodeQL run [52582868596](https://github.com/mamamiagit/Aurorix/actions/runs/52582868596): passed.
- NuGet vulnerability audit: 0 moderate/low and 0 high/critical advisory entries across all four projects.

This follow-up is separate from the original `main` baseline and remains unmerged. The exact new UI test names are:

- `GameDataDiscoveryWorkflowTests.Auto_detect_finds_fixture_drive_and_loads_duplicate_title_ids_once`
- `GameDataDiscoveryWorkflowTests.Auto_detect_rejects_malformed_layout_with_actionable_feedback`
- Shared-list platform grouping is asserted inside `GameDataDiscoveryWorkflowTests.Auto_detect_finds_fixture_drive_and_loads_duplicate_title_ids_once`.
- `GameDataAvailabilityWorkflowTests.Scan_reports_a_GameData_path_that_disappears_after_a_successful_scan` (asserts Title ID and selected dropdown item clear after disconnect)
- `ArtworkWorkflowTests.Cover_import_through_file_picker_saves_asset_to_every_matching_game_folder` (latest branch version scans GameData, uses the selected dropdown entry, and verifies cover asset writes to both matching install folders; CI pending)

The auto-detection UI fixture supplies title names through a test-only environment hook. It does not exercise the on-disk cache in that UI workflow. Offline cache reload and failed-refresh preservation are covered separately by `GameTitleDatabaseTests.Refresh_downloads_valid_lists_and_the_next_instance_uses_them_offline` and `GameTitleDatabaseTests.Failed_refresh_preserves_the_last_valid_list_for_that_console`. Deterministic Xbox 360 name precedence for an ID present in both source lists is covered by `GameTitleDatabaseTests.Xbox_360_title_name_wins_when_a_Title_ID_is_present_in_both_lists`.

The GameData branch now adds a UI fixture with one Title ID present in both cached console lists under conflicting names, then asserts the Xbox 360 name appears in the Xbox 360 selector group. The disconnected-path UI test asserts that the Title ID field clears. The scan implementation also clears the selector items and backing selected Title ID before rescanning. `ArtworkWorkflowTests.Cover_import_through_file_picker_saves_asset_to_every_matching_game_folder` has been extended on the GameData branch to scan the fixture folder, use the selected dropdown entry, import a cover, and verify valid asset files in both matching install folders. On the latest branch head `1ef7918d46f98db868ed4449f5d914ba416f9df5`, the GameData discovery, malformed-layout, disconnected-path, and multi-install import UI tests passed. The full UI suite is not green: 36 passed and 1 failed because `WinFormsPreviewArtifactTests.Captures_light_dark_advanced_and_game_selector_previews` could not navigate from the Xbox 360 group into the Original Xbox group. CodeQL passed on this head. The selector guard added to prevent group headings from becoming committed selections needs further review because it currently conflicts with the existing keyboard-navigation preview test. Do not count branch results as main-branch evidence until the UI failure is fixed, the full suite passes, and the owner approves and the tests are merged.

The release candidate remains at project version `0.9.5`. The 1.0.0 release job was skipped for this branch run. No tag, release, or merge was created.


## Current main validation and changes since the original snapshot (2026-12-30)

The audit baseline has been refreshed to the current production `main` commit `84c193bda3b494e3be05e1c3090e9fe1bada6850`, project version `0.9.5`.

- [Build and live integration, run 52684535930](https://github.com/mamamiagit/Aurorix/actions/runs/52684535930): passed. Release build completed with 0 warnings and 0 errors; 292 unit tests passed, 0 failed, 0 skipped; 35 Windows UI tests passed; NuGet audit reported 0 moderate/low and 0 high/critical advisory entries across all four projects; self-contained single-file Windows x64 publish, staging in a path containing spaces, and executable verification passed.
- Live integration passed for XboxUnity artwork, Internet Archive fallback, Original Xbox metadata, and Xbox 360 / Original Xbox artwork providers.
- [CodeQL, run 52684535933](https://github.com/mamamiagit/Aurorix/actions/runs/52684535933): passed.

### Production changes since the previous audit baseline

- **MobCat metadata resilience:** the primary MobCat XboxIDs endpoint is attempted first. If it is unavailable or returns invalid content, Aurorix tries the database in MobCat's own official GitHub repository. Both sources are subject to the existing download and SQLite validation checks. A last-known-good validated cache remains available if both sources fail. Unit tests cover invalid-HTML fallback and refreshing an expired cache from the official source.
- **Game-list distribution:** bundled Original Xbox and Xbox 360 CSV resources and the `OfflineGameNameCatalog` have been removed from production. Aurorix no longer ships those lists. Users can import or refresh ISO2GOD game lists; validated cached lists support offline title resolution after they have been obtained. Online providers remain the fallback for IDs not resolved locally. This is intentional and must not be reversed by this audit.
- **Release metadata:** the project remains at `0.9.5`; the build workflow's release job was skipped. No version, tag, or release was changed.

The current-main evidence above supersedes the original 2026-12-28 automated baseline counts and the earlier 2026-12-29 branch-status note where they differ. PR #246's earlier 36-pass/1-failure result was resolved; its latest head `4b0689941c5e5d3133089b95069ee50f81899e4b` passes 292 unit tests and 37 Windows UI tests, including keyboard navigation across platform group headings. PR #246 remains unmerged, so its branch-only tests are not counted in the current-main 35-test UI baseline.

The audit branch has been synchronized with current `main` by a merge commit. Latest head `76ac73b9e448db3960f14ca4c13ecc2bb98e82b2` passed fresh Build and live integration run [52784051644](https://github.com/mamamiagit/Aurorix/actions/runs/52784051644) and CodeQL run [52784051664](https://github.com/mamamiagit/Aurorix/actions/runs/52784051664). The Build passed with 292 unit tests, 35 Windows UI tests, NuGet audit, single-file publish/staging, and live provider integration. No PR was merged, and no release, version bump, or tag was performed.


## Coverage status and remaining evidence

- **Verified by automation on reviewed main:** startup/primary workflow availability; settings serialization and protected-secret migration; theme rendering; core artwork import/save and asset persistence; provider search/download and retry/cancellation paths; screenshot orchestration and batch cancellation; metadata preview/selected-field apply; fixture content.db editing, backup, rollback, and unsaved database navigation.
- **Covered on unmerged PR branches, not counted as main evidence:** GameData USB auto-detection, duplicate Title IDs across install folders, malformed layout feedback, conflicting platform-name precedence, disconnected selector reset, and selected-game multi-install cover import are exercised by PR #246. Its latest head `4b0689941c5e5d3133089b95069ee50f81899e4b` is based on current main and passed 292 unit tests, 37 Windows UI tests, live integration, and CodeQL. The branch is still unmerged, so its tests are not part of the main baseline.
- **Manual owner verification:** exact published single-file executable launch and disposable-data workflow on Windows 10 and Windows 11 (#214). CI verifies publish, staging, and file integrity but is not a substitute for launching the final executable on those operating systems.
- **Hardware-only owner verification:** uncompressed artwork channel order on a physical Xbox 360 (#234/#257). Automated byte-layout tests are useful but cannot establish console rendering behavior.
- **Not fully covered / follow-up:** exhaustive settings UX and DPAPI/filesystem failure combinations; all possible GameData scan and Title ID resolution edge cases; every local asset replace/slot-preview interaction; every online provider failure mode in the full UI; complete navigation/progress/error-recovery combinations. These should be tracked as discrete test cases or issues rather than inferred from broad suite success.

The audit issue #224 remains open until the remaining workflow inventory is mapped to exact tests or explicit manual procedures, discovered gaps are tracked, and the final report is synchronized to a validated current-main commit.


## Exact test-name index for the reviewed main baseline

The following names were confirmed in the test source files on `main` at commit `84c193bda3b494e3be05e1c3090e9fe1bada6850`:

- Startup: `MainWindowSmokeTests.Application_launches_and_exposes_primary_workflows`.
- GameData disconnect/reset: `GameDataAvailabilityWorkflowTests.Scan_reports_a_GameData_path_that_disappears_after_a_successful_scan`. Auto-detection and malformed-layout UI tests are on unmerged PR #246, not the main baseline.
- Local artwork: `ArtworkWorkflowTests.Cover_import_through_file_picker_saves_asset_to_every_matching_game_folder`; `RemainingArtworkWorkflowTests.Background_icon_banner_and_screenshot_imports_save_to_all_matching_folders`.
- Download All: `DownloadAllArtworkWorkflowTests.DownloadAllArtwork_keeps_successful_slots_and_reports_the_failed_slot`.
- Screenshot fallback: `ScreenshotProviderOrchestrationTests.PrimaryGalleryFailure_UsesIgdbFallbackAndSavesTheReturnedScreenshot`; `MalformedIgdbResponse_KeepsAndSavesValidPrimaryScreenshots`; `DuplicateScreenshotsAcrossProvidersAndExistingAsset_AreStoredOnlyOnce`; `MixedProviderFailures_SaveValidImagesAndReportExactFailureCount`.
- Screenshot cancellation: `ScreenshotProviderOrchestrationTests.CancellationDuringPrimaryLookup_StopsBeforeIgdbFallback`; `CancellationDuringPrimaryImageDownload_StopsBeforeIgdbFallback`; `CancellationDuringIgdbFallback_StopsBeforeImageDownloadAndDoesNotSave`; `CancellationDuringIgdbImageDownload_StopsBeforeSavingTheScreenshot`; `ScreenshotBatchCancellationWorkflowTests.Multi_game_batch_cancel_button_stops_the_active_provider_stage`.
- Screenshot merge: `ScreenshotMergeTests.ScreenshotPreparationAndMergeSkipDuplicatesAcrossProviderResultsAndExistingSlots`.
- Metadata: `MetadataWorkflowTests.Metadata_preview_can_be_cancelled_and_batch_field_selection_applies_only_selected_fields`.
- Database UI: `DatabaseWorkflowTests.Database_tab_edits_fixture_and_persists_change`; `DatabaseNavigationWorkflowTests.Unsaved_database_navigation_supports_cancel_discard_and_save`.
- Asset persistence: `AssetFilePersistenceTests.Save_WhenDestinationIsLocked_PreservesOriginalAndRemovesTemporaryFile`; `Save_WhenTemporaryWriteIsInterrupted_PreservesOriginalAndRemovesTemporaryFile`; `Save_WhenPromotionIsDenied_PreservesOriginalAndRemovesTemporaryFile`; `LoadAndSave_PreservesOpaqueHeaderAndSlotBytes`; `ReplaceImage_PreservesOtherSlotsOpaqueHeaderBytesAndReservedHeader`.
- Asset repair: `AssetFileRepairWorkflowTests.SaveImagesToFolders_WhenRepairConfirmed_BackupsOriginalAndWritesReplacement`; `SaveImagesToFolders_WhenRepairDeclined_LeavesOriginalBytesUntouched`.
- SQLite backup/update: `ContentDbUpdaterTests.BackupDatabase_IncludesCommittedWalDataAndProducesHealthyCopy`; `BackupDatabase_CanRestoreTheExactPreChangeDatabase`; `ApplyPreviewBatch_WhenDatabaseWriteFails_RollsBackAllChangesAndKeepsRestorableBackup`; `ApplyPreviewBatch_RejectsExternalEditsAndRollsBackTheWholeBatch`.
- SQLite table editing: `SqliteTableEditorTests.Editor_OpensDatabasePathContainingSemicolons`; `SaveChanges_QuotesTableAndColumnIdentifiers_AndOnlyWritesEditedCells`; `SaveChanges_RejectsAChangedCellThatWasModifiedExternally`; `LoadTable_UsesRowidForTableWithoutDeclaredPrimaryKey`.
- Offline game-list cache: `GameTitleDatabaseTests.ImportFiles_supports_ISO2GOD_tab_and_comma_delimited_lists`; `Invalid_import_does_not_replace_an_existing_offline_list`; `Refresh_downloads_valid_lists_and_the_next_instance_uses_them_offline`; `Failed_refresh_preserves_the_last_valid_list_for_that_console`; `Xbox_360_title_name_wins_when_a_Title_ID_is_present_in_both_lists`.

The source review confirms this is a representative named-test map, not a claim that every user action or failure permutation has been exhaustively tested. Any workflow without a named test above remains partial or manual as stated in the inventory.

## Final source-review continuation (2026-12-30)

The production startup and settings paths were rechecked on reviewed `main` commit `84c193bda3b494e3be05e1c3090e9fe1bada6850`, including `Program.Main`, `AppSettings.LoadFromFile` / `SaveToFile`, the settings menu handlers in `MainForm`, and the corresponding `AppSettingsTests`.

- Startup remains local and immediate in normal mode. Network-backed clients are created lazily by the application workflow; the `--ui-test` environment overrides are gated behind explicit UI test mode.
- DPAPI protection and migration of legacy plaintext IGDB secrets are covered by the exact tests listed above.
- **New source-level finding: #259.** `AppSettings.SaveToFile` catches and suppresses all exceptions, while settings menu handlers do not receive a save result. A failed write can therefore leave the current session preference changed but silently fail to persist it. `LoadFromFile` also returns defaults for read/parse errors without distinguishing a missing first-run file from an inaccessible or damaged existing file. This is tracked as a P2 usability/data-persistence issue; it is not represented as a confirmed field data-loss incident.
- The existing `AppSettingsTests` cover DPAPI round-trip, legacy-secret migration, and missing/corrupt protected-secret values. They do not cover filesystem write failure, inaccessible existing settings, or user-visible save-failure feedback. These are now explicit acceptance cases in #259.

The GameData UI gaps tracked by #245 have implementation and regression coverage on PR [#246](https://github.com/mamamiagit/Aurorix/pull/246), but that branch remains separate from `main`. Its latest head `4b0689941c5e5d3133089b95069ee50f81899e4b` passed Build/live integration [52782866724](https://github.com/mamamiagit/Aurorix/actions/runs/52782866724) and CodeQL [52782866735](https://github.com/mamamiagit/Aurorix/actions/runs/52782866735), including 292 unit tests and 37 Windows UI tests. The reviewed `main` baseline remains 292 unit tests and 35 Windows UI tests until those changes are merged.

The audit-document PR [#243](https://github.com/mamamiagit/Aurorix/pull/243) is synchronized with reviewed `main` and its latest head `6debc414ed33efecf7824c4fd22ddc05d4797f15` passed Build/live integration [52785324592](https://github.com/mamamiagit/Aurorix/actions/runs/52785324592) and CodeQL [52785324604](https://github.com/mamamiagit/Aurorix/actions/runs/52785324604). The latest run reports 292 unit tests, 35 Windows UI tests, clean NuGet audit, successful single-file publish/staging, and live provider checks.

PR #240 and PR #242 are now closed/merged and should no longer be described as open follow-ups. PRs #239, #241, #243, #244, #246, #247, #249, #255, and #257 remain separate review branches as applicable; none is counted as production-main evidence unless merged. PRs #256 and #258 propose restoring bundled offline CSV lists and conflict with the deliberate removal recorded above; they are not part of the audit baseline.

The remaining owner-controlled checks are the exact single-file executable test on Windows 10 and Windows 11 (#214) and physical Xbox 360 verification of uncompressed artwork channel order (#234/#257). The earlier BC3 hardware verification and actual `content.db` testing are complete and are not listed as pending. No video or UI-session recording is required. No merge, version change, tag, or release is part of this audit.


## Superseding status update (2026-12-30, latest CI)

This addendum supersedes earlier pending/queued CI statements and any PR status statements above that conflict with the latest GitHub checks. The production baseline remains `main` commit `84c193bda3b494e3be05e1c3090e9fe1bada6850`, project version `0.9.5`. The changes below remain on unmerged PR branches and are not part of that baseline.

- **PR #249, multi-install transaction safety:** current head `bc8f1827b33fcc3ebf57f34b7b93de79e2f295de`. Direct comparison against current main confirms 18 commits ahead, 0 behind, and exactly three changed files: `AssetFileRepairWorkflow.cs`, `AssetFileMultiInstallTransactionTests.cs`, and `AssetFileRepairWorkflowTests.cs`. Build/live integration [52809975884](https://github.com/mamamiagit/Aurorix/actions/runs/52809975884) passed restore, compilation, unit tests, NuGet audit, single-file Windows x64 publish/staging, executable verification, Windows UI automation, and live integration. Live checks for XboxUnity, Internet Archive fallback, Original Xbox metadata, and Xbox 360 / Original Xbox artwork passed. CodeQL [52809976023](https://github.com/mamamiagit/Aurorix/actions/runs/52809976023) passed. The PR remains open and unmerged.
- **PR #243, this audit documentation:** prior head `bd6fe5b97b9a392ffbff72d2a4fb31dc0e33bec6` passed Build/live integration [52810327902](https://github.com/mamamiagit/Aurorix/actions/runs/52810327902) and CodeQL [52810327888](https://github.com/mamamiagit/Aurorix/actions/runs/52810327888). Build, tests, dependency audit, single-file publish/staging, UI automation, executable verification, and live integration all passed. This addendum changes the documentation again, so the new head requires its own CI validation.
- **PR #261, settings persistence and IGDB removal:** Build [52803184513](https://github.com/mamamiagit/Aurorix/actions/runs/52803184513) and CodeQL [52803184559](https://github.com/mamamiagit/Aurorix/actions/runs/52803184559) passed on the reviewed head. The PR remains draft and unmerged.
- **PR #256, bundled offline catalogs:** the user-approved implementation bundles the new x360db Xbox 360 and MobCat Original Xbox lists as fallback resources, with imported/downloaded lists taking precedence; the older ISO2GOD CSVs remain excluded. Build [52800152579](https://github.com/mamamiagit/Aurorix/actions/runs/52800152579) and CodeQL [52800152624](https://github.com/mamamiagit/Aurorix/actions/runs/52800152624) passed. The implementation remains unmerged. Neither upstream repository exposed a license file during review; issue [#262](https://github.com/mamamiagit/Aurorix/issues/262) tracks verification of redistribution terms or obtaining permission. Attribution is not treated as redistribution permission.
- **PR #258** remains an open alternative to #256. PR #247 remains open although its relevant repair-backup coverage has been ported to #249. No PRs were merged or closed by this work.

Owner-controlled checks remain separate: Windows 10 and Windows 11 launch/restart verification of the exact standalone executable (#214), and physical Xbox 360/Aurora verification of uncompressed artwork channel order (#234/#257). Earlier BC3 artwork verification and actual `content.db` testing are complete. Rust parity remains paused and separate from C# release readiness. No version bump, tag, or release was performed.


## Latest remote verification refresh (2026-12-30, after prior addendum)

This section records the latest workflow results re-fetched from GitHub. It supersedes older run IDs or queued/in-progress statements above where they refer to the same PR head. These PR branches remain separate from production `main`; successful branch CI is not evidence that the changes are in the production baseline.

- **PR #249, multi-install transaction safety:** head `bc8f1827b33fcc3ebf57f34b7b93de79e2f295de`. Build/live integration [52809975884](https://github.com/actions/runs/52809975884) and CodeQL [52809976023](https://github.com/actions/runs/52809976023) both completed successfully. The Build job passed restore, compilation, unit tests, NuGet audit, single-file Windows x64 publish/staging, executable verification, Windows UI automation, and live provider integration. The release job was skipped as expected. PR remains open and unmerged.
- **PR #257, uncompressed A8R8G8B8 artwork:** head `73692828d871fc60dcb6745f4d7df2619d31a949`. Build [52806826646](https://github.com/actions/runs/52806826646) and CodeQL [52806826669](https://github.com/actions/runs/52806826669) both completed successfully, including unit/UI automation, dependency audit, single-file publish/staging, executable verification, and live provider integration. This does not establish how Aurora renders the uncompressed texture on physical hardware. Keep PR #257 in draft and do not merge until the owner records the physical Xbox 360/Aurora channel-order result for #234.
- **PR #256, bundled offline game lists:** current documentation-updated head `0001ee78f19c528c8ced0d736bcce1f584a885b1`. Build/live integration [52848858405](https://github.com/actions/runs/52848858405) and CodeQL [52848858397](https://github.com/actions/runs/52848858397) completed successfully. The approved implementation bundles only the new x360db and MobCat tab-delimited datasets as fallback resources; imported/downloaded lists take precedence and the older ISO2GOD lists remain excluded. Issue [#262](https://github.com/mamamiagit/Aurorix/issues/262) remains open because no explicit redistribution grant was located.
- **PR #261, settings persistence and IGDB removal:** head `e81305066c30e4e0f9efb435447737f655b07759`. Build [52803184513](https://github.com/actions/runs/52803184513) and CodeQL [52803184559](https://github.com/actions/runs/52803184559) completed successfully. PR remains draft and unmerged.
- **PR #243, this audit documentation:** current head before this refresh was `e2ee41b624e18ca5509d56dedd180da823e49fad`. Build/live integration [52848347655](https://github.com/actions/runs/52848347655) and CodeQL [52848347985](https://github.com/actions/runs/52848347985) completed successfully. This documentation commit requires its own fresh checks.
- **PR #246, GameData UI coverage:** head `4b0689941c5e5d3133089b95069ee50f81899e4b`; Build [52782866724](https://github.com/actions/runs/52782866724) and CodeQL [52782866735](https://github.com/actions/runs/52782866735) remain successful. Its changes are not part of `main`.
- **PR #258** remains an alternative implementation to #256; no decision to close it is recorded. PR #247 remains open although its relevant backup coverage has been ported into #249.

### Combined integration limitation

PRs #246, #256, and #261 all modify overlapping GameData/MainForm code. Their independent green checks do not validate the combined behavior. The GitHub connector can inspect repository objects and update branches/files, but the current environment has no working local Git checkout or Windows build/test runtime. A synchronized integration branch has therefore not been created, and no merge-tree conflict resolution or combined test result is claimed. The safe next step remains a real development workspace with Git and Windows/.NET test capability; resolve the overlap there and validate the combined candidate before considering any merge.

Production baseline remains the reviewed `main` commit `84c193bda3b494e3be05e1c3090e9fe1bada6850`, version `0.9.5`. Owner-controlled Windows 10/11 executable verification (#214) and physical uncompressed-artwork verification (#234/#257) remain separate gates. BC3 hardware verification and actual `content.db` testing are complete. No PR merge/closure, version change, tag, or release was performed by this refresh.
