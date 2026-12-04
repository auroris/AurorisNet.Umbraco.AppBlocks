# Release migrations

The first release has two complete installers. At 1.0.0, `1.0.0-Base` and `1.0.0-Current` must contain identical files. Freeze Base when 1.0.0 ships and tag the release so its dependency versions and application code are reproducible.

At the 1.0.0 release, record the shipped definition identities and checksums of the frozen installer files. Use the release tag as the reference for later rename and frozen-folder checks.

For each release after 1.0.0, follow these steps.

1. Rename the single `*-Current` folder to the new version and update its clean installer.
2. Add a `<from>-<to>` folder for the change to an installed site. Use the same component and dialect paths for its SQL. For a release with no installation changes, add a short README to the transition folder so Git retains it. Keep previously shipped transition folders unchanged.
3. Install Current on an empty site. Separately, start the previous release, add representative user data, upgrade it and restart it. Compare the release-owned schema, starting data and definitions reached by both routes. Verify that existing records and editor drafts survive. Check the frozen folders against the previous release tag.

Each AppBlocks package has its own directory within the snapshot: the core, each plugin and each component, default packs included. A block's definitions are in its component's directory, such as `AppBlocks.BasicFormComponents/Schema/ContentTypes/apptext.config`. A package that ended, such as `AppBlocks.Schedules`, keeps its directory with its ledger alone. The assemblies expose the definitions under `Schema/` for downstream callers. The attachment store reads its versioned SQL under `AppBlocks.Attachments/Tables` and keeps its existing schema name in `APP_SCHEMA`. The Databases, Definitions and DataSources.Published projects compile the files under `Runtime/`. AppBlocks.Testing compiles `Testing/`. The core, layer and release test projects compile the migration tests they exercise. See the [definition change checklist](../docs/developing.md#change-a-block-definition).

`ApplicationSchema.FromReleaseAssembly` reads the embedded SQL. `FromReleaseDirectory` uses the same folders on disk. Fresh databases run the selected snapshot and record its version. Existing databases run the later transitions in numeric version order. SQL within one component transition runs in filename order with its completion record in the same transaction on SQLite, SQL Server and PostgreSQL. Oracle commits DDL implicitly, so its scripts must support retry after partial DDL.

When a DBA manages the attachment tables by hand, apply the attachment SQL from each pending transition during deployment. The database setup screen continues to supply the clean-install script and grants for this account.

Each schema package embeds its own `usync-ledger.jsonl` from the selected installer. When adding a definition, append a JSON line with its uSync `Kind`, `Key`, `Alias` and `FirstRelease`. Keep entries for renamed or retired definitions. When a definition moves to another package, copy its line to the new package's ledger and leave the old ledger's lines in place; `LedgerHistoryTests` requires each committed ledger's lines as a prefix. The ledger starts with the current release candidate.

Run the AppBlocks database, definition-installation and content patcher tests against both snapshots at 1.0.0. Set the MSBuild property `InstallSnapshot=1.0.0-Base` to build the baseline. Ordinary builds select Current.

Ship CMS content changes in the release’s uSync export and append new keys to the participant ledger. AppHost composes the exports for a fresh installation. Application database upgrades continue to use their transition folders.
