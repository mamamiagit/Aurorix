# Contributing to Aurorix

Aurorix's established C# WinForms application is the production implementation. The Rust rewrite is tracked separately and is not a substitute for the C# release unless the project owner explicitly approves that change.

## Before starting

1. Check the open pull requests and issues for existing work on the same problem.
2. Read the current project plan, relevant issue, and any linked design or audit notes.
3. Claim an issue by commenting with the intended scope and branch before making changes. If another contributor has already claimed it, coordinate before proceeding.
4. Keep one issue's implementation on one branch and one pull request. Avoid combining unrelated fixes, refactors, dependency updates, or documentation work.
5. Do not start a second implementation of work already present in an open pull request. Review it and add focused follow-up commits to the existing branch only when the branch owner agrees.

## Branches and pull requests

- Branch from the agreed integration or production baseline and state the exact base commit in the pull request.
- Use a descriptive branch name and link the issue in the pull request body.
- Keep pull requests focused, reviewable, and small enough to validate independently.
- Do not force-push over another contributor's work. Coordinate before rewriting shared branch history.
- Keep the pull request description, changelog, developer notes, and test evidence aligned with the actual code.
- Report automated results by commit SHA. A passing check on an earlier commit does not validate a later head.

## Validation

- Build the C# application and integration-test project.
- Run the unit tests and Windows UI automation tests for relevant changes.
- Run CodeQL and dependency auditing where configured.
- Use deterministic fixtures for tests; do not make ordinary unit/UI tests depend on live provider availability.
- Keep live provider checks separate from deterministic tests and release-blocking build steps.
- Clearly distinguish CI/emulator evidence from tests on a physical Xbox 360 and from owner-run Windows desktop checks.
- Do not claim a test passed unless its result is available for the exact commit being reported.

## Scope and release control

Until the owner approves the 1.0.0 release, keep the release candidate focused on bug fixes, regression tests, documentation, security/dependency maintenance, and release-readiness work. Move new product features and broad refactors to post-1.0 issues.

No contributor or automated agent may merge a pull request, change the production version, create or move a tag, publish a release, or change release metadata without the project owner's explicit approval. A green CI run is evidence for review, not permission to release.

## Data and security

- Use disposable copies of `GameData` and `content.db` for tests and manual validation.
- Preserve user data on failed or cancelled operations; add rollback/recovery tests for multi-file writes.
- Never commit credentials, personal data, unredacted databases, or user-specific logs.
- Do not write undocumented `content.db` fields or guess undocumented Aurora asset-format values.
- Credit upstream data and code sources, and distinguish attribution from a redistribution license.

## Reporting completion

A completion update should identify the changed files, issue/PR links, exact commit SHA, relevant CI runs and test counts, remaining manual or hardware gates, and whether production `main` or release metadata changed. Keep the issue and project documentation current.