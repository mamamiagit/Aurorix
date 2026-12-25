# Aurora Asset Tool · Rust

This is the parallel Rust implementation. The C# application remains the established Windows version and is not replaced by this project.

## Implemented in this branch

- Rust workspace with an egui desktop application and reusable asset core.
- Aurora .asset parsing and writing with opaque header and slot-header preservation.
- Upstream Aurora texture header construction and BC3 encode/decode implementation.
- Uncompressed ARGB texture encode/decode.
- Xbox 360 GPU endian handling, padded surface layout, and texture pitch handling.
- Asset-slot image previews, image import, and BC3 replacement.
- PNG, JPEG, BMP, GIF, and WebP image import.
- Screenshot slot compaction and reordering.
- SQLite table browsing, paged data display, direct cell editing, and row-targeted updates.
- Targeted ContentItems/DvdCache metadata preview and update by hexadecimal Title ID.
- SQLite backup before metadata updates and direct cell edits.
- x360db game metadata and artwork lookup.
- XboxUnity title lookup and icon download.
- IGDB Xbox 360 screenshot search and download using Twitch application credentials.
- Database navigation protects unsaved edits, with explicit discard/reload and save-before-transition behavior.
- Table saves compare the original row snapshot before writing, so external edits are not silently overwritten.
- Metadata previews include every matching row in both ContentItems and DvdCache.
- Online artwork downloads use fixed asset slots and are discarded if the target asset, Title ID, or IGDB game name changes.
- IGDB screenshot results are limited to one exact Xbox 360 game-name match.
- Cross-platform CI configuration for Windows, Linux, and macOS.

## Artwork image safety limits

Imported and downloaded artwork is validated before full bitmap decoding. The Rust image loader rejects encoded images over 128 MiB, dimensions above 8,192 pixels on either side, and images above 32 million total pixels. Online artwork responses are separately limited to 32 MiB. The same decoder is used for x360db, XboxUnity, and IGDB artwork before the image can be applied to an asset slot.

## Asset image-data safety limit

Both the C# and Rust asset readers enforce a shared 512 MiB maximum for the complete encoded image-data section. The declared length is checked before payload allocation or reading, and replacement/write operations reject data that would exceed the same limit. Truncated files below the limit retain the existing recovery behavior in the C# reader, while the Rust reader reports truncated image data.

## Feature parity tracking

See [`docs/RUST_FEATURE_PARITY.md`](../docs/RUST_FEATURE_PARITY.md) for the tracked C# versus Rust feature matrix and the release-readiness gate.

## Current limitations

- The database editor does not yet provide schema changes, row insertion, or row deletion.
- The online providers depend on third-party services and may be unavailable.
- Original Xbox metadata lookup (MobCat and the synopsis workbook) exists in the core library but is not yet connected to the UI or the `content.db` merge workflow.
- Full UI parity with the C# version, including all artwork tabs, batch downloads, folder scanning, and every provider workflow, is not complete.
- CI compiles and tests the Rust core on Windows, Linux, and macOS, but there is not yet automated desktop UI interaction coverage for the egui application.
- `Cargo.lock` is committed at `rust/Cargo.lock`, and Rust CI uses `--locked` so all platforms build against the same resolved dependency versions.

Do not use this beta build to overwrite a working GameData folder. Keep backups of original asset files and content.db.

## Build

Install the stable Rust toolchain, then run:

```sh
cd rust
cargo fmt --all -- --check
cargo test --workspace
cargo clippy --workspace --all-targets
cargo build --release -p aurora-app
```
