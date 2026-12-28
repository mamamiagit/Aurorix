# Artwork Network and Provider Pipeline Review

**Review branch:** `ui/artwork-pipeline-review`  
**Review baseline:** `f7dd38e1be59802f14ebdff462b5f32d31d5a8be`  
**Scope:** XboxUnity cover search, Internet Archive fallback, provider HTTP behavior, Online Assets UI, cancellation, diagnostics, and regression coverage.

## 1. Provider reliability, duplicate work, waits, timeouts, and fallbacks

The production HTTP clients share a pooled `SocketsHttpHandler` policy. Automatic redirects are disabled and validated by each provider client. Requests are bounded to eight concurrent operations per provider client, use an eight-second connection timeout, recycle pooled connections, preserve system proxy settings, and enforce response-size limits while reading bodies.

Transient GET/HEAD failures receive one retry. Retry-After is honored up to the configured 30-second ceiling. Longer Retry-After values are not shortened into an early retry. Credential-bearing IGDB POST requests are not retried. A provider request slot is now released during retry backoff and reacquired before the next attempt, so a provider whose requests all receive transient failures cannot occupy every slot while doing no work. The regression test `RetryBackoffDoesNotOccupyProviderConcurrencySlots` verifies that an unrelated request can complete while eight other requests are backing off.

The XboxUnity path probes the first large cover before returning results, allowing the main preview to reuse the cached response. The Internet Archive fallback validates directory entries, limits probes to four concurrent requests, stops after the first verified image, and has a 20-second total fallback budget. The historical 60-second timeout and serial archive-probe regression is documented in `ARTWORK-PROVIDERS.md`; the current XboxUnity timeout is 15 seconds.

**Findings fixed in this review:**
- Repeated CoverID entries from XboxUnity metadata could create duplicate sidebar entries and repeated image requests. The parser now keeps the first valid occurrence of each cover ID. A unit test covers duplicate metadata.
- The selected thumbnail could be started by `ShowSlide`, then skipped by the subsequent viewport scan because it was already marked as started. The search workflow did not hold a task reference and could finish before that thumbnail had actually displayed. The UI now tracks each thumbnail's task and awaits an existing in-flight task when it is visible.
- Navigating between covers could leave an obsolete large-preview download running. The active preview is now cancelled when another slide is selected.

## 2. End-to-end artwork workflow

The Search Covers click creates an operation ID and records `GetArtCoversClicked`. The operation then records initialization, provider requests, response-body reads, cover-list receipt, image decoding, preview display, thumbnail display/failure, and final completion. The completion event is written after the main preview and visible thumbnails requested by the initial search have completed or failed.

The previous task-tracking gap meant a thumbnail started from the selected-slide path could be excluded from the awaited viewport tasks. This is corrected by retaining the task per thumbnail. The UI regression test now requires at least one visible thumbnail display event to exist in the click-to-completion record, and the retry test asserts the exact expected request count: two provider attempts followed by one UI-level retry after navigation.

Lazy loading remains intentional. Only thumbnails intersecting the sidebar viewport are requested initially. Scrolling or selecting a slide starts additional visible thumbnails.

## 3. Cancellation, concurrency, and stale UI results

The UI already uses a search-generation counter and checks both generation and selected index before applying a downloaded preview. That prevents a late response from replacing a newer selection.

The review found that changing the selected Title ID incremented the generation but did not cancel the active cover-search token. That prevented stale UI updates but allowed obsolete provider work to continue. `ResetOnlineAssetsForGameChange` now cancels the active search token as well as invalidating its generation.

Slide navigation now cancels the previous preview request. Preview cancellation is linked to both the caller's search token and the active sidebar/search lifetime. Sidebar requests continue to use a four-request UI throttle, and cancelled searches do not re-arm failed thumbnail work. Existing provider semaphore tests verify the separate eight-request provider ceiling.

## 4. Diagnostics and timing evidence

The operation log is written to:

`%LOCALAPPDATA%\AuroraAssetTool\Logs\artwork-network.log`

Each record carries an operation ID, Title ID, UTC timestamp, and elapsed milliseconds. Provider summaries include request/response counts, transport and HTTP failures, retries, timeouts/cancellations, queue waits, response-header timing, body-download timing, response bytes, and cache activity. The log also records image processing and UI display events. Endpoint query strings and URL user information are removed. Response bodies, request headers, credentials, and tokens are not written.

