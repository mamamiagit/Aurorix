# Rust and C# feature parity

The C# WinForms application on `main` remains the production implementation. The Rust rewrite is a parallel implementation and must not replace the C# release until the required workflows below are implemented, tested, and reviewed.

Status values: **Complete**, **Partial**, **Missing**, or **Not verified**. Update this table when implementation or test evidence changes.

| Capability | C# production app | Rust rewrite | Required work / evidence |
|---|---|---|---|
| Aurora asset parsing and writing | Complete | Complete | Maintain shared-format regression fixtures and malformed-file tests. |
| BC3 encode/decode and Xbox 360 endian/pitch handling | Complete | Partial | Keep cross-implementation fixtures and validate Rust-generated output on physical Xbox 360 hardware. The recorded six-image hardware test used the C# production build. |
| Single-file asset editing | Complete | Complete | Verify save-copy behavior and source preservation. |
| GameData folder discovery and scanning | Complete | Missing | Implement folder selection, discovery, Title ID matching, duplicate install handling, and scan error reporting. |
| Multi-folder artwork updates | Complete | Missing | Apply one change safely to every matching install, with preflight and accurate partial-failure reporting. |
| Cover, Background, Icon/Banner, Screenshots tabs | Complete | Partial | Implement all workflows, slot selection, preview invalidation, and save behavior. |
| Online artwork providers | Complete | Partial | Match provider coverage, redirect validation, response limits, cancellation, and fallback behavior. |
| Original Xbox metadata | Complete | Missing | Implement MobCat Title ID lookup, synopsis workbook validation/cache, exact-title matching, and metadata merge. |
| Metadata preview and batch apply | Complete | Partial | Match C# preview semantics, batch behavior, conflict detection, and backup guarantees. |
| SQLite table browsing and editing | Complete | Partial | Match data-type preservation, row targeting, optimistic concurrency, and explicit unsupported-schema handling. |
| Database backup and recovery | Complete | Partial | Verify consistent backups including committed WAL content and safe restore/recovery behavior. |
| Persistent application settings | Complete | Partial | Persist preferences safely and protect credentials using platform-appropriate secure storage. |
| Unsaved-change protection | Complete | Partial | Cover asset, database, and application close/navigation transitions. |
| Error reporting and cancellation | Complete | Partial | Match actionable errors, bounded retries, cancellation propagation, and no false-success UI. |
| Automated core tests | Complete | Complete | Maintain regression coverage for every implemented parity item on all supported CI platforms. |
| Desktop UI automation | Complete | Missing | Add automated UI interaction tests for critical Rust workflows. |
| Release packaging and upgrade safety | Complete | Not verified | Define Rust package identity, versioning, release workflow, and prevent legacy C# release publishing from the Rust branch. |

## Release readiness gate

Do not promote Rust to the production release path until:

1. Every required user-facing workflow is marked Complete or has an explicitly approved product decision.
2. Core tests pass on every supported platform.
3. Desktop UI automation covers the critical workflows.
4. Asset and database regression fixtures pass against known-good C# behavior.
5. Release packaging and update behavior are verified.
6. The project owner explicitly approves the production transition.

The C# application remains the supported release while this checklist is incomplete.
