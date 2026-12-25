# Rust and C# feature parity

The C# WinForms application on `main` remains the production implementation. The Rust rewrite is a parallel implementation and must not replace the C# release until the required workflows are implemented, tested, and reviewed.

Use these status values consistently:

- **Complete**: behavior matches the C# production workflow and has feature-specific automated or documented manual verification.
- **Partial**: some behavior exists, but important workflow steps or verification remain.
- **Missing**: the capability is not implemented.
- **Not verified**: implementation or release behavior may exist, but there is not enough evidence to mark it complete.

A passing general build is not feature-specific evidence. Add named test cases, CI run links, or dated manual test records to the evidence column before changing a status to Complete.

| Capability | C# production app | Rust rewrite | Remaining implementation / parity work | Verification evidence |
|---|---|---|---|---|
| Aurora asset parsing and writing | Complete | Complete | Maintain shared-format fixtures, malformed-file coverage, and source-preservation checks. | Rust workspace tests pass in CI. Link the specific parser/writer regression tests here. |
| BC3 encode/decode and Xbox 360 endian/pitch handling | Complete | Partial | Keep cross-implementation fixtures and validate Rust-generated output on physical Xbox 360 hardware. | Six-image hardware validation is recorded for the C# production build only. Rust hardware validation is outstanding. |
| Single-file asset editing | Complete | Complete | Verify save-copy behavior, slot targeting, and source preservation against C# behavior. | Link named Rust import/write tests and a matching C# regression test. |
| GameData folder discovery and scanning | Complete | Missing | Implement folder selection, USB discovery, Title ID matching, duplicate-install handling, alphabetical game identification, and scan error reporting. | No Rust implementation or feature test recorded. |
| Multi-folder artwork updates | Complete | Missing | Apply changes safely to every matching install with preflight checks, cancellation, and accurate partial-failure reporting. | No Rust implementation or feature test recorded. |
| Cover, Background, Icon/Banner, and Screenshot workflows | Complete | Partial | Match all tabs, slot selection, preview invalidation, image replacement, and save behavior. | Link feature-specific UI and asset tests for each workflow. Rust desktop UI automation is outstanding. |
| Online artwork providers | Complete | Partial | Match provider coverage, redirect validation, response limits, cancellation, retry rules, and fallback behavior. | Link provider tests for XboxUnity, x360db, and IGDB, including cancellation and redirect cases. |
| Original Xbox metadata | Complete | Missing | Implement MobCat Title ID lookup, synopsis workbook download/validation/cache, exact-title matching, regional merge, and metadata application. | No Rust implementation or live integration evidence recorded. |
| Metadata preview and batch apply | Complete | Partial | Match C# preview semantics, selectable fields, batch behavior, conflict detection, and backup guarantees. | Link tests for preview, field selection, batch apply, conflict handling, and backup creation. |
| SQLite table browsing and editing | Complete | Partial | Match data-type preservation, row targeting, optimistic concurrency, and explicit handling of unsupported schemas, including WITHOUT ROWID tables. | Link tests for data types, stale-row conflicts, composite keys, and unsupported schemas. |
| Database backup and recovery | Complete | Partial | Verify consistent backups including committed WAL content and safe restore/recovery behavior. | Link tests that exercise WAL-backed databases and restore verification. |
| Persistent application settings | Complete | Partial | Persist user preferences and protect provider credentials with platform-appropriate secure storage. | Link settings round-trip tests and credential-storage/security verification. |
| Unsaved-change protection | Complete | Partial | Cover asset edits, database edits, application close, and every navigation transition that can discard changes. | Link automated tests for each discard/save/cancel path. |
| Error reporting and cancellation | Complete | Partial | Match actionable errors, bounded retries, cancellation propagation, provider fallback, and accurate success/failure UI. | Link tests for cancellation, timeout, fallback, and failure-state reporting. |
| Automated core tests | Complete | Complete | Keep regression tests for every implemented parity item on all supported CI platforms. | Rust formatting, Clippy, tests, and platform builds passed in the latest recorded Rust CI run. Add feature-level test links as rows are verified. |
| Desktop UI automation | Complete | Missing | Add automated UI interaction tests for critical Rust workflows, including artwork editing, metadata, database editing, and unsaved-change prompts. | No Rust desktop UI automation suite recorded. |
| Release packaging and upgrade safety | Complete | Not verified | Define Rust package identity, versioning, installation/update behavior, artifact validation, and release workflow. Keep legacy C# publishing disabled on the Rust branch. | Rust platform release builds pass in CI. Installer/upgrade behavior and production release process are not yet verified. |

## Verification record

For each completed capability, record:

1. The exact automated test name(s), with the project and path.
2. The CI run URL and platform(s), when CI is the evidence.
3. A dated manual test record when automation is not practical, including the app build, test environment, steps, and observed result.
4. Any hardware-specific validation separately from emulator or unit-test results.

Do not treat a general green CI run as proof that every feature works. A feature remains Partial or Not verified until its own acceptance criteria have evidence.

## Release readiness gate

Do not promote Rust to the production release path until:

1. Every required user-facing workflow is Complete or has an explicitly approved product decision documenting the intentional difference.
2. Core and feature-specific tests pass on every supported platform.
3. Desktop UI automation covers the critical workflows.
4. Asset and database regression fixtures pass against known-good C# behavior.
5. Rust-generated assets have passed the required physical Xbox 360 hardware validation.
6. Release packaging, installation, and upgrade behavior are verified.
7. The project owner explicitly approves the production transition.

The C# application remains the supported production release while this checklist is incomplete.
