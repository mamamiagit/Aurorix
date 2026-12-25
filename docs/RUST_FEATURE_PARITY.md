# Rust and C# feature parity

The C# WinForms application on `main` remains the production implementation. The Rust rewrite is a parallel implementation and must not replace the C# release until the required workflows below are implemented, tested, and reviewed.

Status values: **Complete**, **Partial**, **Missing**, or **Not verified**.

| Capability | C# production app | Rust rewrite | Required work / evidence |
|---|---|---|---|
| Aurora asset parsing and writing | Complete | Complete | Maintain shared-format regression fixtures and malformed-file tests. |
| BC3 encode/decode and Xbox 360 endian/pitch handling | Complete | Partial | Keep cross-implementation fixtures and validate Rust-generated output on physical Xbox 360 hardware. The recorded six-image hardware test used the C# production build. |
| Single-file asset editing | Complete | Complete | Verify save-copy behavior and source preservation. |
| GameData discovery and title resolution | Complete | Partial | Rust supports folder selection, two-layout drive discovery, validation, persisted path, and offline scanning. Background name lookup now uses x360db first and XboxUnity last, with a tested MobCat fallback position, a five-worker limit, Unknown Title fallback, and deterministic alphabetical sorting. Connect the MobCat client from #178, then add UI automation and multi-install artwork operations. See #169 and #170. |
| Multi-folder artwork updates | Complete | Missing | Apply changes to every matching install with preflight and accurate partial-failure reporting. |
| Cover, Background, Icon/Banner, Screenshots | Complete | Partial | Implement all workflows, slot selection, preview invalidation, and save behavior. |
| Online artwork providers | Complete | Partial | Match provider coverage, redirect validation, response limits, cancellation, and fallback behavior. |
| Original Xbox metadata | Complete | Missing | Implement MobCat lookup, synopsis workbook validation/cache, exact-title matching, and metadata merge. |
| Metadata preview and batch apply | Complete | Partial | Match preview semantics, batch behavior, conflict detection, and backup guarantees. |
| SQLite table browsing and editing | Complete | Partial | Match type preservation, row targeting, optimistic concurrency, and unsupported-schema handling. |
| Database backup and recovery | Complete | Partial | Verify consistent backups including committed WAL content and safe restore behavior. |
| Persistent application settings | Complete | Partial | Persist preferences safely and protect credentials with platform-appropriate secure storage. |
| Unsaved-change protection | Complete | Partial | Cover asset, database, and application close/navigation transitions. |
| Error reporting and cancellation | Complete | Partial | Match actionable errors, bounded retries, cancellation, and accurate UI status. |
| Automated core tests | Complete | Complete | Maintain regression coverage for every implemented parity item across supported CI platforms. |
| Desktop UI automation | Complete | Missing | Add automated UI interaction tests for critical Rust workflows. |
| Release packaging and upgrade safety | Complete | Not verified | Define Rust package identity, versioning, release workflow, and prevent legacy C# publishing from this branch. |

## Release readiness gate

Do not promote Rust to the production release path until all required user-facing workflows are complete or explicitly approved as intentional differences, core tests pass on every supported platform, desktop UI automation covers critical workflows, shared asset/database fixtures pass, release packaging and update behavior are verified, and the project owner approves the transition.

The C# application remains the supported release while this checklist is incomplete.
