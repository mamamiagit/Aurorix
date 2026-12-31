# Third-party notices

Aurorix uses FluentIcons.WinForms 2.1.348-preview and its transitive FluentIcons.Common 2.1.348 package to render Microsoft Fluent UI System Icons in the WinForms interface. The wrapper and upstream icon set are MIT-licensed and their license texts are included below. The GitHub toolbar mark is a separate CC0 icon.

## Offline game-name catalogs

Aurorix bundles tab-delimited Original Xbox and Xbox 360 game-name catalogs as offline fallback data.

- Xbox 360 data source: [x360db](https://github.com/xenia-manager/x360db)
- Original Xbox data source: [MobCat's Original Xbox game ID list](https://github.com/MobCat/MobCats-original-xbox-game-list)
- Source details: `AuroraAssetTool/Resources/SOURCES.md`

The x360db project describes itself as an open-source archive and publishes data and usage documentation for other projects. MobCat describes its Original Xbox list as downloadable and intended for use in Xbox projects. No separate license file was found in either repository during review.

Aurorix credits and uses both projects as sources for its bundled tab-delimited offline game-name catalogs. This attribution does not assign a license or claim ownership of underlying third-party material. The catalogs remain included under the project's current sourcing decision; if either maintainer objects, Aurorix will review the request and remove or replace the affected dataset as appropriate. See `AuroraAssetTool/Resources/SOURCES.md` and issue #262 for provenance and follow-up.

## GitHub toolbar mark

The monochrome GitHub mark used by the repository-link toolbar action is sourced from the GitHub icon path in Simple Icons.

Source: https://github.com/simple-icons/simple-icons/blob/develop/icons/github.svg
License: CC0 1.0 Universal

The mark is used only as a link to the Aurorix repository. GitHub's name, logos, and related marks remain trademarks of GitHub, Inc. Aurorix is not affiliated with or endorsed by GitHub.

## FluentIcons.WinForms and Microsoft Fluent UI System Icons

Aurorix uses `FluentIcons.WinForms` 2.1.348-preview and its transitive `FluentIcons.Common` 2.1.348 package to render Fluent UI System Icons.

- Wrapper source: https://github.com/davidxuang/FluentIcons
- Wrapper license: MIT, copyright (c) 2022 davidxuang. Full text: `licenses/FluentIcons-LICENSE.txt`.
- Upstream icon source: https://github.com/microsoft/fluentui-system-icons
- Upstream license: MIT, copyright (c) 2020 Microsoft Corporation. Full text: `licenses/FluentUI-System-Icons-LICENSE.txt`.

The WinForms package remains a prerelease dependency. The NuGet version index checked for this audit listed only prerelease WinForms versions, with 2.1.348-preview as the latest listed version. The package is pinned and covered by the CI dependency audit.

## SkiaSharp

Aurorix uses SkiaSharp 4.159.0 for image processing and rasterization in its asset workflows. The resolved runtime dependencies include SkiaSharp.NativeAssets.Win32 4.159.0 and SkiaSharp.NativeAssets.macOS 4.159.0. Only the Windows native assets are shipped in the Windows build.

Source: https://github.com/dotnet/SkiaSharp/tree/v4.159.0
License: MIT

## Microsoft.Data.Sqlite

Aurorix uses Microsoft.Data.Sqlite 11.0.1 and Microsoft.Data.Sqlite.Core 11.0.1 as its SQLite data provider.

Source: https://github.com/dotnet/efcore
License: MIT


## SkiaSharp and native graphics dependencies

Aurorix uses SkiaSharp 4.159.0 under the MIT License. The release package includes the complete SkiaSharp MIT license and the version-matched upstream third-party software notice supplied by the SkiaSharp project. The upstream notice covers third-party components incorporated into SkiaSharp and HarfBuzzSharp.

- `licenses/SkiaSharp-LICENSE.txt`
- `licenses/SkiaSharp-THIRD-PARTY-NOTICES.txt`

Source: https://github.com/dotnet/SkiaSharp/tree/v4.159.0

## SQLitePCLRaw and SQLite

The resolved dependency inventory includes SQLitePCLRaw.bundle_e_sqlite3, SQLitePCLRaw.config.e_sqlite3, SQLitePCLRaw.core, and SQLitePCLRaw.provider.e_sqlite3, all at version 3.0.5. SQLitePCLRaw is distributed under Apache License 2.0. The full license is included at `licenses/SQLitePCLRaw-LICENSE.TXT`.

Source: https://github.com/ericsink/SQLitePCL.raw

The native SQLite engine bundled through the e_sqlite3 provider is public-domain software. See https://sqlite.org/copyright.html.

The complete notice files above are shipped with the Windows executable in the release artifact. The project root `LICENSE` file, containing the Aurorix MIT license, is also included alongside the executable.

Additional license texts are included in the `licenses` directory and copied into the Windows release artifact:
- `licenses/FluentIcons-LICENSE.txt` (MIT, FluentIcons wrapper)
- `licenses/FluentUI-System-Icons-LICENSE.txt` (MIT, Microsoft Fluent UI System Icons)
- `licenses/SkiaSharp-LICENSE.txt` (MIT)
- `licenses/SkiaSharp-THIRD-PARTY-NOTICES.txt` (version-matched native and bundled dependency notices for SkiaSharp 4.159.0)
- `licenses/SQLitePCLRaw-LICENSE.TXT` (Apache License 2.0)
- `licenses/SQLite-PUBLIC-DOMAIN-NOTICE.txt` (SQLite public-domain dedication)

## Additional release-bundled notices

The single-file Windows release artifact also includes these complete upstream license texts:

- `licenses/Microsoft-Data-Sqlite-LICENSE.txt`: Microsoft.Data.Sqlite and SQLite provider components, MIT, copyright .NET Foundation and contributors. Source: https://github.com/dotnet/efcore
- `licenses/Microsoft-NET10-Runtime-LICENSE.txt`: .NET runtime license, MIT, copyright .NET Foundation and contributors. Source version: .NET runtime 10.0.16. Source: https://github.com/dotnet/runtime/tree/v10.0.16
- `licenses/Microsoft-NET10-Runtime-THIRD-PARTY-NOTICES.txt`: third-party notices corresponding to .NET runtime 10.0.16.

The app's direct and transitive runtime dependencies are listed in the CI artifact `Aurorix-nuget-dependency-audit`. Test-only dependencies are inventoried there as well but are not bundled into the user-facing executable.


## Resolved runtime package inventory

The 1.0.0 candidate's CI package inventory resolves these application dependencies:

| Package | Resolved version | License notice |
|---|---:|---|
| FluentIcons.WinForms | 2.1.348-preview | `licenses/FluentIcons-LICENSE.txt` and `licenses/FluentUI-System-Icons-LICENSE.txt` |
| FluentIcons.Common | 2.1.348 | Same FluentIcons wrapper MIT license |
| Microsoft.Data.Sqlite | 11.0.1 | `licenses/Microsoft-Data-Sqlite-LICENSE.txt` |
| Microsoft.Data.Sqlite.Core | 11.0.1 | Same Microsoft.Data.Sqlite MIT license |
| SkiaSharp | 4.159.0 | `licenses/SkiaSharp-LICENSE.txt` and SkiaSharp third-party notices |
| SkiaSharp.NativeAssets.Win32 | 4.159.0 | `licenses/SkiaSharp-THIRD-PARTY-NOTICES.txt` |
| SQLitePCLRaw bundle/config/core/provider | 3.0.5 | `licenses/SQLitePCLRaw-LICENSE.TXT` |
| SQLite engine | 3.53.4 | `licenses/SQLite-PUBLIC-DOMAIN-NOTICE.txt` |

The dependency report is generated in CI from the restored package graph. Recheck it whenever package versions change. The release workflow includes the complete root MIT license and every text file under `licenses/` in both the CI artifact and GitHub release.
