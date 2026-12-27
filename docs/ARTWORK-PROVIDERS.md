# Artwork providers

This document records the runtime artwork and screenshot providers used by the C# WinForms application, their platform matching rules, setup requirements, and known coverage limits.

## Provider selection

| Provider | Console/platform | Artwork used | Matching key | Authentication |
|---|---|---|---|---|
| [x360db](https://github.com/xenia-manager/x360db) | Xbox 360 | Icon, Banner, Background, screenshot gallery URLs | Exact eight-character Xbox 360 Title ID | None |
| [MobCat XboxIDs database service](https://www.mobcat.zip/XboxIDs/) and [Original Xbox artwork archive](https://github.com/MobCat/MobCats-original-xbox-game-list) | Original Xbox | Title ID/name mapping, Icon, Background, numbered in-game screenshots | Exact eight-character Original Xbox Title ID, including regional variants | None |
| [IGDB](https://api-docs.igdb.com/) | Xbox 360 and Original Xbox | Fallback in-game screenshots | Exact provider game/alternative name plus explicit IGDB platform ID | Twitch Client ID and Client Secret |
| [XboxUnity](https://phoenix.xboxunity.net/) | Xbox 360 | Cover search and Icon fallback | Exact Title ID | No account required |

Aurorix does not send Original Xbox IDs to x360db. It does not send Xbox 360 IDs to MobCat's Original Xbox artwork path. If both title indexes return a record for the same ID, the user is asked to choose the intended platform before any asset is downloaded.

## Provider limits and fallback behavior

| Provider | Data and asset limits | Fallback behavior | Known coverage limits |
|---|---|---|---|
| x360db | Metadata JSON: 4 MiB. Artwork and screenshot images: 32 MiB each. | Tries GitHub Pages first, then the raw-GitHub mirror. Marketplace gallery images are fetched only from the two approved Xbox CDN hostnames. | Only titles and gallery entries present in x360db are available. Missing gallery entries remain missing. |
| MobCat XboxIDs and synopsis workbook | SQLite database and XLSX workbook: 64 MiB each. | A last-known-good valid cache is used when refresh fails. No unlicensed repository mirror is used as a silent fallback. | The database maps Title IDs to names. The separate workbook supplies descriptive fields and may not contain every title. |
| MobCat Original Xbox artwork archive | Artwork and screenshot images: 32 MiB each. | Missing files return no asset. Redirects are rejected rather than followed. LaunchBox may fill supported Banner, Icon, or Background slots. | No general Banner collection is published. Some games have no Background or screenshot files. |
| LaunchBox Games Database | Search/game pages: 4 MiB. Images: 32 MiB each. | Used for Original Xbox Banner assets and as an Icon/Background fallback when MobCat files are missing. | Public website HTML is not a documented API. Results must match the Xbox platform and exact normalized title. |
| XboxUnity | Cover metadata and archive directory responses: 4 MiB. Images: 32 MiB each. | XboxUnity is primary. The Internet Archive XboxUnity dump is used when XboxUnity metadata or its image CDN cannot provide a usable cover. | The archive is a historical dump. It may not contain newer uploads or every cover variant. |
| IGDB | Token responses: 64 KiB. Search JSON: 4 MiB. Images: 32 MiB each. | Supplements a short primary screenshot gallery when fewer than 20 verified images are available. | Requires Twitch credentials. Results must match the selected platform and an exact title or provider-backed alias. |

All size limits are enforced while reading response bodies, not after buffering them in memory. Redirects are manually checked against provider-specific HTTPS host rules. Normal TLS certificate validation remains enabled.

### Cancellation and retry behavior

The screenshot batch passes its cancellation token into x360db metadata lookup and Xbox Marketplace gallery downloads, and into IGDB token acquisition, title search, and image downloads. Caller cancellation is propagated and does not trigger a fallback request. Transient transport failures and provider timeouts remain eligible for the bounded fallback paths.

Original Xbox metadata and artwork lookups also accept cancellation tokens and stop cache/download work when the caller cancels. XboxUnity cover search and thumbnail requests currently use bounded HTTP timeouts and discard stale results when the selected game changes, but they do not yet expose immediate caller cancellation. This is a documented limitation rather than an assertion that every provider request can be cancelled instantly.

## Xbox 360 screenshots: x360db and legacy Xbox Marketplace CDN

x360db publishes static metadata at `titles/{TitleID}/info.json`. The artwork section can contain a `gallery` array with legacy Xbox Marketplace screenshot URLs. Aurorix reads that gallery from the exact Title ID record and accepts only the documented `download.xbox.com` or `download-ssl.xbox.com` hostnames. Both are normalized to HTTPS on `download-ssl.xbox.com`, the TLS alias verified against live screenshot files. Redirects stay on HTTPS and are restricted to those same two hostnames, then normalized back to the TLS alias. Certificate validation remains enabled.

The provider was checked against these titles:

| Game | Title ID | Gallery entries observed |
|---|---|---:|
| Grand Theft Auto V | `545408A7` | 12 |
| Halo 3 | `4D5307E6` | 11 |
| Forza Motorsport 4 | `4D530910` | 8 |

Live CI smoke tests verify a sample of those gallery files by downloading and decoding actual images. Counts are source observations, not a guarantee that every image URL remains available.

Source documentation: [x360db usage](https://github.com/xenia-manager/x360db/blob/main/docs/USAGE.md).

## Original Xbox: MobCat

MobCat's Title ID database contains regional and edition rows. Aurorix resolves all distinct names associated with the exact Title ID and carries those names forward as exact aliases for IGDB fallback. It does not make a fuzzy name-only decision between console platforms.

Aurorix downloads the Title ID database from the MobCat XboxIDs service only. Responses are subject to the 64 MiB download cap, SQLite header/schema checks, and `PRAGMA quick_check` validation before they are cached. HTML pages returned with HTTP 200 are rejected as invalid data. Aurorix does not silently switch to a separate repository mirror when the service fails, because that mirror has no standard license file. Provider failure is reported to the user. The database is downloaded at runtime and is not bundled with Aurorix.

The artwork archive uses these paths:

- Icon: `icon/{first-four-Title-ID-characters}/{TitleID}.png`
- Background: `background/{first-four-Title-ID-characters}/{TitleID}.jpg`
- Screenshot: `screenshot/{first-four-Title-ID-characters}/{TitleID}/{index}.jpg`

The screenshot downloader enumerates the numbered sequence, verifies each image, skips invalid entries, and stops after two consecutive missing files.

Checked sample coverage:

| Game | Title ID | Observed assets |
|---|---|---|
| Halo: Combat Evolved | `4D530004` | Icon, Background, in-game screenshots |
| Fable | `4D53000D` | Icon, Background, in-game screenshots |
| Project Gotham Racing | `4D530003` | Icon, Background, in-game screenshots |
| Grand Theft Auto: San Andreas | `54540086` | Icon confirmed; Background and screenshot entries were not found in the checked archive |

MobCat does not publish a general Original Xbox Banner collection. Aurorix therefore uses the public LaunchBox Games Database as a secondary image source for Original Xbox artwork. It searches the game title with the **Microsoft Xbox** platform filter, then independently verifies the returned result card's platform and exact normalized title before opening its images page. The provider only accepts the native Banner image type (image type ID 6), Fanart Background (ID 4), and Icon (ID 73). It never treats a cover scan, disc scan, or embedded XBE image as a banner.

MobCat remains the primary Title ID keyed source for Icon and Background. LaunchBox is used for the Banner slot and as an Icon/Background fallback when the MobCat file is missing. The selected LaunchBox image page and final image URL are restricted to the LaunchBox site and its image CDN. HTML responses, other-platform results, title mismatches, redirects outside trusted hosts, non-image downloads, and undecodable files are rejected. Search results are cached in memory for the current application session so a multi-slot download does not repeat the same search.

Checked LaunchBox examples include Halo: Combat Evolved's native 760 x 140 Banner and 1920 x 1080 Fanart Background. Exact assets vary by game and region. The provider is a public website search and image-page integration, not a documented API, so changes to the site's HTML structure may require maintenance. LaunchBox media rights remain with their respective contributors and rights holders.

Sources: [MobCat Xbox ID API documentation](https://www.mobcat.zip/XboxIDs/documentation/?id=2), [MobCat Original Xbox game-list repository](https://github.com/MobCat/MobCats-original-xbox-game-list), [LaunchBox Games Database](https://gamesdb.launchbox-app.com/), [Halo: Combat Evolved image gallery](https://gamesdb.launchbox-app.com/games/images/3778-halo-combat-evolved).

## IGDB fallback and configuration

IGDB is a supplement, not the primary source for console screenshots. It is queried when the selected platform's primary gallery provides fewer than 20 usable images, including when the primary archive is unavailable. A primary-provider exception is recorded and does not prevent the configured IGDB fallback from running. Existing primary-provider images are retained if the optional IGDB lookup fails or returns malformed data. Caller-requested cancellation is propagated and does not trigger fallback.

The request uses the IGDB platform identifiers:

- Original Xbox: `11`
- Xbox 360: `12`

Aurorix requests the game name, alternative names, platform IDs, and screenshot image IDs/URLs/dimensions. It accepts only a matching platform and an exact normalized title or exact provider-backed alias. It does not accept a loosely similar title or a result from another platform.

To configure IGDB:

1. Create a Twitch developer application and obtain a Client ID and Client Secret.
2. In Aurorix, open **Settings** and enter both values under **IGDB API Credentials**.
3. Restart the screenshot lookup. Aurorix obtains a Twitch client-credentials token when needed and caches it in memory until expiry.

IGDB API documentation: [API reference](https://api-docs.igdb.com/).

## Sources evaluated but not selected

### Microsoft Xbox Store and legacy Marketplace

No current, generally available Microsoft consumer API for arbitrary Xbox 360 game screenshots was verified. The x360db gallery already exposes legacy Marketplace CDN URLs for supported Xbox 360 titles, so Aurorix uses those exact records rather than introducing an undocumented Store endpoint.

### xemu xdb

[xemu-project/xdb](https://github.com/xemu-project/xdb) was reviewed as an Original Xbox metadata/image archive. Its `xtimage`/media images are not a verified collection of in-game screenshots or banners. It is not currently used as a screenshot provider and is not used to fill the Original Xbox Banner slot.

## Response and cache validation

A successful HTTP status code is not proof of an image. Provider responses are checked for:

- A valid provider record and non-empty image identifier/URL.
- An allowed image host and safe HTTPS redirects where redirects are supported.
- An image content type when the server supplies one.
- Successful decoding by Aurorix's image decoder and non-zero dimensions.
- A successful save to the intended asset slot.

Invalid, empty, HTML, unavailable, or undecodable responses are not counted as successful screenshots. Existing locally cached artwork is skipped only after its slot can be decoded. If one artwork type fails, other valid downloads are retained and the final status reports the missing type.

## Licensing and redistribution

The source projects and image collections are separate things:

- x360db's repository code/data structure does not grant Aurorix a blanket right to redistribute Xbox Marketplace images.
- MobCat's repository does not provide a general image redistribution licence in the inspected files. Its extracted artwork remains associated with the original game publishers.
- MobCat's repository does not include a standard license file. Its README states that the database is made available to be downloaded and used in Xbox projects. Aurorix uses the MobCat XboxIDs website endpoint for runtime lookups, attributes the source, and does not bundle, mirror, or redistribute the database. That README statement is not a formal open-source license. Obtain direct clarification from the maintainer before any future bundling, mirroring, or other redistribution.
- IGDB API access is subject to the [Twitch Developer Services Agreement](https://www.twitch.tv/p/en/legal/developer-agreement/), IGDB's terms, and the rights attached to each image.
- XboxUnity cover images remain subject to their respective owners' rights.

Aurorix fetches artwork at runtime and does not bundle third-party game artwork in the application package. Users are responsible for using downloaded images in accordance with the provider's terms and applicable rights. No provider image is represented as public domain or as licensed under Aurorix's MIT source-code licence.
