# BC3 Xbox 360 hardware validation

**Status: hardware validation pending**

This plan is the sign-off gate for Rust-generated BC3 artwork. Unit tests, decoded-image comparisons, and emulator results are supporting evidence only. They do not count as physical Xbox 360 validation.

## Current status

- Rust BC3 encoder regression tests: automated coverage added in `rust/crates/aurora-core/src/texture/bc3_encode/mod.rs`.
- C# comparison: reviewed `AuroraAssetTool/AssetFormat/Bc3Codec.cs`, `AssetFile.cs`, `AssetEnums.cs`, and the C# BC3 test suite.
- Physical Xbox 360 run: **not performed**.
- Hardware evidence: **not recorded**.
- Project-owner approval of the implementation differences below: **pending**.

Last-recorded target setup: Xbox 360 Slim Trinity, dashboard 2.0.17559.0, Aurora 0.7b r1655. Verify and record the actual versions before each run.

## C# production behavior and Rust differences requiring approval

| Area | C# production implementation on `main` | Rust implementation | Sign-off needed |
|---|---|---|---|
| Block encoder | `Bc3Codec.Encode` uses principal-axis endpoint selection and nearest-palette assignment. | `bc3_encode` ports the observed DirectXTex/D3DX BC3 path, including block-local error diffusion and the original floating-point operation order. | Yes. Encoded bytes and decoded colors are not guaranteed to match C#. |
| Partial 4x4 blocks | `PadToBlockSize` repeats the final source row and column. | `block_texels` uses the DLL-derived `PARTIAL_BLOCK_SOURCE = [0, 0, 0, 1]` mapping. | Yes. Edge texels can differ for dimensions not divisible by four. |
| Decode alpha | `Bc3Codec.Decode` decodes the BC3 color and alpha palettes without dividing RGB by alpha. | The Rust header path identifies format 0x14 as linear DXT4 and applies the DLL-observed divide-by-alpha decode behavior. | Yes. Semi-transparent previews can differ. |
| Surface layout | C# accepts an optional `strideTexels` override and pads to that stride. | Rust derives row pitch and padded rows from the Xbox texture header, zero-fills padding, and applies the GPU 8-in-16 byte order. | Yes. Rust follows the header/DLL layout rather than exposing the same override. |
| Format | C# writes `TextureFormat.Bc3 = 0x14`. | Rust writes the linear DXT4 fetch format used by the observed DLL path. | Verify on hardware that the console displays the Rust output as expected. |

These are known differences, not claims of byte-for-byte parity. Do not remove or silently waive them. The project owner must explicitly accept or reject them after reviewing the physical results.

## Hardware test matrix

Use the same source PNGs and the same disposable test title for C# and Rust. For every row, create one BC3-compressed asset and one uncompressed RGBA8 asset.

| Asset slot | BC3 / format 0x14 | RGBA8 / format 0x06 | Evidence |
|---|---|---|---|
| Cover / Boxart | Pending | Pending | |
| Background | Pending | Pending | |
| Icon | Pending | Pending | |
| Banner | Pending | Pending | |
| Screenshot 1 | Pending | Pending | |
| Screenshot 20 | Pending | Pending | |

For screenshot slots, also verify the slot mapping at both ends of the range. If the app supports all 20 screenshot slots in the test asset, record the remaining slots as well.

Use these source patterns across the matrix:

1. Opaque solid color to check RGB565 endpoint precision.
2. Alpha gradient from transparent to opaque to check alpha endpoints and interpolation.
3. Correlated green/blue gradient to exercise color endpoint selection.
4. Odd dimensions such as 5x5 and dimensions just below/above a 4-pixel boundary to exercise partial blocks.
5. A representative full-size image for each asset slot.

## Procedure

1. Record the Rust commit SHA, C# commit SHA, console model, dashboard version, Aurora version, title ID, and storage device.
2. Copy the source asset and source PNGs into a disposable test title. Keep the original title and source files untouched.
3. Import each source image with compression enabled in the C# app. Save a separate C# output copy.
4. Repeat with the same image and slot in the Rust app. Save a separate Rust output copy.
5. Repeat both applications with compression disabled to produce RGBA8 controls.
6. Record SHA-256 hashes for each source PNG and each resulting asset file. Record texture dimensions, format field, pitch, encoded surface length, and whether padding bytes are zero.
7. Transfer the test title to the physical Xbox 360. Launch Aurora and inspect every tested slot.
8. Check for missing or black textures, corrupted blocks, color shifts, alpha halos, incorrect edge texels, slot swaps, and crashes. Restart Aurora and inspect the assets again.
9. Capture a photo or screenshot of the actual console output for each failure and representative pass. Emulator screenshots do not satisfy this step.
10. Preserve the C# and Rust output files and the test title until the owner has reviewed the evidence.

## Evidence record

Add one row per asset slot and format. Do not mark a row passed based only on a successful build or software decode.

| Slot | Format | Source PNG SHA-256 | C# asset SHA-256 | Rust asset SHA-256 | Physical result | Evidence reference |
|---|---|---|---|---|---|---|
| Cover / Boxart | BC3 | Pending | Pending | Pending | Not run | |
| Cover / Boxart | RGBA8 | Pending | Pending | Pending | Not run | |
| Background | BC3 | Pending | Pending | Pending | Not run | |
| Background | RGBA8 | Pending | Pending | Pending | Not run | |
| Icon | BC3 | Pending | Pending | Pending | Not run | |
| Icon | RGBA8 | Pending | Pending | Pending | Not run | |
| Banner | BC3 | Pending | Pending | Pending | Not run | |
| Banner | RGBA8 | Pending | Pending | Pending | Not run | |
| Screenshot 1 and 20 | BC3 | Pending | Pending | Pending | Not run | |
| Screenshot 1 and 20 | RGBA8 | Pending | Pending | Pending | Not run | |

## Pass criteria

- All tested slots load on the physical Xbox 360 without corruption or crashes.
- BC3 and RGBA8 variants both display.
- Alpha gradients show no unexpected halos, opaque blocks, or missing transparent areas.
- Odd-sized images have correct edges and no shearing or row-pitch artifacts.
- The C# and Rust outputs are compared visually and through decoded-image metrics. Byte-identical output is not expected until the owner approves a common encoder requirement.
- Every result has hashes and physical evidence attached.

## Owner sign-off

- Physical test completed by: Pending
- Test date: Pending
- Console/dashboard/Aurora versions verified: Pending
- Known C# vs Rust differences accepted: Pending
- Owner approval comment or review reference: Pending

Do not close issue #187 until the hardware evidence is attached and the project owner explicitly approves the documented differences.
