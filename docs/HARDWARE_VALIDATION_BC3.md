# BC3 hardware validation (issue #28)

**Status: Passed on physical Xbox 360 hardware.**

## Test environment

- Console: Xbox 360 Slim Trinity.
- Dashboard: 2.0.17559.0.
- Aurora: 0.7b r1655.
- Aurorix: Build #879, commit `a54674a3b2397a1525fa61f89b18de77e55ec996`.
- Validation date: 2026-12-25.
- Use BC3 Compression: enabled.
- Auto-Resize Cover Art: disabled.

## Results

All six supplied hardware-test images were imported through Aurorix and viewed on the console in Aurora. All six passed.

| File | Result | Notes |
|---|---|---|
| `1-cover-gradients.png` | Pass | Displayed correctly. |
| `2-cover-edges.png` | Pass | Displayed correctly. |
| `3-cover-text.png` | Pass | Displayed correctly. |
| `4-cover-transparency.png` | Pass | Displayed correctly, transparency intact. |
| `5-background.png` | Pass | Displayed correctly. |
| `6-icon.png` | Pass | Displayed correctly. |

No color shifts, visible compression artifacts, transparency defects, or load failures were observed during this validation.

## Scope and limitations

This validation confirms the six supplied test images from the C# production build on the hardware and software configuration listed above. It does not validate Rust-generated BC3 output or claim exhaustive testing of every possible image size, texture descriptor, or Aurora installation.

The six PNG files used for this validation are not committed in the repository; the filenames above document the prior local test set. Keep local copies if repeating the BC3 test. For the separate A8R8G8B8 test, use an image with distinct red and blue regions and transparent areas.

## Related issue

Issue [#28](https://github.com/mamamiagit/Aurorix/issues/28) is complete.

## Separate uncompressed-artwork verification

This document covers BC3-compressed output only. It does not verify the uncompressed A8R8G8B8 channel order, endian mode, or swizzle.

Uncompressed output remains a separate physical-console gate under [issue #234](https://github.com/mamamiagit/Aurorix/issues/234) and [PR #257](https://github.com/mamamiagit/Aurorix/pull/257). Do not treat the BC3 pass above as evidence for the uncompressed path. The required console check uses BC3 disabled and an image with clearly distinct red and blue regions plus transparency; verify the colors and alpha in Aurora on the Xbox 360.
