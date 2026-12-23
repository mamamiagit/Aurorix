# Changelog

Aurora Asset Studio is in **beta**. Versions read X.Y.Z: X stays at 0 until the first stable
release (1.0.0), Y = features and bug fixes, Z = tiny tweaks.

## Unreleased

- Added an Original Xbox metadata provider using MobCat's Title ID database and the XBMC4Gamers
  worldwide synopsis workbook. The Online Assets tab can preview and apply available metadata
  to existing Aurora content.db entries without overwriting fields with blank source values.

## 0.6.0
- Fixed artwork from one game ending up in another: on the Icon/Banner and Screenshots tabs the
  app now re-reads the file for the currently selected game before every replace.
- A half-written or damaged `.asset` file (for example after pulling the USB drive mid-save) no
  longer blocks you. It opens as empty, the app says so, and replacing an image repairs it.
  Screenshots that were already saved completely are kept.
- Saving now writes to a temporary file first and swaps it in, so an interrupted save can no
  longer leave a broken `.asset` behind. A leftover `.tmp` file is harmless and is cleaned up on
  the next save.
- Images wider or taller than 8,192 pixels are refused with a clear message instead of being
  saved at the wrong size.

## 0.5.0 (first release published from this GitHub repository)
- Fixed wrong colors in image compression where two very different colors meet (sharp edges of
  logos/text could lose one of the colors).

## 0.4.0
- Fixed "SQLite Error 10: disk I/O error" when loading content.db after removing and re-inserting
  the USB drive (the app was reusing a stale connection to the old drive).

## 0.3.0
- Fixed the Database tab's "Save Changes" failing with "Column 'Id' does not belong to table ..."
  Saving now also writes only the cells you edited, not the whole row.

## Before 0.3.0
- Releases up to this point were numbered 7.x. They were renumbered to the 0.x beta scheme at
  0.6.0: old 7.3.0 = 0.3.0, 7.4.0 = 0.4.0, 7.5.0 = 0.5.0, 7.6.0 = 0.6.0. An experimental
  visual redesign that was numbered 8.0.0 was never released. See `docs/DEVELOPER_NOTES.md` for
  the feature rundown and the hardware-confirmed texture fixes.
