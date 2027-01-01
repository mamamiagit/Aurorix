# Online provider health checks

The `Provider health` GitHub Actions workflow runs weekly (Monday at 09:17 UTC) and can also be started manually from the Actions tab with **Run workflow**.

It restores and builds the existing integration-test project, then checks four independent paths:

- XboxUnity cover search and image download.
- The forced Internet Archive fallback path.
- Original Xbox metadata retrieval and a temporary `content.db` preview/write/read-back.
- Xbox 360 and Original Xbox artwork providers.

Each provider check has its own named step and is allowed to finish even if a different provider fails. The final summary lists each outcome and fails this health workflow if any provider check failed. This makes upstream outages visible without coupling the result to the normal application build or executable artifact.

These are live network checks, not deterministic unit tests. A failure can indicate a provider outage, rate limit, changed upstream response, or a regression; inspect the named step log before treating it as an application defect. The normal build and unit/UI test workflows remain the release-artifact checks.