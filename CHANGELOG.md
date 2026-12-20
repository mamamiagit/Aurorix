# Changelog

Versions read X.Y.Z: X = big revision, Y = smaller features/bug fixes, Z = tiny tweaks.

## 7.5.0
- First release published from this GitHub repository.
- Fixed wrong colors in image compression where two very different colors meet (sharp edges of
  logos/text could lose one of the colors).

## 7.4.0
- Fixed "SQLite Error 10: disk I/O error" when loading content.db after removing and re-inserting
  the USB drive (the app was reusing a stale connection to the old drive).

## 7.3.0
- Fixed the Database tab's "Save Changes" failing with "Column 'Id' does not belong to table ..."
  Saving now also writes only the cells you edited, not the whole row.

## 7.2.1 and earlier
- History predates this repo. See `docs/DEVELOPER_NOTES.md` for the feature rundown and the
  hardware-confirmed texture fixes.
