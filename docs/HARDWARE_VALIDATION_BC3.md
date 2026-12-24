# BC3 hardware check (issue #28)

Needs a real Xbox 360 running Aurora. CI and desktop decoders cannot close this.

## Get the right build

Do **not** use the v0.9.0 release: it has the older BC3 encoder. Use `Aurorix-win-x64-release` from a
successful [Build run on `main`](https://github.com/mamamiagit/Aurorix/actions/workflows/build.yml?query=branch%3Amain)
(commit `70cfd20` or later).

## Steps

1. Back up your Aurora `GameData` folder.
2. In Aurorix, open **Settings**: turn **Use BC3 Compression** on and **Auto-Resize Cover Art** off.
3. Pick four games you can spare and drag `1-cover-gradients.png`, `2-cover-edges.png`, `3-cover-text.png`, and `4-cover-transparency.png` from `tools/bc3-hardware-kit/images/` onto their covers.
4. On another game, drag `5-background.png` from that folder onto Background and `6-icon.png` onto Icon.
5. Put the drive back in the console and view each game in Aurora.
6. Compare with the same file name in `tools/bc3-hardware-kit/expected/`. That is what a correct decode looks like.
   Photograph anything different.
7. If something looks wrong, turn BC3 compression off, import that image again and recheck.
   Wrong both ways points away from the BC3 encoder (the uncompressed path has its own possible faults).

## What is normal

- A cover wraps the whole case, so the red and blue corners are on the back and green and white on the front.
- Small off-colour dots where three colours meet, and slight banding in gradients. BC3 stores two
  colours per 4x4 block, and the `expected/` images show the same.

## What is a failure

Diagonal shearing or streaks, swapped corner colours (R/G/B/W), solid blocks or noise, lost transparency,
or an image that does not load.

## Results

Console model:  
Aurora version:  
Aurorix commit:  
Date:  

| File | Pass / fail | Notes |
|---|---|---|
| 1-cover-gradients | | |
| 2-cover-edges | | |
| 3-cover-text | | |
| 4-cover-transparency | | |
| 5-background | | |
| 6-icon | | |

## Already checked without hardware

At commit `70cfd20`, the encoder's output for all six images was decoded by both Aurorix and Pillow's
DXT5 decoder, with zero pixel difference. Average loss against the source was close to Pillow's own DXT5
encoder. This says nothing about the Xbox 360 texture header, byte swapping or pitch.

Images are in `tools/bc3-hardware-kit/images/`. Recreate them with `python tools/bc3-hardware-kit/make_images.py`.
