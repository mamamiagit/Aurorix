# Offline feature audit

## Scope and evidence

This audit checks whether local Aurorix workflows depend on live artwork or metadata providers. The evidence below is deterministic unit/UI automation using temporary files, SQLite fixtures, and local provider fixtures. It does not claim that every feature has been manually exercised on a PC with all outbound network access disabled.

| Area | Existing evidence | Assessment |
|---|---|---|
| Startup and GameData discovery | `Program.Main` starts `MainForm` directly and explicitly keeps startup local/immediate; `MainWindowSmokeTests.Application_launches_and_exposes_primary_workflows`; `GameDataDiscoveryWorkflowTests.Auto_detect_finds_fixture_drive_and_loads_duplicate_title_ids_once`; `GameDataAvailabilityWorkflowTests.Scan_reports_a_GameData_path_that_disappears_after_a_successful_scan` | Startup performs no provider connectivity probes. Local fixture scanning, duplicate install resolution, and disconnected-path feedback are covered. |
| Offline game names | `OfflineGameNameCatalogTests.EmbeddedLists_ResolveKnownGamesAndTheirPlatforms`; `OfflineGameNameCatalogTests.ResolveDisplayName_ImportedNameTakesPriorityOverBundledFallback`; `GameTitleDatabaseTests.Refresh_downloads_valid_lists_and_the_next_instance_uses_them_offline`; `GameTitleDatabaseTests.Failed_refresh_preserves_the_last_valid_list_for_that_console` | Embedded catalogs and previously validated downloaded/imported lists support name resolution after a refresh failure. |
| Local artwork import and replacement | `AssetFilePersistenceTests.SaveAndLoad_UncompressedImage_RoundTripsPixelsAndPaddedRows`; `AssetFilePersistenceTests.ReplaceImage_PreservesOtherSlotsOpaqueHeaderBytesAndReservedHeader`; `ArtworkWorkflowTests.Cover_import_through_file_picker_saves_asset_to_every_matching_game_folder`; `RemainingArtworkWorkflowTests.Background_icon_banner_and_screenshot_imports_save_to_all_matching_folders` | Local image decoding, asset serialization, slot preservation, and multi-install writes are covered with local fixtures. |
| Database browse/edit/backup/restore | `SqliteTableEditorTests.SaveChanges_QuotesTableAndColumnIdentifiers_AndOnlyWritesEditedCells`; `SqliteTableEditorTests.RestoreFromBackup_CreatesSafetyCopyAndRestoresVerifiedDatabase`; `ContentDbBatchTests.BackupDatabase_MakesAnIdenticalCopyNextToTheOriginal`; `ContentDbBatchTests.ApplyBatch_UpdatesBothTables_AndNeverTouchesOtherColumnsOrGames` | SQLite editing and recovery use local test databases; no provider is required. |
| Provider failures and partial success | `ScreenshotProviderOrchestrationTests.PrimaryGalleryFailure_ReportsUnavailableWithoutCredentialFallbackOrWriting`; `DownloadAllArtworkWorkflowTests.DownloadAllArtwork_keeps_successful_slots_and_reports_the_failed_slot`; `OnlineAssetsWorkflowTests.Use_this_cover_with_damaged_asset_reports_error_without_writing_or_disabling_button` | Provider errors are surfaced and independent successful work is retained where applicable. These tests use controlled fixtures, not public services. |

## Boundaries and remaining verification

- `Aurorix/Program.cs` documents and implements local, immediate startup: normal launches create the main form and initialize provider client objects without sending network requests; lookups remain lazy and start only when the user invokes an online workflow.
- The deterministic unit and UI suites do not require live artwork providers for the local workflows listed above. UI test mode can route online-provider clients to local fixture endpoints. The live integration project is separate and explicitly contacts external services.
- The repository does not yet have a single end-to-end UI test that blocks all outbound network traffic at the operating-system level and then walks through startup, GameData scan, local asset replacement, database editing, and backup/restore in one run.
- The UI test environment uses local fixture providers for online workflows; that proves deterministic provider handling, not that every network-dependent UI action behaves identically under a complete system-wide network outage.
- A manual owner smoke test with Wi-Fi disabled and disposable GameData/content.db copies remains useful before release. Do not substitute CI fixtures for that physical environment check.

## Conclusion

The existing test evidence supports the claim that local title resolution, asset import/save, and database editing/backup are implemented independently of live provider availability. The strict system-wide offline end-to-end check remains unverified. Keep issue #270 open until that final check is recorded or a dedicated network-denied UI test is added.