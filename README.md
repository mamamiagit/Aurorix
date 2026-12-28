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
> The usual USB path is `\\Apps\\Aurora\\Data\\GameData`. The tool can scan connected drives for this layout.

## Updating or removing Aurorix

Aurorix is distributed as a self-contained, portable Windows executable. It does not install a Windows service or require a separate runtime.

To update, close Aurorix and replace the old executable with the new release executable. Keep the existing settings and cache folders in place. Your selected GameData folder and `content.db` are stored separately and are not moved or replaced by an application update.

To remove Aurorix, close the app and delete its executable. If you also want to remove local preferences and caches, delete these folders:

- `%AppData%\\AuroraAssetTool` for preferences and the protected IGDB secret.
- `%LocalAppData%\\AuroraAssetTool` for metadata caches and network logs.
- `%LocalAppData%\\Aurorix` for offline game-name lists.

Removing these folders is optional. **Do not delete your Aurora `GameData` folder or `content.db` when uninstalling Aurorix.** They are your console's data, not application files.

## Features

### Artwork editing

- Browse and replace Boxart/Cover, Background, Icon, Banner, and Screenshot assets.
- Drag and drop PNG, JPG, BMP, WebP, or GIF images onto the matching preview.
- Changes are written directly to the relevant `.asset` file. There is no separate Save button.
- Cover art can be resized to 900 × 600 automatically.
- Imported and downloaded images are checked before full bitmap decoding. Aurorix rejects images over 8,192 pixels on either side, over 32 million total pixels, or over 128 MiB encoded. Online artwork responses are separately limited to 32 MiB.
- BC3/DXT5 compression can be enabled or disabled. The encoder is implemented in the project and does not require a native codec.

### Online artwork

- **XboxUnity:** search and download cover art and provide an Xbox 360 Icon fallback.
- **x360db:** retrieve Xbox 360 backgrounds, icons, banners, and Title ID-linked in-game screenshot galleries.
- **MobCat Original Xbox archive:** retrieve available Original Xbox icons, backgrounds, and in-game screenshots by exact Title ID.
- **IGDB:** fallback screenshot source for Xbox 360 and Original Xbox. Requires a Twitch developer Client ID and Client Secret configured in Settings.
- **Download All Artwork:** retrieve the selected game's Icon, Banner, and Background in one operation. Valid local slots are skipped, and successful downloads are retained when another slot fails.
- Browse cover results before choosing which one to save.
- Download artwork for all detected games and check which assets are missing.
- Cover downloads handle XboxUnity redirects and display artwork in the main interface and game sidebar.

### Game browser

Scan the selected `GameData` folder and resolve Title IDs to recognizable Xbox 360 and Original Xbox game names. Aurorix checks its local ISO2GOD game-list cache first, then uses online metadata providers for IDs not in the cache. Game names are sorted alphabetically, and their Title IDs remain visible. Once imported or downloaded, the lists work without Wi-Fi.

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
| Retrieve IGDB screenshots | Twitch developer Client ID and Client Secret |


Internet access is needed for online artwork and metadata lookups. Local asset editing and database editing do not require the online providers.

## Build from source

Clone the repository, then run these commands from its root:

```powershell
dotnet restore AuroraAssetTool/AuroraAssetTool.csproj
dotnet build AuroraAssetTool/AuroraAssetTool.csproj -c Release
dotnet build Aurorix.IntegrationTests/Aurorix.IntegrationTests.csproj -c Release
dotnet test tests/Aurorix.Tests/Aurorix.Tests.csproj -c Release
```

The project targets .NET 10 WinForms. GitHub Actions runs the test suite and builds the Windows x64 single-file release executable.

## Online providers and credentials

See [Artwork Providers](docs/ARTWORK-PROVIDERS.md) for screenshot-source selection, Xbox 360 and Original Xbox coverage, authentication, matching rules, and image-licensing limitations.

