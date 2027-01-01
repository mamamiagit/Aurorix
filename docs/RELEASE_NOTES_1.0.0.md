# Aurorix 1.0.0 release notes (draft)

> **Status:** Draft for the release candidate. Aurorix 1.0.0 has not been published. The project version remains 0.9.5 until the owner approves the final release.

Aurorix is a Windows desktop application for managing artwork and metadata in the Aurora dashboard on modded Xbox 360 consoles. It works with Aurora's `GameData` folder and `content.db`.

## Highlights

- Browse and replace Boxart/Cover, Background, Icon, Banner, and Screenshot assets.
- Find Xbox 360 artwork through XboxUnity and x360db, with Original Xbox artwork from the MobCat archive and verified LaunchBox fallbacks for supported image types.
- Retrieve and validate screenshots from the selected console's Title ID archive, retaining valid images when individual downloads fail.
- Download artwork for all supported slots in one operation and review metadata changes before applying them.
- Browse and edit individual `content.db` cells, with backups created before metadata writes.
- Customize Light/Dark appearance and accent colors; import/export preferences; manage database backups; and export diagnostics logs from the Settings window.
- Run as a self-contained Windows x64 executable without installing a separate .NET runtime.

## Requirements and setup

1. Download the Windows x64 executable from the GitHub Releases page after the 1.0.0 release is published.
2. Run `Aurorix-win-x64.exe` on a supported 64-bit Windows installation.
3. Select the Aurora `GameData` folder from the app. The usual USB location is `Apps/Aurora/Data/GameData`.
4. Connect to the internet for online artwork and metadata lookups. Screenshot retrieval does not require third-party credentials.

The app targets .NET 10. Windows 11 x64 is the intended target. The exact release candidate must pass owner verification before a verified Windows support statement is made. Windows 10 Home/Pro 22H2 is not listed as a supported .NET 10 baseline. Specific Enterprise/LTSC editions have separate .NET and Microsoft servicing requirements. See the README for the current compatibility caveats.

## Data safety

Aurorix reads and writes files under the selected Aurora `GameData` folder and can read and edit `content.db`. Asset changes are saved to the relevant `.asset` file. Metadata writes create a SQLite backup before changes are applied. The database editor writes only edited cells. Use copies of important GameData and database files for testing, and keep an independent backup before batch operations.

## Online providers and limitations

Online artwork and metadata lookups require internet access. Screenshot coverage varies by title and depends on the selected console's archive; provider services can be unavailable. Missing or invalid provider data is reported rather than treated as a successful download. IGDB and its Twitch credential requirement are not part of the current 1.0.0 candidate. When an older settings file contains IGDB credential fields, Aurorix removes those obsolete keys while preserving supported preferences. Image rights remain with their respective rights holders. See [Artwork Providers](ARTWORK-PROVIDERS.md) for source selection, response limits, and known coverage gaps.

## Verification and release files

The release package is expected to include the self-contained executable, its SHA-256 checksum, the MIT license, and third-party notices. The final published artifact name, size, checksum, CI run, and manual Windows verification must be added here after the release candidate is approved and published. No checksum is included in this draft because the final 1.0.0 artifact has not been produced.

## Links

- [README and installation guide](../README.md)
- [Changelog](../CHANGELOG.md)
- [Artwork provider documentation](ARTWORK-PROVIDERS.md)
- [MIT license](../LICENSE)
- [Third-party notices](../THIRD-PARTY-NOTICES.md)
