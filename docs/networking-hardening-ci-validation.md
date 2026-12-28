# Artwork networking hardening CI validation

This branch mirrors draft PR #229 at commit `59dcc91a4bce4f244c1cfd24899b0cc6ed6a3e41` so the latest networking implementation is compiled and tested by the repository's Windows workflow. This branch is validation-only. The implementation remains in draft PR #229 and must not be merged from this branch.

The application writes structured provider timing logs to `%LOCALAPPDATA%/AuroraAssetTool/Logs/artwork-network.log`.