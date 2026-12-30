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
| Startup and primary navigation | `MainWindowSmokeTests.Application_launches_and_exposes_primary_workflows` | Verified by UI automation for launch and primary workflow availability. |
| Settings and provider credentials | `AppSettingsTests.ProtectedSecret_RoundTripsForCurrentUser`, `Deserialize_LegacyPlaintextSecretCanBeMigratedOnNextSave`, `Load_ImmediatelyMigratesLegacyPlaintextSecret`, `Deserialize_MissingOrCorruptProtectedSecretDoesNotThrow`; `OnlineAssetsWorkflowTests.Igdb_credentials_dialog_saves_client_id_and_protects_secret` | Settings serialization, secret protection, legacy migration, and the credential dialog are covered. Full preference UX and every filesystem/DPAPI failure mode are not exhaustively covered. |
| Theme and visual layout | `IconContactSheetTests`, `WinFormsPreviewArtifactTests.Captures_light_dark_advanced_and_game_selector_previews`, `PopulatedWinFormsPreviewArtifactTests.Captures_populated_game_artwork_online_assets_and_advanced_views_in_both_themes` | Theme rendering and populated preview artifacts are covered. The latest main commit predates open theme-toggle PR #239. |
| GameData discovery and scanning | `GameDataAvailabilityWorkflowTests.Scan_reports_a_GameData_path_that_disappears_after_a_successful_scan`; grouped selector and launch coverage in the UI suite | Disconnected-path handling is covered. Auto-detection, malformed layouts, duplicate installs, every scan failure, and all Title ID resolution cases are not fully represented by UI tests. |
| Local artwork import and save | `ArtworkWorkflowTests.Cover_import_through_file_picker_saves_asset_to_every_matching_game_folder`; `RemainingArtworkWorkflowTests.Background_icon_banner_and_screenshot_imports_save_to_all_matching_folders` | Cover, background, icon, banner, screenshot, and multi-install import paths have UI coverage. |
| Asset file integrity | `AssetFilePersistenceTests`, `AssetFileRepairWorkflowTests`, `AssetFileSharedDataTests`, `AssetFileTextureValidationTests`, and BC3 codec/alpha/color tests | Persistence, interruption, temporary-file handling, damaged-file recovery, slot preservation, and codec behavior have focused unit coverage. Physical console interpretation of uncompressed artwork remains outside automated verification. |
| Online artwork and provider reliability | `OnlineAssetsWorkflowTests`, `DownloadAllArtworkWorkflowTests.DownloadAllArtwork_keeps_successful_slots_and_reports_the_failed_slot`, `ArtworkNetworkCacheTests`, and provider client unit tests | Search, selection, provider artwork, lazy thumbnails, retry, caching, cancellation, partial failures, and screenshot fallback have automated coverage. Live provider checks also passed in the baseline run. |
| Screenshot workflows | `ScreenshotProviderOrchestrationTests` (primary failure, IGDB fallback, malformed data, duplicates, mixed failures, cancellation); `ScreenshotBatchCancellationWorkflowTests.Multi_game_batch_cancel_button_stops_the_active_provider_stage`; `ScreenshotMergeTests` | Provider orchestration, duplicate handling, partial failures, and cancellation stages are covered. |
| Metadata preview and batch apply | `MetadataWorkflowTests.Metadata_preview_can_be_cancelled_and_batch_field_selection_applies_only_selected_fields`; `ContentDbBatchTests`; `ContentDbUpdaterTests`; Original Xbox metadata client tests | Preview, selected-field application, duplicate rows, stale-preview detection, provider parsing, and batch rollback are covered. |
| content.db editing and recovery | `DatabaseWorkflowTests.Database_tab_edits_fixture_and_persists_change`; `DatabaseNavigationWorkflowTests.Unsaved_database_navigation_supports_cancel_discard_and_save`; `ContentDbUpdaterTests`; `SqliteTableEditorTests` | Fixture editing, navigation decisions, backups, WAL consistency, rollback, and optimistic conflict checks have automated coverage. |
| Application shutdown and cancellation | Main form teardown and cancellation hardening are part of the reviewed source history; provider and batch cancellation tests cover active operations | Active provider cancellation and teardown paths are covered. Artwork imports save immediately, so there is no pending unsaved artwork-edit state to preserve during navigation. Database unsaved-change navigation is covered separately by `DatabaseNavigationWorkflowTests`. |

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
- [#246 GameData discovery UI regression coverage](https://github.com/mamamiagit/Aurorix/pull/246): latest head `d27902d52be38e1c1a47760ad2f64992db9965c1` is based on current `main` commit `84c193bda3b494e3be05e1c3090e9fe1bada6850`. The previous keyboard-navigation regression was fixed by handling Up/Down before the native ComboBox changes its highlighted row. Build run [52685949039](https://github.com/mamamiagit/Aurorix/actions/runs/52685949039) passed with 292 unit tests and 37 Windows UI tests; NuGet audit, single-file publish/staging, and live integration passed. CodeQL run [52685949042](https://github.com/mamamiagit/Aurorix/actions/runs/52685949042) passed. This test/regression branch remains unmerged and is not part of the reviewed `main` baseline.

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

The current-main evidence above supersedes the original 2026-12-28 automated baseline counts and the earlier 2026-12-29 branch-status note where they differ. PR #246's earlier 36-pass/1-failure result was resolved on head `d27902d52be38e1c1a47760ad2f64992db9965c1`, with all 37 Windows UI tests passing. PR #246 remains unmerged, so its branch-only tests are not counted in the current-main 35-test UI baseline.

The audit branch has been synchronized with current `main` by a merge commit. The synchronization commit still requires fresh Build and CodeQL validation before merge. The pre-sync audit head passed Build run [52687215066](https://github.com/mamamiagit/Aurorix/actions/runs/52687215066) and CodeQL run [52687215087](https://github.com/mamamiagit/Aurorix/actions/runs/52687215087). No PR was merged, and no release, version bump, or tag was performed.


## Coverage status and remaining evidence

- **Verified by automation on reviewed main:** startup/primary workflow availability; settings serialization and protected-secret migration; theme rendering; core artwork import/save and asset persistence; provider search/download and retry/cancellation paths; screenshot orchestration and batch cancellation; metadata preview/selected-field apply; fixture content.db editing, backup, rollback, and unsaved database navigation.
- **Covered on unmerged PR branches, not counted as main evidence:** GameData USB auto-detection, duplicate Title IDs across install folders, malformed layout feedback, conflicting platform-name precedence, disconnected selector reset, and selected-game multi-install cover import are exercised by PR #246. Its pre-sync head passed 292 unit tests, 37 UI tests, live integration, and CodeQL. Synchronization and fresh CI remain required.
- **Manual owner verification:** exact published single-file executable launch and disposable-data workflow on Windows 10 and Windows 11 (#214). CI verifies publish, staging, and file integrity but is not a substitute for launching the final executable on those operating systems.
- **Hardware-only owner verification:** uncompressed artwork channel order on a physical Xbox 360 (#234/#257). Automated byte-layout tests are useful but cannot establish console rendering behavior.
- **Not fully covered / follow-up:** exhaustive settings UX and DPAPI/filesystem failure combinations; all possible GameData scan and Title ID resolution edge cases; every local asset replace/slot-preview interaction; every online provider failure mode in the full UI; complete navigation/progress/error-recovery combinations. These should be tracked as discrete test cases or issues rather than inferred from broad suite success.

The audit issue #224 remains open until the remaining workflow inventory is mapped to exact tests or explicit manual procedures, discovered gaps are tracked, and the final report is synchronized to a validated current-main commit.
