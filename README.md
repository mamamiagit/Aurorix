# Aurora Asset Studio

> **Beta software.** Version numbers stay below 1.0.0 until the project is declared stable. Back up
> your `GameData` folder and `content.db` before big operations such as batch downloads.

A Windows (C# / .NET 8 WinForms) asset manager for the [Aurora](https://phoenix.xboxunity.net/)
dashboard on modded Xbox 360s. It started as a cover-art swapper and grew into a full tool for
reading, replacing and fetching the `.asset` files in Aurora's `GameData` folder.

## Features

- **Tabs:** Boxart/Cover, Background, Icon/Banner, Screenshots, Online Assets, Database
- Drag-and-drop images (PNG, JPG, BMP, WebP, GIF). Replacing saves straight to the `.asset` file.
- Auto-resize covers to 900x600 and BC3 (DXT5) compression, both toggleable. The BC3 codec is
  hand-written, with no native dependency.
- Game browser: scans `GameData` and resolves Title IDs to names via XboxUnity.
- Online sources: XboxUnity (covers, icons), x360db (backgrounds, banners, icons, metadata),
  IGDB (screenshots; needs a free Twitch developer Client ID/Secret entered under Settings).
- Batch artwork download and missing-artwork detection.
- `content.db` table editor and metadata writer.
- Auto-detect the Aurora `GameData` folder on a connected USB drive.
- Splash screen with connectivity check; full dark mode.

## Build

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) on Windows.

```
dotnet restore AuroraAssetTool/AuroraAssetTool.csproj
dotnet build AuroraAssetTool/AuroraAssetTool.csproj -c Release
```

Every push to `main` is built by GitHub Actions and the Windows build is attached to the run as an
artifact. To publish a release, open the **Actions** tab, choose **Build → Run workflow** and enter
a version such as `0.6.0`. GitHub creates the `v0.6.0` tag and a Release with the zip attached.
Pushing a `v*` tag does the same.
Running the app needs the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0).

## Original Xbox metadata

The Online Assets tab includes **Apply OG Xbox Metadata to content.db**. It uses MobCat's
Original Xbox Title ID SQLite database to resolve the eight-character Title ID to its English
game name, then joins that name to the XBMC4Gamers worldwide synopsis workbook for available
description, publisher, developer, release date, and genre data. The app previews proposed
changes before writing and reuses the existing targeted content.db updater. Source files are
downloaded on first use and cached for seven days under
`%LocalAppData%\\AuroraAssetTool\\MetadataCache`.

The synopsis workbook is title-based rather than Title-ID-based, so this integration accepts
exact normalized title-name matches only. If a game has no exact workbook match, its Title ID
and title can still be resolved, but missing descriptive fields are left unchanged.

Sources:
- [MobCat's Original Xbox Title ID Database](https://github.com/MobCat/MobCats-original-xbox-game-list)
- [XBMC4Gamers Synopsis Information](https://github.com/jazzycian/XBMC4Gamers-Synopsis-Information)

## Settings and credentials

Preferences (dark mode, resize/compression toggles) and your IGDB credentials are stored in
`%AppData%\AuroraAssetTool\settings.json`. That's outside this repo, so nothing sensitive is
committed.

## More

- [`docs/DEVELOPER_NOTES.md`](docs/DEVELOPER_NOTES.md): file format notes (big-endian header, GPU
  texture descriptor), per-feature details and known limitations.
- [`CHANGELOG.md`](CHANGELOG.md)

File format reference: Aurora 0.7b.2 assets developer documentation
([jrobiche/xbox360-aurora-developer-documentation](https://github.com/jrobiche/xbox360-aurora-developer-documentation)).
