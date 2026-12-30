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
| MobCat XboxIDs and synopsis workbook | SQLite database and XLSX workbook: 64 MiB each. | Uses the MobCat XboxIDs website first, then MobCat's own official GitHub repository if the website is unavailable or returns invalid content. A last-known-good valid cache is retained when both sources fail. | The database maps Title IDs to names. The separate workbook supplies descriptive fields and may not contain every title. |
| MobCat Original Xbox artwork archive | Artwork and screenshot images: 32 MiB each. | Missing files return no asset. Redirects are rejected rather than followed. LaunchBox may fill supported Banner, Icon, or Background slots. | No general Banner collection is published. Some games have no Background or screenshot files. |
| LaunchBox Games Database | Search/game pages: 4 MiB. Images: 32 MiB each. | Used for Original Xbox Banner assets and as an Icon/Background fallback when MobCat files are missing. | Public website HTML is not a documented API. Results must match the Xbox platform and exact normalized title. |
| XboxUnity | Cover metadata and archive directory responses: 4 MiB. Images: 32 MiB each. | XboxUnity is primary. The Internet Archive XboxUnity dump is used when XboxUnity metadata or its image CDN cannot provide a usable cover. | The archive is a historical dump. It may not contain newer uploads or every cover variant. |
| IGDB | Token responses: 64 KiB. Search JSON: 4 MiB. Images: 32 MiB each. | Supplements a short primary screenshot gallery when fewer than 20 verified images are available. | Requires Twitch credentials. Results must match the selected platform and an exact title or provider-backed alias. |

All size limits are enforced while reading response bodies, not after buffering them in memory. Redirects are manually checked against provider-specific HTTPS host rules. Normal TLS certificate validation remains enabled.

### Historical performance regression

