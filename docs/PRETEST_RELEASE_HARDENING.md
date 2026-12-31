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

- Production baseline: `main` at `84c193bda3b494e3be05e1c3090e9fe1bada6850`; release candidate branch: `integration/pr-246-256-261`.
- Last fully CI-verified application/test candidate: `5dbfdcd67ece9a24110cee0863084c6218a1c0d6`.
- PR Build run [53007490710](https://github.com/mamamiagit/Aurorix/actions/runs/53007490710) passed. Build completed with 0 warnings and 0 errors; 316/316 unit tests passed; 33/33 regular Windows UI tests passed; the separate published-executable offline startup/settings-retention/replacement test passed 1/1.
- The offline test installed and verified an outbound Windows Firewall block scoped to the published Aurorix executable. It did not disable every network adapter or prove all local workflows under OS-wide disconnection.
- NuGet audit: zero moderate/low and zero high/critical advisory entries across the application, unit-test, UI-test, and integration-test project groups.
- CodeQL run [53007490724](https://github.com/mamamiagit/Aurorix/actions/runs/53007490724) passed using the security-extended C# query suite; SARIF uploaded successfully and the repository alert export reported 0 open alerts (0 high/critical, 0 moderate).
- Live provider checks in Build run 53007490710 passed: XboxUnity returned 3 cover images; Internet Archive fallback passed; Original Xbox metadata preview/write/read-back passed; Xbox 360 and Original Xbox screenshot/artwork checks passed. Modern Warfare 2's 20 screenshots were saved and reopened; Halo, Fable, and Project Gotham each returned 4 valid screenshots. GTA's checked archive currently lists no in-game screenshot files.
- Exact CI executable: `Aurorix-win-x64.exe`, 62,103,221 bytes, SHA-256 `504bf2923a8173ba6f3823da318eba5010426b92b7e2bf3868e8afb3afc8e44b`. The downloaded artifact's checksum sidecar matches the independently calculated hash. This is a CI candidate artifact, not a published release.
- The executable artifact contains the MIT license, third-party notices, and individual runtime license/notice files. Its PE format is Windows x64.
- Follow-up test-only commit `98143193d4fb9949ff800b65c6c69ba5e8e5ab79` adds 15 image-format/extension/resize test cases covering PNG, JPEG, BMP, GIF, WebP, supported extensions, unsupported extensions, and transparent aspect-ratio-preserving cover resizing. **These new tests have not yet been run by CI and are not counted in the 316 passing unit tests.** The executable code is unchanged by this test-only commit.
- The current candidate remains on the integration branch. No merge to `main`, version bump, tag, or release publication was made.

## Remaining owner and external gates

- Run the exact CI executable on the supported Windows 10 edition and Windows 11, as a standard non-administrator user, from a path containing spaces, using disposable GameData and content.db copies. The Windows 10 Home/Pro 22H2 support caveat remains.
- Complete the full OS-level offline acceptance run described above.
- Complete physical Xbox 360 verification of uncompressed A8R8G8B8 artwork. The existing BC3 physical pass does not validate the uncompressed channel order, endian mode, or swizzle.
- Complete the final audit against the actual merged `main` commit after owner-approved integration.
- Accept or replace the prerelease FluentIcons.WinForms dependency and confirm the catalog redistribution position with maintainers.
- Owner approval is still required for the final supported-Windows statement, version bump, tag, and release.
