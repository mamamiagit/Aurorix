# Pre-test release hardening — December 31, 2026

This checklist records the candidate-branch work completed before the remaining owner-side desktop and Xbox 360 checks. It does not authorize merging or publishing 1.0.0.

## Completed candidate hardening

- First-run settings migration from `%APPDATA%\AuroraAssetTool\settings.json` to `%APPDATA%\Aurorix\settings.json`, including preservation of supported preferences, removal of obsolete IGDB credential fields after a successful migration, and safe warning behavior when migration writes fail.
- Migration of the two known Original Xbox offline metadata cache files from `%LOCALAPPDATA%\AuroraAssetTool\MetadataCache` to the Aurorix cache directory, without overwriting existing current-cache files.
- Atomic settings and diagnostics exports using same-directory temporary files; old exports remain intact when promotion fails, and a diagnostics archive cannot include itself when saved under the log directory.
- Explorer arguments quoted for settings/cache/backup paths containing spaces.
- Image codec and resize coverage for PNG, JPEG, BMP, GIF, WebP, supported/unsupported extensions, aspect ratio, and transparent padding.
- Published-executable offline startup test now covers legacy settings migration, obsolete credential removal, metadata-cache migration, executable replacement, and settings retention.
- Existing asset-write rollback, SQLite backup/restore/WAL recovery, provider cancellation/fallback, screenshot batch, and content.db transaction safeguards remain covered by the regression suite.

## Latest automated candidate evidence

- Validated application/test source: `f369ebbcb931668a9f87fb8a35bbd468f4de4665`, on `integration/pr-246-256-261`.
- PR Build and live integration [run 53023954093](https://github.com/mamamiagit/Aurorix/actions/runs/53023954093) passed: 341/341 unit tests, 33/33 Windows UI tests, and 1/1 packaged offline startup/settings-retention/replacement test. Build completed with 0 warnings and 0 errors.
- Push Build and live integration [run 53023947142](https://github.com/mamamiagit/Aurorix/actions/runs/53023947142) also passed.
- NuGet audit: 0 moderate/low and 0 high/critical advisory entries across the application and test projects.
- CodeQL PR run [53023954073](https://github.com/mamamiagit/Aurorix/actions/runs/53023954073) and push run [53023947159](https://github.com/mamamiagit/Aurorix/actions/runs/53023947159) passed; SARIF uploaded; 0 open repository alerts.
- Live integration passed XboxUnity cover retrieval (3 verified images), Internet Archive fallback (valid 900×600 image), Original Xbox metadata lookup and content.db preview/write/read-back, Xbox 360 artwork/screenshots, and Original Xbox screenshot/artwork providers. Modern Warfare 2's 20 screenshots were saved and reopened; Halo, Fable, and Project Gotham each returned 4 valid Original Xbox screenshots. Missing exact-title banners and unavailable GTA background/screenshots were reported as unavailable.
- Exact PR #264 CI executable: `Aurorix-win-x64.exe`, 62,104,260 bytes, SHA-256 `ff8d7366efd16dd7b11d04c53880d41a169d9ed3abffc282a46f075a651d9141`. Artifact sidecar independently verified. Package includes MIT license, third-party notices, and runtime license files. The executable is unsigned (no Authenticode certificate table).
- The offline CI check blocks outbound traffic for the Aurorix process. It is not a full OS-wide network-disconnection test.

## Separate uncompressed-artwork hardware build

- PR #257 Build run [53019314545](https://github.com/mamamiagit/Aurorix/actions/runs/53019314545) passed 296/296 unit tests, 35/35 UI tests, live provider checks, and CodeQL with 0 open alerts.
- Exact PR #257 executable: 62,011,489 bytes, SHA-256 `bb6884870626bf9dba5fdd30cf28666de67c3f254e47f8662afcd5894ff1ad6c`.
- This is the build to use for physical uncompressed A8R8G8B8 verification. The PR #264 candidate does not contain that change. PR #257 must remain open until the console result is recorded and the fix is ported into the current Aurorix source.
- The old BC3 hardware test PNG files are not committed in the repository; use local copies from the prior test session or an equivalent test image.

## Remaining owner and external gates

- Physical Xbox 360 verification of uncompressed A8R8G8B8 channel order, endian mode, swizzle, transparency, and row alignment. The already-completed BC3 hardware test does not validate this path.
- Owner smoke test of the exact PR #264 executable on supported Windows 11 x64 as a standard non-admin user, using disposable GameData and content.db copies and a path containing spaces. Windows 10 Home/Pro 22H2 is outside the documented .NET 10 support baseline; supported Enterprise/LTSC editions remain unverified.
- Full OS-wide offline acceptance; CI currently blocks outbound traffic for the application process only.
- No dedicated full Original Xbox online-artwork UI automation and no dedicated SettingsForm backup/restore/retention UI automation. Provider/service and backup/database layers are covered.
- Owner decision on FluentIcons.WinForms 2.1.348-preview, catalog redistribution for x360db/MobCat datasets, and whether public release requires Authenticode signing.
- Final audit against the actual merged `main` commit after owner-approved integration.

The owner has already completed physical BC3 verification and real `content.db` testing. Do not repeat them as remaining blockers.

No changes to `main`, project version, tags, or published releases were made. PR #264 and PR #257 remain draft; release recommendation is HOLD.
