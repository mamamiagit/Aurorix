# Aurora Asset Tool · Rust

This is the parallel Rust implementation. The C# application remains the established Windows version and is not replaced by this project.

## Current scope

- Workspace with a reusable `aurora-core` library and an egui desktop application.
- Big-endian Aurora asset header parsing.
- Preservation of all 2048 header bytes and opaque 64-byte slot records.
- Validation of image-data ranges.
- Encoded-image replacement while updating affected offsets and header counts.
- Desktop file opening and slot inspection.

Image decoding/encoding, BC3 parity, screenshot operations, online providers, and database editing are not yet implemented. This branch is experimental and must not be used to overwrite a working GameData folder.

## Build

Install a current stable Rust toolchain, then run:

```sh
cd rust
cargo fmt --check
cargo test --workspace
cargo check --workspace
cargo build --release -p aurora-app
```