Use the matching `GetArtCoversClicked` and `ArtworkOperationCompleted` records to measure the full click-to-completion duration. The Windows UI test exports `get-art-covers-ui-performance.json` as a CI artifact, without requiring video or UI recordings.

**Measurement limitation:** provider response timing includes DNS lookup and connection establishment when a new connection is required. The current application-level HTTP instrumentation cannot separate DNS and TLS handshake durations. CI fixture timings are synthetic and must not be presented as live-provider or user-PC performance. A before/after real-world comparison still requires fresh logs from the same Windows PC and network.

## 5. Additional cache and title-list resilience checks

The review also found that XboxUnity's in-memory artwork cache retained a mutable byte array and returned that same array to callers. A caller that modified its downloaded bytes could silently corrupt later cache hits. Cache entries now retain a private copy, and cache hits return a fresh copy. The regression test `XboxUnityCoverCache_CallerMutationDoesNotCorruptCachedImageBytes` mutates the first result and verifies that a subsequent cache hit still returns the original image without issuing another request.

The game-title database refresh is verified against independent upstream failures. A failed Original Xbox list refresh must not discard a previously imported valid list while a successful Xbox 360 refresh is applied. Caller cancellation must propagate and preserve both cached indexes. These cases are covered by `Failed_refresh_preserves_the_last_valid_list_for_that_console` and `Refresh_propagates_caller_cancellation_without_replacing_cached_lists`.

## 6. Regression coverage and verification

Relevant automated coverage includes:
- Provider transient status and connection retry behavior.
- Permanent 404 handling, Retry-After handling, and long Retry-After behavior.
- Provider concurrency limits, caller cancellation, and releasing slots during retry backoff.
- XboxUnity response parsing, cover limits, redirect validation, HTML rejection, archive fallback, and initial-preview cache reuse.
- Online Assets UI search, slideshow navigation, lazy thumbnail loading, transient thumbnail retry, click-to-display timing, and artwork saving.
- Exact duplicate-cover metadata handling added by this review.
- Cache byte-array isolation and independent game-list refresh fallback/cancellation.

**CI verification completed successfully** on source commit `7b0ff596d92d04e6256fb8fe99998826a7e0b68f`:
- Build workflow run `52218752729`: build, 283 unit tests, dependency audit, single-file publish, Windows UI automation, live XboxUnity cover smoke test, Internet Archive fallback, Original Xbox metadata, and multi-provider smoke tests all passed.
- Windows UI automation: 33 passed, 0 failed.
- CodeQL run `52218752815`: successful.
- No release was created and no changes were merged to `main`.

### Recorded performance evidence

The click-to-display UI test uses a local fixture server, not the public providers. On the Windows CI runner it measured **118.7 ms** from the Search Covers click to operation completion, with five XboxUnity fixture requests, three displayed thumbnails, one cache hit, and no retries or errors. This verifies the measurement path and awaited UI completion. It is not a real-network performance estimate.

The live integration diagnostics from the same CI run recorded:
- XboxUnity cover smoke: **2.14 s**, seven request attempts, no transport or HTTP failures.
- Internet Archive fallback smoke: **6.47 s**, eleven request attempts, one retry. The test deliberately makes the primary XboxUnity path unavailable.
- Multi-provider artwork smoke: **9.88 s**, 80 request attempts, zero transport failures, and nine HTTP status failures from provider responses for unavailable assets.

These live timings come from one GitHub-hosted runner and will vary with provider and runner network conditions. They must not be compared directly with the local fixture timing or treated as measurements from the user's PC.

## Review outcome

The concrete correctness issues found in thumbnail task tracking, stale preview cancellation, selected-game cancellation, and duplicate provider metadata have been fixed on this review branch. Provider retry-slot starvation was fixed and covered on the validation branch used as the review baseline. Code, unit tests, UI tests, live provider smoke tests, and CodeQL are now verified. The only remaining performance evidence is a same-PC run using a fresh `%LOCALAPPDATA%\AuroraAssetTool\Logs\artwork-network.log` from the user's Windows environment.
