# Pre-test and 1.0.0 release hardening

This checklist separates automated evidence from checks that require an owner-controlled Windows installation or physical Xbox 360. A green CI run does not waive a hardware or owner gate.

## Automated gates

- [x] Build the self-contained Windows x64 single-file executable (Windows CI, commit 7bfa038).
- [x] Run unit tests and Windows UI automation against the published executable (316 unit tests and 34 UI tests passed).
- [x] Run the published executable with outbound network access blocked for the application process (Windows Firewall process-scoped block test passed).
- [x] Verify packaged startup, clean shutdown, and settings retention after executable replacement using an isolated profile whose path contains spaces and non-ASCII characters.
- [x] Verify the staged executable matches the published executable and publish a SHA-256 sidecar.
- [x] Run NuGet vulnerability and dependency inventory checks for application, unit-test, UI-test, and integration-test projects (zero advisory entries).
- [x] Run CodeQL and inspect the SARIF result (0 SARIF findings and 0 open repository alerts).
- [x] Run provider integration checks separately from deterministic offline tests; XboxUnity, Internet Archive fallback, Original Xbox metadata, and artwork-provider smoke tests passed.

## Data integrity and recovery

The unit suite covers damaged asset repair, pre-write backups, multi-install rollback, failed promotion, settings corruption, failed settings writes, SQLite editing, and artwork persistence. Keep these tests deterministic and use disposable temporary directories. Do not use a real GameData folder or the user's live content.db in CI.

## Offline behavior

The offline packaged-startup test blocks outbound traffic for the published executable and verifies that the application still opens and saves first-run settings. The UI and unit suites exercise local catalogs, local asset operations, SQLite editing, provider failure paths, and fixture-backed service flows.

This process-level firewall test does not prove every workflow works on a machine with all network adapters disconnected. The full owner offline acceptance test must additionally disable network connectivity at the OS level and exercise local GameData scanning, database editing, artwork import/export, cached catalogs, and graceful provider error handling.

## Windows compatibility and deployment

CI validates the self-contained Windows x64 executable on the current GitHub-hosted Windows runner, including a staging path with spaces. Owner acceptance remains required on the intended Windows 10 and Windows 11 installations, under a standard non-administrator account, and with the executable launched from a non-default path.

The application targets .NET 10 Windows. Windows 10 support is limited to Microsoft's supported Enterprise/LTSC editions; do not claim general Windows 10 Home/Pro 22H2 support for this target.

## Dependency and licensing review

- FluentIcons.WinForms is pinned to 2.1.348-preview; the package line currently used by Aurorix is prerelease. CI's vulnerability audit is not a substitute for a stability or licensing review.
- The package wrapper and upstream icon set are attributed in THIRD-PARTY-NOTICES.md, with license texts in licenses/.
- The bundled x360db and MobCat catalogs have provenance and attribution recorded in Aurorix/Resources/SOURCES.md and THIRD-PARTY-NOTICES.md. The source repositories did not provide a separately identified license during the recorded review; maintainers should confirm redistribution terms before treating this as a fully cleared 1.0.0 release dependency.
- Do not silently replace icon packages or bundled catalogs as part of a release-only cleanup. Any replacement requires visual, functional, attribution, and CI review.

## Owner and hardware gates

- [ ] Run the exact CI executable on the supported Windows 10 edition and Windows 11, with disposable GameData and content.db copies.
- [ ] Complete the full OS-level offline acceptance run described above.
- [ ] Complete physical Xbox 360 verification of uncompressed A8R8G8B8 artwork before closing the hardware-blocked artwork change.
- [ ] Review the final audit against the actual merged main commit.
- [ ] Accept or replace the prerelease FluentIcons dependency and confirm third-party catalog redistribution terms.
- [ ] Approve the final supported-Windows statement, version bump, tag, and release.

## Artifact provenance

For each candidate, retain the exact source commit, workflow run links, unit/UI test counts, dependency audit, CodeQL result, executable SHA-256, and checksum sidecar. Do not describe a CI artifact as a published release until an owner-approved tag and release exist.


## Latest automated candidate evidence

- Candidate head: c2535163f17139dfcf4c7dbb1716e80f1d11f23e on `integration/pr-246-256-261`.
- PR Build workflow: 53006186238 passed; push Build workflow: 53006177743 passed.
- 316 unit tests passed; 33 Windows UI automation tests passed; the separate published-executable offline startup/replacement test passed.
- NuGet audit: zero moderate/low and zero high/critical advisory entries across the four project groups.
- CodeQL workflow 53005254221 passed on the immediately preceding integration candidate with zero open alerts. The only later application-branch change was a test-only executable-replacement retry; no production source changed. The CodeQL rerun 53006186277 was cancelled during its build step and is not counted as a pass.
- Live provider integration workflow 52988363524 passed against the integration base; no provider implementation changed in this hardening work.
- Executable SHA-256: be4c59d13ae60bd5ea86476aab1cfa716c0ac0f3aba9d1ad9ad2904ee8e4961b.
