# Artwork networking hardening CI validation

This branch is a CI-only mirror of draft PR #229 at commit `c919c64aaf571df810606d9dec7892a48db05699`. It exists to trigger the repository's Windows build, unit-test, UI-automation, and live-provider validation workflows. It is not a release branch and must not be merged.

The implementation being validated remains in draft PR #229 (`release/1.0.0-hardening`). See [Artwork providers](ARTWORK-PROVIDERS.md) for the documented network connection, retry, fallback, cache, cancellation, and diagnostics policies.

End-to-end timing comparisons against previous builds require same-machine, same-network captures. The application writes structured operation logs to `%LOCALAPPDATA%/AuroraAssetTool/Logs/artwork-network.log`.