The Git history identifies a concrete slowdown in the XboxUnity cover path. Before commit [9c6fbe6](https://github.com/mamamiagit/Aurorix/commit/9c6fbe6519f0efccde47ced3233967b1a28fed86) on December 25, 2026, XboxUnity's default request timeout was 15 seconds and the cover-list path did not validate a cover image by walking an archive fallback. That change raised the default timeout to 60 seconds and added Internet Archive fallback probing. The fallback examined archive variants serially, with up to 100 candidates, so a broken or slow archive image could delay the first usable result behind earlier failures. Its directory parser also expected relative links such as `href="11234/"`, while the live Archive.org listing uses absolute links such as `https://archive.org/download/.../4D5307E6/11234/`. That mismatch could make a healthy archive directory look empty. The same operation also checked the first cover image before the UI loaded its main preview and sidebar images.

The rest of the artwork pipeline added more avoidable waits: Original Xbox LaunchBox title aliases were requested serially, Xbox 360 and Original Xbox title-index lookups were sequential, and Download All Artwork ran its independent asset slots sequentially. When an x360db artwork file was missing, each slot could request the same title metadata again before using its Marketplace URL. These paths did not share a common connection-pooling policy.

The current implementation restores the 15-second XboxUnity timeout, accepts only absolute or relative child-directory links that remain under the exact trusted Archive.org Title ID path, bounds archive probing to four concurrent requests and a 20-second fallback budget, returns as soon as the first valid archive image is verified, resolves platform indexes and independent artwork slots concurrently, reuses the resolved x360db metadata, and pools provider connections. The source history confirms the behavior changes, but it does not contain reliable end-to-end timing captures from the same PC and network. Quantitative before/after performance remains unverified until equivalent operations are measured on the same machine and connection using the operation logs described below.

### Connection management, timeout, cancellation, and retry behavior

The production provider clients use a shared `SocketsHttpHandler` policy. Connections are reused, recycled after five minutes so DNS changes can be picked up, and retired after two idle minutes. Connection establishment has an eight-second timeout and no more than eight connections are opened per provider host. A separate per-client semaphore caps active requests at eight, so HTTP/2 stream multiplexing cannot bypass the request concurrency limit. Gzip, Deflate, and Brotli responses are decompressed automatically. System proxy settings are retained for external providers. Loopback test endpoints bypass proxies. Automatic redirects remain disabled so each provider client can validate redirect hosts and schemes itself. Standard TLS certificate validation remains enabled.

The current per-request timeout defaults are 15 seconds for XboxUnity cover metadata and images, x360db, IGDB, and MobCat artwork, 20 seconds for LaunchBox artwork, and 45 seconds for the MobCat metadata service. The XboxUnity timeout is back to the 15-second value used before the December 25, 2026 change that raised it to 60 seconds. The MobCat metadata client retains its existing stale-cache refresh and retry policy without adding a second nested retry layer.

Idempotent GET and HEAD requests may be retried once for transient connection failures and HTTP 408, 425, 429, 500, 502, 503, or 504 responses. Exponential backoff includes random jitter. `Retry-After` is honored when the provider's requested delay is no longer than 30 seconds. Longer requested delays are not shortened or ignored by an immediate retry. Aurorix proceeds to an independent configured fallback instead. Credential-bearing IGDB POST requests are never retried.

The screenshot batch passes cancellation tokens through x360db metadata lookup and Xbox Marketplace gallery downloads, and through IGDB token acquisition, title search, and image downloads. Original Xbox metadata and artwork downloads also propagate cancellation. XboxUnity cover search, the selected preview, and every sidebar thumbnail now share the operation token. Starting another search, changing the selected Title ID, or closing the form cancels outstanding requests. A caller cancellation does not trigger another fallback request.

### Artwork network diagnostics

Each Search Covers operation (the UI action previously referred to as Get Art Covers) and Download All Artwork operation writes a structured JSON Lines record to:

`%LOCALAPPDATA%\AuroraAssetTool\Logs\artwork-network.log`

The log includes UTC timestamps and elapsed milliseconds for operation initialization, each provider request and response, status failures, response-body reads, image decoding, cache hits and misses, asset writes, preview display, retry triggers with the actual backoff delay and Retry-After value when supplied, cancellations, and final totals. Concurrent operation logs are serialized before append so overlapping searches and bulk downloads do not lose their records. The completion record includes a per-provider summary with request/response counts, transport and HTTP failures, retries, cancellation/timeouts, average request-queue wait, average response-header time, average body-download time, cache hits/misses, and byte totals. Requests routed through a shared client retain their actual provider identity, so Xbox Marketplace artwork, the Internet Archive fallback, and the IGDB image CDN are not counted as x360db, XboxUnity API, or IGDB API responses. Each request event includes its provider, sanitized endpoint, HTTP status when present, response size when reported, elapsed time, and failure details. URL query strings and user information are removed, and response bodies, request headers, credentials, and tokens are not logged. The log rotates to `artwork-network.log.1` at approximately 5 MiB.

The recorded provider response duration includes DNS lookup and connection establishment when a new connection is needed. The current implementation does not separately expose DNS and TLS handshake phases through the application-level HTTP API. A request served from an existing pooled connection has no new DNS/connect phase to measure.

XboxUnity cover metadata is cached per Title ID for two minutes (empty results for 15 seconds) with one in-flight lookup per client. Downloaded XboxUnity images use a size-bounded 16 MiB/64-entry memory cache. LaunchBox's resolved artwork map is cached for the lifetime of its client. MobCat metadata files use the existing seven-day validated disk cache and retain a stale valid copy if a refresh fails. Archive cover image probing is limited to four concurrent probes and a 20-second total fallback budget. The cover browser displays the selected large preview before starting its sidebar thumbnail downloads, allowing the shared image cache to avoid a duplicate request for the same selected cover.

Use the `GetArtCoversClicked` and `ArtworkOperationCompleted` entries sharing an `operationId` to calculate the full WinForms cover-search duration. `GetArtCoversClicked` is emitted only by the real Search Covers button handler. Automated provider smoke tests emit `ArtworkProviderOperationStarted` instead and must not be interpreted as a physical click or UI-display measurement. The WinForms completion event is recorded after the cover list, selected large preview, and requested sidebar thumbnails have either been displayed or explicitly failed. A failed preview is reflected in the operation outcome rather than reported as a successful search.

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

Aurorix downloads the Title ID database from the MobCat XboxIDs service first. If that endpoint is unavailable or returns invalid content such as an HTML challenge page with HTTP 200, Aurorix falls back to the same database published in MobCat's own official `MobCats-original-xbox-game-list` GitHub repository. This is the upstream author's repository, not a third-party mirror. Both sources are subject to the 64 MiB download cap, SQLite header/schema checks, and `PRAGMA quick_check` validation before the database is cached. The fallback is attempted only after a primary-source failure, and caller cancellation is always propagated. A last-known-good validated cache is retained if both sources fail. The database is downloaded at runtime and is not bundled with Aurorix.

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
- MobCat's repository does not include a standard license file. Its README states that the database is made available to be downloaded and used in Xbox projects. Aurorix retrieves the database at runtime from MobCat's own website and, when needed, the author's official GitHub repository. It attributes the source and does not bundle or redistribute the database. That README statement is not a formal open-source license. Obtain direct clarification from the maintainer before any future bundling or redistribution.
- IGDB API access is subject to the [Twitch Developer Services Agreement](https://www.twitch.tv/p/en/legal/developer-agreement/), IGDB's terms, and the rights attached to each image.
- XboxUnity cover images remain subject to their respective owners' rights.

Aurorix fetches artwork at runtime and does not bundle third-party game artwork in the application package. Users are responsible for using downloaded images in accordance with the provider's terms and applicable rights. No provider image is represented as public domain or as licensed under Aurorix's MIT source-code licence.
