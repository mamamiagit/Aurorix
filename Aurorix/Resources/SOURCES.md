# Game list sources

Title IDs and names compiled on 2026-12-29 from:

- x360db (Xbox 360): https://github.com/xenia-manager/x360db
- MobCat's original Xbox game ID list: https://github.com/MobCat/MobCats-original-xbox-game-list

The bundled files are the two source lists above. No license file was found in either source repository during review. Names have not been individually checked.

## Redistribution status

The source repositories, linked usage/API documentation, and project pages were reviewed on 2026-12-30:

- **x360db (Xbox 360):** The project describes itself as an open-source archive and publishes its source data, generation scripts, JSON indexes, and [usage guide](https://github.com/xenia-manager/x360db/blob/main/docs/USAGE.md), which explains how other projects can consume its data. Its README also states that content remains the property of its respective owners and that information and artwork are provided for identification and archival purposes. No separate repository license file was found during review.
- **MobCat (Original Xbox):** The README describes the list as downloadable and intended for use in Xbox projects. The [MobCat database page](https://www.mobcat.zip/XboxIDs/) notes that some fields are compiled from third-party sources, and its [API documentation](https://www.mobcat.zip/XboxIDs/documentation/?id=2) documents lookup endpoints. No separate repository license file was found during review.

Aurorix uses and credits both projects as community data sources and continues to bundle the two tab-delimited game-name lists as offline fallback resources. This records the project's current sourcing decision; it does not assign either dataset a license or claim that every underlying item is owned by the repository maintainer. See [issue #262](https://github.com/mamamiagit/Aurorix/issues/262) for the decision and follow-up: retain attribution, monitor maintainer feedback, and remove or replace an affected dataset if its maintainer objects. Underlying third-party material may have separate rights.

Both files retain their supplied `.csv` filenames and are tab-delimited, not comma-delimited. The older ISO2GOD lists are not bundled; imported or downloaded local lists remain supported and take precedence over these bundled fallbacks.