| Provider | Used for | Setup |
|---|---|---|
| [XboxUnity](https://phoenix.xboxunity.net/) | Cover art, icons, and title lookups | No account required |
| [x360db](https://xenia-manager.github.io/x360db/) | Backgrounds, banners, icons, and supplemental metadata | No account required |
| [IGDB](https://www.igdb.com/) | Screenshots | Twitch developer Client ID and Client Secret |

IGDB credentials are entered under **Settings** and stored locally in:

```
%AppData%\\AuroraAssetTool\\settings.json
```

Other preferences, including dark mode and image-processing options, are stored in the same settings file. The IGDB Client Secret is protected with Windows DPAPI for the current Windows user. It is not stored as plaintext. The Client ID is stored as a normal setting. The protected secret is tied to the Windows user profile that saved it, so re-enter it after moving the settings file to another Windows account or installation. Credentials and settings are not committed to this repository.

> [!NOTE]
> XboxUnity can experience intermittent downtime. If a lookup fails, try again later. A failed online request does not necessarily mean the local asset or database is damaged.

## Offline game-name lists

Aurorix can identify game names without Wi-Fi using the same CSV game lists used by the modified ISO2GOD project. From **File**, select **Import Offline Game Lists...** and choose `gamelist_xbox360.csv` and `gamelist_xbox.csv`. Both files are optional, and the importer detects the console generation from each file's column headers. Excel can open these CSV files.

When internet access is available, Aurorix downloads the latest copies in the background and stores them under `%LocalAppData%\\Aurorix\\GameLists`. The last valid copies are retained if an update fails. **File → Update Offline Game Lists** refreshes them manually. These lists resolve names only. Artwork, screenshots, and online metadata still require their respective providers.

Aurorix downloads the upstream files at runtime rather than bundling their contents because the source repositories do not publish an explicit redistribution license. Sources: [ISO2GOD gamelist repository](https://github.com/r4dius/Iso2God), [Xbox 360 game-list source](https://github.com/IronRingX/xbox360-gamelist).

## Original Xbox metadata sources

The Original Xbox metadata lookup uses two datasets:

- [MobCat's Original Xbox Title ID database](https://www.mobcat.zip/XboxIDs/) resolves Title IDs to game names and publisher information. Aurorix downloads it from the MobCat XboxIDs service at runtime and validates it as SQLite before caching. The upstream repository README says its data is intended to be downloaded and used in Xbox projects, but the repository has no standard license file. Aurorix attributes the source and does not bundle or mirror the database. If the provider returns invalid or unavailable data, lookup reports the failure rather than silently switching to an unaudited source.
- [XBMC4Gamers Synopsis Information](https://github.com/jazzycian/XBMC4Gamers-Synopsis-Information) provides descriptions, developers, release dates, and genre information.

The workbook is matched by normalized game title rather than Title ID. If no matching synopsis entry is found, the tool can still identify the game from MobCat, but unavailable descriptive fields are left unchanged. Regional workbook entries are combined so a partial row does not hide fields available in another region.

Source data is downloaded when needed and cached locally for seven days under:

```
%LocalAppData%\\AuroraAssetTool\\MetadataCache
```

## Troubleshooting

**The tool cannot find my GameData folder.**  
Use **Browse** to select the folder manually. For a USB drive, check that it contains the expected Aurora folder structure and that Windows has mounted it.

**An online search returns no results.**  
Check the metadata-provider results shown on Aurorix's startup screen. A service-specific DNS, TLS, HTTP, or timeout error is more useful than a generic internet warning. Confirm that the selected game has the correct Title ID. Cached game names remain available offline, but online artwork and metadata do not.

**Screenshots are unavailable.**  
Aurorix checks the selected console's Title ID archive first. Xbox 360 games use x360db's Marketplace gallery, and Original Xbox games use MobCat's screenshot archive. IGDB is a fallback and requires a valid Twitch developer Client ID and Client Secret under Settings. A provider can legitimately have no in-game images for a title. Aurorix will report this instead of claiming that empty results were loaded.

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

Bug reports and feature requests can be submitted through [GitHub Issues](https://github.com/mamamiagit/Aurorix/issues). Include your Windows version, the app version, relevant Title IDs, and the steps needed to reproduce the issue. Do not upload personal credentials or an unredacted database containing private information.
