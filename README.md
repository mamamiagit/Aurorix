# Aurorix

[![Latest release](https://img.shields.io/github/v/release/mamamiagit/Aurorix?display_name=tag&sort=date)](https://github.com/mamamiagit/Aurorix/releases/latest)
[![Build](https://github.com/mamamiagit/Aurorix/actions/workflows/build.yml/badge.svg?branch=main)](https://github.com/mamamiagit/Aurorix/actions/workflows/build.yml)
[![License](https://img.shields.io/github/license/mamamiagit/Aurorix)](LICENSE)

**A Windows desktop tool for managing artwork and metadata in the Aurora dashboard on modded Xbox 360 consoles.**

Aurorix works with the `GameData` folder and `content.db`. It can replace local artwork, find artwork from online sources, check for missing assets, and review metadata changes before writing them to the database.

> [!WARNING]
> This is beta software. Back up your Aurora `GameData` folder and `content.db` before using batch operations or editing assets. Metadata updates create a database backup before writing, but you should still keep your own copy.

[**Download the latest release**](https://github.com/mamamiagit/Aurorix/releases/latest) · [Changelog](CHANGELOG.md) · [MIT License](LICENSE) · [Report a bug](https://github.com/mamamiagit/Aurorix/issues)

## Quick start

1. Download `Aurorix-win-x64.exe` from [Releases](https://github.com/mamamiagit/Aurorix/releases/latest).
2. Run the executable. The Windows x64 release is self-contained, so you do not need to install .NET or extract supporting files.
3. Select your Aurora `GameData` folder. You can browse to it or use **Auto-detect (USB)** when the drive is connected.

> [!TIP]
> The usual USB path is `\Apps\Aurora\Data\GameData`. The tool can scan connected drives for this layout.

## Features

### Artwork editing

- Browse and replace Boxart/Cover, Background, Icon, Banner, and Screenshot assets.
- Drag and drop PNG, JPG, BMP, WebP, or GIF images onto the matching preview.
- Changes are written directly to the relevant `.asset` file. There is no separate Save button.
- The first time an existing `.asset` file is replaced, the original is kept beside it as `<name>.asset.original.bak`. To restore it, rename it back to `<name>.asset`.
- Cover art can be resized to 900 × 600 automatically.
- Imported and downloaded images are checked before full bitmap decoding. Aurorix rejects images over 8,192 pixels on either side, over 32 million total pixels, or over 128 MiB encoded. Online artwork responses are separately limited to 32 MiB.
- BC3/DXT5 compression can be enabled or disabled. The encoder is implemented in the project and does not require a native codec.

### Online artwork

- **XboxUnity:** search and download cover art and provide an Xbox 360 Icon fallback.
- **x360db:** retrieve Xbox 360 backgrounds, icons, banners, and Title ID-linked in-game screenshot galleries.
- **MobCat Original Xbox archive:** retrieve available Original Xbox icons, backgrounds, and in-game screenshots by exact Title ID.
- **Download All Artwork:** retrieve the selected game's Icon, Banner, and Background in one operation. Valid local slots are skipped, and successful downloads are retained when another slot fails.
- Browse cover results before choosing which one to save.
- Download artwork for all detected games and check which assets are missing.
- Cover downloads handle XboxUnity redirects and display artwork in the main interface and game sidebar.

### Game browser

Scan the selected `GameData` folder and resolve Title IDs using imported or downloaded Original Xbox and Xbox 360 game lists first. A bundled offline catalog supplies fallback names and platform groups when the imported/downloaded lists do not contain an ID. The bundled catalog is embedded in the executable, so common game names remain available without an internet connection. Game names are sorted alphabetically, and their Title IDs remain visible.

### Database editor

Open Aurora's `content.db`, browse its tables, and edit individual cells. The editor writes only the rows and cells you changed.

### Metadata updates

- Look up Original Xbox titles using MobCat's Title ID database and the XBMC4Gamers synopsis workbook.
- Use x360db as a supplemental source for missing metadata.
- Apply metadata to the selected game or run a batch lookup across the database.
- Review proposed changes before applying them.
- Batch metadata updates let you choose which fields to update using individual checkboxes.
- Create a uniquely named SQLite backup of `content.db` before metadata changes are written.

**Rating fields:** x360db's average user rating can populate Aurora's `LiveRating` field. The current provider does not supply a rating count, so `LiveRaters` is preserved. The tool does not write to `GenreFlag`, whose Aurora bit encoding has not been verified.

## Settings, themes, and diagnostics

The **Settings → Preferences...** window groups preferences into General, Appearance, Theme, Artwork, GameData & Database, Online Services, and Advanced sections.

- Choose Light or Dark appearance independently from the accent color. Select a preset accent or choose a custom color; the accent is used for control edges, outlines, and icons rather than changing selection-surface colors.
- Configure automatic 900 × 600 cover resizing and BC3/DXT5 compression for saved artwork.
- Import or export preferences as JSON, restore defaults, and optionally remember the main window size, position, and last selected tab.
- Review existing `content.db` backups, create a backup on demand, restore a selected backup, and apply a retention limit. Restoring creates a safety backup first; automatic pre-write backups remain enabled.
- Open the settings and diagnostics log folders, or export a diagnostics ZIP containing available logs and basic app/runtime information.

Preferences are stored per Windows user in `%AppData%\Aurorix\settings.json`. Settings import is previewed in the dialog; changes are applied only when you select **OK**. Select **Cancel** to discard dialog changes.
## Supported Windows versions

Aurorix is a 64-bit Windows desktop application targeting .NET 10. The application is intended for Windows 11 x64. The exact 1.0.0 executable still requires owner smoke testing before the project can claim a verified Windows baseline.

| Windows edition | .NET 10 compatibility | Aurorix 1.0.0 status |
|---|---|---|
| Windows 11 x64 | Listed by Microsoft as supported | Intended target. Final executable verification is pending. |
| Windows 10 Enterprise/LTSC x64 | Only specific Enterprise/LTSC releases are listed by Microsoft | Not yet verified with the release candidate. Support must be limited to editions that remain in Microsoft's servicing lifecycle. |
| Windows 10 Home/Pro 22H2 | Not listed as a supported .NET 10 baseline. Standard servicing ended October 14, 2025. | Not an officially supported 1.0.0 baseline. |

Windows 10 LTSC releases have different servicing dates. Windows 10 LTSC 2019 (1809) remains in extended support until January 9, 2029. Windows 10 Enterprise LTSC 2021 (21H2) reaches the end of updates on January 12, 2027. Windows 10 LTSB 2016 (1607) reached the end of updates on October 13, 2026. Check Microsoft's [.NET on Windows support table](https://learn.microsoft.com/dotnet/core/install/windows) and [Windows client lifecycle table](https://learn.microsoft.com/en-us/windows/release-health/supported-versions-windows-client) before treating an edition as supported.

## Requirements

| Use | Requirement |
|---|---|
| Run the Windows x64 release | 64-bit Windows version listed above. No separate .NET installation is required for the self-contained executable. |
| Build from source | Windows and .NET 10 SDK |


Internet access is needed for online artwork and metadata lookups. Local asset editing and database editing do not require the online providers.

## Build from source

Clone the repository, then run these commands from its root:

```powershell
dotnet restore Aurorix/Aurorix.csproj
dotnet build Aurorix/Aurorix.csproj -c Release
dotnet build Aurorix.IntegrationTests/Aurorix.IntegrationTests.csproj -c Release
dotnet test tests/Aurorix.Tests/Aurorix.Tests.csproj -c Release
```

The project targets .NET 10 WinForms. GitHub Actions runs the test suite and builds the Windows x64 single-file release executable.

## Online Providers and Credentials

See [Artwork Providers](docs/ARTWORK-PROVIDERS.md) for screenshot-source selection, Xbox 360 and Original Xbox coverage, matching rules, response limits, and image-licensing limitations.

| Provider | Used for | Credentials |
|---|---|---|
| [XboxUnity](https://phoenix.xboxunity.net/) | Cover art, icons, and title lookups | None required |
| [x360db](https://xenia-manager.github.io/x360db/) | Backgrounds, banners, icons, and supplemental metadata | None required |
| [MobCat Original Xbox archive](https://github.com/MobCat/MobCats-original-xbox-game-list) | Original Xbox icons, backgrounds, screenshots, and game-name metadata | None required |

> [!NOTE]
> XboxUnity can experience intermittent downtime. If a lookup fails, try again later. A failed online request does not necessarily mean the local asset or database is damaged.

## Offline game-name lists

Aurorix can identify game names without Wi-Fi using imported, downloaded, or bundled offline game lists. From **File**, select **Import Offline Game Lists...** and choose `gamelist_xbox360.csv` and `gamelist_xbox.csv`. Both files are optional, and the importer detects the console generation from each file's column headers. The bundled fallback catalogs are sourced from x360db and MobCat, described below.

When internet access is available, Aurorix downloads the latest copies in the background and stores them under `%LocalAppData%\Aurorix\GameLists`. The last valid copies are retained if an update fails. **File → Update Offline Game Lists** refreshes them manually. Imported and downloaded lists take priority over the bundled fallback. These lists resolve names only. Artwork, screenshots, and online metadata still require their respective providers.

Aurorix also includes bundled fallback catalogs sourced from [x360db](https://github.com/xenia-manager/x360db) for Xbox 360 and [MobCat's Original Xbox game list](https://github.com/MobCat/MobCats-original-xbox-game-list). x360db describes itself as an open-source archive and MobCat describes its list as intended for use in Xbox projects. No separate license file was found in either repository during review. Aurorix credits both sources; the catalogs remain tab-delimited embedded resources. This attribution does not assign a license or claim ownership of third-party material. See `THIRD-PARTY-NOTICES.md` and `Aurorix/Resources/SOURCES.md` for provenance and the current sourcing decision.

## Original Xbox metadata sources

The Original Xbox metadata lookup uses two datasets:

- [MobCat's Original Xbox Title ID database](https://www.mobcat.zip/XboxIDs/) resolves Title IDs to game names and publisher information. Aurorix downloads it from the MobCat XboxIDs service at runtime and validates it as SQLite before caching. The upstream repository README describes its game list as downloadable and intended for use in Xbox projects; no separate standard license file was found during review. Aurorix credits the project as a source for the bundled offline game-name list. The runtime SQLite database is a separate service dataset and is downloaded and cached independently. If the MobCat XboxIDs endpoint is unavailable or returns invalid content, Aurorix tries the same database published in MobCat's own official GitHub repository. A previously validated cached database is retained if both sources fail. The runtime SQLite database is not bundled.
- [XBMC4Gamers Synopsis Information](https://github.com/jazzycian/XBMC4Gamers-Synopsis-Information) provides descriptions, developers, release dates, and genre information.

The MobCat XboxIDs service is a separate runtime metadata source from the bundled MobCat game-name list. Aurorix downloads the service database for lookup and caches a validated copy; it does not embed that SQLite database as part of the offline CSV catalog. The workbook is matched by normalized game title rather than Title ID. If no matching synopsis entry is found, the tool can still identify the game from MobCat, but unavailable descriptive fields are left unchanged. Regional workbook entries are combined so a partial row does not hide fields available in another region.

Source data is downloaded when needed and cached locally for seven days under:

```
%LocalAppData%\Aurorix\MetadataCache
```

## Troubleshooting

**The tool cannot find my GameData folder.**  
Use **Browse** to select the folder manually. For a USB drive, check that it contains the expected Aurora folder structure and that Windows has mounted it.

**An online search returns no results.**  
Check the message shown by the relevant Online Assets action. Provider-specific DNS, TLS, HTTP, and timeout errors identify which source failed. Confirm that the selected game has the correct Title ID. Aurorix starts without a network connection; cached game names and local editing remain available offline, while online artwork and metadata lookups require their providers.

**Screenshots are unavailable.**  
Aurorix retrieves screenshots only from the selected console's Title ID archive: Xbox 360 games use x360db's Marketplace gallery, and Original Xbox games use MobCat's screenshot archive. A title may have no archived in-game images; Aurorix reports an empty result rather than claiming images were loaded.

**A metadata field was not filled.**  
The providers do not have complete records for every title. The tool does not replace a field with an empty value. Original Xbox synopsis matching also depends on finding a normalized title match in the workbook.

**The database editor reports an error.**  
Close other applications that may be using `content.db`, confirm the USB drive is connected, and make a separate copy of the database before trying again.

## Testing

The repository has separate unit, Windows UI automation, and live integration test projects.

Run the unit tests with:

```powershell
dotnet test tests/Aurorix.Tests/Aurorix.Tests.csproj -c Release
```

Run the Windows UI automation suite on Windows with:

```powershell
dotnet test tests/Aurorix.UiTests/Aurorix.UiTests.csproj -c Release
```

The UI suite launches the published Windows executable with isolated fixture data and local provider fixtures. It covers startup/navigation, artwork workflows, metadata preview and selected-field batch updates, screenshot provider fallback and partial failures, database edit/save/discard navigation, and recovery when the selected GameData path becomes unavailable. GitHub Actions publishes the self-contained executable first and runs the UI tests against that exact output. The hosted UI runner is configured for 1920 × 1080. This automated environment does not replace owner verification on Windows 10 and Windows 11 at the intended display resolutions and scaling settings.

The integration smoke-test project also builds in GitHub Actions. You can run it manually with `dotnet run --project Aurorix.IntegrationTests/Aurorix.IntegrationTests.csproj`. It contacts live Original Xbox metadata and artwork sources, so it requires internet access. Live-provider results are time-specific and are reported separately from deterministic tests.

## Project documentation

- [Changelog](CHANGELOG.md)
- [1.0.0 draft release notes](docs/RELEASE_NOTES_1.0.0.md)
- [Developer notes](docs/DEVELOPER_NOTES.md): asset format details, implementation notes, provider behavior, and known limitations.
- [Rust feature parity checklist](docs/RUST_FEATURE_PARITY.md): tracked C# versus Rust implementation status, required verification, and the release-readiness gate.
- [Aurora asset format reference](https://github.com/jrobiche/xbox360-aurora-developer-documentation)

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) for branch, pull-request, issue-claiming, testing, and release-approval rules. Bug reports and feature requests can be submitted through [GitHub Issues](https://github.com/mamamiagit/Aurorix/issues). Include your Windows version, the app version, relevant Title IDs, and the steps needed to reproduce the issue. Do not upload personal credentials or an unredacted database containing private information.
