# Developing AppBlocks

How to build and test the packages in this repository, run the demo site, and change the definitions the packages install.

## Build, test and pack

Building needs the .NET 10 SDK. The repository selects a stable .NET 10 feature band with `global.json`. The projects build against the Umbraco release in `AppBlocks.Versions.props` under `UmbracoVersion`.

```powershell
dotnet build AppBlocks.slnx
dotnet test --no-build --project tests/AppBlocks.Tests
dotnet test --no-build --project tests/AppBlocks.InteractiveReports.Tests
dotnet test --no-build --project tests/AppBlocks.Documents.Tests
dotnet pack src/AppBlocks -c Release -o artifacts/packages
dotnet pack src/AppBlocks.InteractiveReports -c Release -o artifacts/packages
dotnet pack src/AppBlocks.Documents -c Release -o artifacts/packages
dotnet pack src/AppBlocks.Testing -c Release -o artifacts/packages
```

The three test projects and the [clean-install test](#clean-install-test) are the full test run. The workflows on GitHub run the three test projects on one Umbraco release. To build and test against another release, set `-p:UmbracoVersion=<release>` on the build and pack commands. The `--no-build` runs use the binaries from that build.

## Run part of a suite

Build the solution once after editing, then use Microsoft.Testing.Platform from the repository root. Building just `tests/AppBlocks.Tests` also builds its dependencies for core-only work.

```powershell
dotnet test --no-build --project tests/AppBlocks.Tests --list-tests
dotnet test --no-build --project tests/AppBlocks.Tests --filter-class AurorisNet.AppBlocks.Tests.SchemaCheckTests
dotnet test --no-build --project tests/AppBlocks.Tests --filter-method AurorisNet.AppBlocks.Tests.SchemaCheckTests.Base_and_current_match_for_the_first_release
dotnet test --no-build --project tests/AppBlocks.Tests --filter-not-trait Category=Site
dotnet test --no-build --project tests/AppBlocks.Tests --filter-trait Category=Site
```

Pass fully qualified names after `--filter-class` or `--filter-method`. Use `--list-tests` to see the available names. An empty selection returns a failure.

Each of the three test projects accepts the same switches. Use `--explicit only --filter-class <full-class-name>` for an explicit scenario with its prerequisites in place. The [live database tests](#live-database-tests) give examples. LocalDB tests skip when SQL Server Express LocalDB is unavailable.

### Test sites

| Fixture | Project | Use it for |
| --- | --- | --- |
| `BlockSite` | AppBlocks.Tests | Core blocks, forms, real page rendering and HTTP writes. `BootAsync` accepts service overrides or an existing site directory for restart tests. |
| `AntiSpamSite` | AppBlocks.Tests | Forms with Anti-spam blocks, recorded submissions and stand-in verification services. |
| `PublicSite` | AppBlocks.InteractiveReports.Tests | Report blocks and forms on public or protected pages, including sites mounted under a virtual path. |
| `SetupSite` | AppBlocks.InteractiveReports.Tests | Database setup, grants and feature behavior with a restricted SQL Server account. |

The authoring HTTP, standalone Documents and installer wizard tests also boot sites inline. Put a new in-process site class in `[Collection("Standalone Umbraco")]` so xUnit serializes it and supplies the `Category=Site` trait. The wizard specifically exercises a site without a database. For an unattended SQLite install, obtain the connection string from `UmbracoTestSupport.SqliteConnectionString` before boot.

Umbraco test sites write an Information-level log under `umbraco/Logs/test-site.log` inside their temporary site. Test output includes the site path, server errors and the start of a failing HTTP response. The process releases its run directory on exit. The next run can reclaim directories left by interrupted processes.

## Dependencies from sibling checkouts

The companions restore their dependencies from NuGet: `AurorisNet.InteractiveReports`, `AurorisNet.InteractiveReports.AspNetCore` and `AurorisNet.InteractiveReports.Client.FileDownload` for reports, and `AurorisNet.Pressroom.Client` for documents. To build the reports companion against Interactive Reports' source, pass `-p:UseInteractiveReportsSource=true`. It reads the checkout at `../AurorisNet.InteractiveReports`; the `InteractiveReportsRoot` property names another location. The Pressroom client always comes from its NuGet package.

The core `AppBlocks` project builds without either.

## Live database tests

The ordinary test run uses SQLite and SQL Server LocalDB and contacts no remote server. Explicit test classes exercise these operations on real servers. They run only when a command asks for them with `--explicit only`, and each reads its connection string from an environment variable, which keeps credentials out of source control.

**SQL Server.** Supply an empty, disposable database and an account with `db_owner` on it. The tests cover form data sources, application schema installation and attachment storage.

```powershell
$env:APPBLOCKS_SQLSERVER_CONNECTION = "Server=HOST,1433;Database=TEST_DATABASE;User ID=TEST_USER;Password=TEST_PASSWORD;Encrypt=True;TrustServerCertificate=True;"
dotnet test --project tests/AppBlocks.Tests --explicit only --filter-class AurorisNet.AppBlocks.Tests.SqlServerLiveTests
```

`TrustServerCertificate=True` suits a test server with a self-signed certificate. The tests refuse to run when one of their object names already exists, and they drop their own objects afterwards.

**Oracle.** Supply a test schema whose account has `CREATE SESSION`, `CREATE TABLE`, `CREATE VIEW`, `CREATE SEQUENCE` and a tablespace quota.

```powershell
$env:APPBLOCKS_ORACLE_CONNECTION = "User Id=TEST_USER;Password=TEST_PASSWORD;Data Source=HOST:1521/SERVICE_NAME;"
dotnet test --project tests/AppBlocks.Tests --explicit only --filter-class AurorisNet.AppBlocks.Tests.OracleLiveTests
```

The tests run once in `oracle11g` mode and once in `oracle` mode, with the `Oracle.ManagedDataAccess.Core` driver the test project references. They create uniquely named tables, views and sequences and drop them afterwards.

**Oracle attachment storage.** Use a separate disposable Oracle 12c or newer schema with permission and quota to create tables. The attachment test checks for existing objects, exercises the store and drops its test tables.

```powershell
$env:APPBLOCKS_ORACLE_ATTACHMENTS_CONNECTION = "User Id=TEST_USER;Password=TEST_PASSWORD;Data Source=HOST:1521/SERVICE_NAME;"
dotnet test --project tests/AppBlocks.Tests --explicit only --filter-class AurorisNet.AppBlocks.Tests.OracleAttachmentLiveTests
```

## Browser tests

The tests in `tests/ui` drive the backoffice screens and browser runtime with Playwright. Build `tests/AppBlocks.Tests` first. Restore supplies Umbraco's static assets, and the build supplies the executable for host-backed tests. `UMBRACO_ASSETS` can point to another Umbraco static web assets directory containing `umbraco/backoffice`. `APPBLOCKS_BUILD_CONFIGURATION` selects the host's build configuration and defaults to `Debug`.

```powershell
npm ci
npx playwright install chromium
npm run test:browser
```

Run `npm ci` and `npm run build:client` in `../AurorisNet.InteractiveReports` first. Two report tests load its matching widget and fixtures. The root package in AppBlocks supplies Playwright. Set `INTERACTIVE_REPORTS_ROOT` for a checkout elsewhere. Set `BROWSER_PATH` to an installed Chromium browser when Playwright's own is missing.

## Clean-install test

`tests/clean-install/Invoke-CleanInstall.ps1` builds NuGet packages, installs them into new Umbraco sites and checks installation, editing, data operations and a restart in a browser. It needs PowerShell 7 and Node.js. The [test's README](../tests/clean-install/README.md) describes what it checks.

```powershell
npm ci
pwsh -NoProfile -File tests/clean-install/Invoke-CleanInstall.ps1
```

The script packs the three AppBlocks runtime packages. Interactive Reports and the Pressroom client restore from NuGet.

## The demo site

```powershell
dotnet run --project samples/AppBlocks.Demo --urls http://localhost:5079
```

The demo references the reports companion, which brings in AppBlocks. It also references `Umbraco.Cms.DevelopmentMode.Backoffice`, so in the ASP.NET Core `Development` environment **Settings → AppBlocks → C# code** edits and compiles its `AppBlocks/Code` folder, which git ignores. Remove that package reference to see [C# code](csharp-editor.md) read-only.

The demo can seed sample content: a task table, and an article page with a Block List and a Block Grid. The seed is website code in the demo, outside the packages. Turn it on with `AppBlocksDemo:SeedContent` in the demo's `appsettings.Development.local.json`, which git ignores and publishing leaves out. Use it on a local SQLite installation only.

`DemoHttpTests` in the reports test project checks the seeded demo over HTTP. It runs when `APPBLOCKS_DEMO_SETTINGS` names that settings file, and signs in with the unattended account in it:

```powershell
$env:APPBLOCKS_DEMO_SETTINGS = "$PWD/samples/AppBlocks.Demo/appsettings.Development.local.json"
dotnet test --project tests/AppBlocks.InteractiveReports.Tests --explicit only --filter-class AurorisNet.AppBlocks.InteractiveReports.Tests.DemoHttpTests
```

## The Testing package

`src/AppBlocks.Testing` holds the HTTP clients a site's tests use to drive the forms, attachments, tabular, report and paper-report endpoints, with the helpers for running Umbraco in a test process. `AppBlocks.Tests` references the project and tests the clients against the endpoints.

The package compiles `SchemaCheck` and `SchemaListing` from `Migrations/Testing`. A site's tests use them to check its application database scripts. `SchemaCheckTests` covers them on SQLite and on LocalDB.

- Change a client in the same commit as the endpoint protocol it drives.
- Change `SchemaListing` only with care for the applications that keep its listings under source control: a change to its output makes each of them write its listing again.
- The same holds for `ContentListing`, which lists a site's documents and their blocks for `ContentCheck` to compare with a file. `ContentListingTests` covers both.
- Keep the package free of any test framework reference, because sites test with different runners.

For SQL Server integration tests, `using var database = new TemporarySqlServerDatabase(serverConnectionString)` creates a database for that test. Use `database.ConnectionString` to open it. Disposal drops the generated database. `ReleaseCheck.FindMigrations()` locates the nearest repository `Migrations` folder from the calling source file.

## Tom Select assets

The searchable select uses Tom Select's browser module and stylesheet. To refresh its packaged assets after updating the pinned dependency, run `npm ci` and `npm run build` in `tools/tom-select`.

## Uppy assets

The attachment uploader is a bundle of Uppy's Core, Dashboard and XHR Upload. Its pinned dependencies and bundler are in `tools/uppy`. After updating them, run `npm ci` and `npm run build` there. Commit the lockfile and the generated `uppy.js`, `uppy.css` and `uppy-LICENSE.txt` under `src/AppBlocks/wwwroot/App_Plugins/ApplicationBlocks`.

.NET builds and sites use the committed files, so they need neither Node.js nor a CDN. The browser loads the bundle when someone opens **Upload**.

## Code organization

The core package and each companion own their code and assets. The Interactive Reports engine is a dependency, and its AppBlocks integration is in `src/AppBlocks.InteractiveReports`.

- C# is grouped by feature, controllers included. `Management` holds the settings controller that spans features. Form inventory and sample generation are in `Forms/Authoring`, and backing-class generation is in `Code/Generation`.
- `FormEndpoints` handles HTTP admission, antiforgery and serialization. `FormSubmissionService` validates and saves a record and its detail rows, and uses `TabularOperations` for row validation. `FormRequestValues` parses the bounded request values.
- Companions call public operations of the core. `DataSourceReadQuery` supplies read SQL and its bindings, and callers authorize through `DataSourceQueries.AuthorizeAsync`. The companions have no friend-assembly access to core internals.
- `runtime.js` mounts the browser features. Forms, attachments, tabular rows, anti-spam and field controls are separate modules, and `form-coordination.js` handles their registration and the exchange of submission keys. Keep the runtime's entry URL and the form events when changing these modules.
- Core addresses blocks through `AppBlockContent`. The reports companion resolves its report blocks through `ReportBlocks`.

### Where code lives

| Source | Built into | Contents |
| --- | --- | --- |
| `Migrations/Runtime/` | AppBlocks | Definition and owned-node installers, content steps, release SQL and the Definitions controller |
| `Migrations/<snapshot>/<package>/` | Owning package | Definition XML, installer SQL and snapshot-specific C# |
| `Migrations/Testing/` | AppBlocks.Testing | Schema, content and release checks and listings |
| `Migrations/Tests/` | AppBlocks.Tests | Installer, release and schema-check tests |
| `tests/AppBlocks.Tests/` | Core and reports tests | The reports project links `BlockPages.cs`, `LocalDbFactAttribute.cs` and `RestrictedSqlServer.cs` |
| `docs/business-rules.md` | AppBlocks | Embedded guide for the backoffice Business rules tab. `AntiSpamTests` also reads its examples. |

The backoffice Settings views and common management API client live in `wwwroot/App_Plugins/AppBlocks/`. Editors for data source and API nodes live in `DataSourceAuthoring/`. `ApplicationBlocks/` holds public runtime scripts, block pickers, previews and vendored assets. The reports project contributes modules to that same URL.

### Backoffice screens

Each Settings tab is a `workspaceView` manifest conditioned on `AppBlocks.Workspace`, and companions register views of their own. Management requests go through `umbHttpClient`, so Umbraco handles authentication and the application's base URL. A link into a backoffice section starts from `backofficePath`, exported by `App_Plugins/AppBlocks/api.js`. A repository shares the picker catalogue for 30 seconds for each authentication context.

### Published content lookups

`AppBlockContent.PageAsync`, `AppBlockContent.BlockAsync`, `ReportBlocks.ResolveAsync` and `FormDefinition.ResolveAsync` await published-content lookups. Call `LoadAsync` on a catalogue, a resource registry, a schedule source collection or an `AppBlocksValidator` before using its synchronous members. Controllers, publishing notifications and rendering do this already. A provider of form classes or published data sources may implement `IFormResourceProvider.GetResourcesAsync`.

Saved block values are read through Umbraco's Block Grid, Block List and Single Block converters. A form's Form Interface uses Umbraco's Single Block editor and resolves to one `BlockListItem`.

## Common changes

### Change a block definition

1. Find the definition by alias in `Migrations/1.0.0-Current/<package>/Schema/ContentTypes/` or `DataTypes/`. Keep existing keys. For a new property on a field block, use the neighboring property's data type and tab as a guide. For a new `suffix` property on `appText`, for example, derive the key with `BlockDefinitionKeys.Key("appText:suffix")`.
2. Copy the edited file to the matching path under `1.0.0-Base` while both snapshots represent the first release. For a new block, register its alias and preview entry in the owning package and add it to the appropriate Block Grid or Block List data type.
3. For a field setting, add its alias to `AppBlockField.cs`. Read it in `Views/Partials/ApplicationBlocks/Block.cshtml` and update `ApplicationBlocks/preview-model.js`. Update `runtime.css` if its presentation changes and `AppBlocksValidator.cs` if publishing needs to enforce a constraint.
4. Run `SchemaCheckTests` for snapshot drift, `NativeBlocksTests` for definition keys, `BlockConditionSchemaTests` for condition properties and `BlockPreviewTests` for the preview alias table. Exercise the changed output with a rendering test such as `ColorPickerTests`. Check the actual preview, tab order and feature guide by hand.
5. Build and restart the demo. Use **Settings → AppBlocks → Definitions → Reinstall** on a disposable site or enable `AppBlocks:Definitions:UpdateAtStartup` for definitions the site owns in source.

### Add an application setting

1. Put the property and its default on the feature's options class. Follow `TabularOptions.cs` and its binding in `TabularExtensions.cs`. Read the bound option in the operation that enforces it.
2. Document the full key, units, default and effect in the settings table in `docs/site-integration.md` and in `src/AppBlocks/SettingsSchema/appsettings-schema.AppBlocks.json`. Update the feature guide when users can encounter the limit.
3. For new runtime UI text, add the ID and English string to `ApplicationBlocks/runtime-text.js`, its French translation to `Localisation/fr.json` and its row to `docs/localisation.md`. `LocalisationTests` checks the IDs, text and placeholders.
4. Set the key through `BlockSite.BootAsync(configure: builder => builder.Configuration["AppBlocks:Tabular:MaxRows"] = "2")` in a feature test. Exercise both sides of the limit through the feature. Add new options classes to `SettingsSchemaTests`. Run that class in the Interactive Reports test project to check every bound setting against the schema and guide.

### Add an endpoint and its Testing client

1. Map the route beside the feature's other endpoints. For a form write, follow `FormEndpoints` for admission, antiforgery, definition version and master/detail checks. Send the operation through `FormSubmissionService` for validation, processors and persistence.
2. Add the corresponding method to the feature client in `src/AppBlocks.Testing/`. Reuse its URL and request helpers so the path base, API root, cookies and tokens follow the same protocol. Document the method in the Testing README.
3. Exercise success and refusal through that client in the feature's HTTP tests. `FormEndpointHttpTests` shows checks on the HTTP contract. For forms, tabular and attachments endpoints only, add the new client call to `ClientEndpointCoverage` and run `AttachmentsHttpTests` to compare client verbs and paths with the mapped endpoints.
4. If the browser calls the endpoint, update the corresponding module under `ApplicationBlocks/` and its browser fixture under `tests/ui/`. Check the rendered action and its backoffice preview. For new action labels, follow the definition and localisation steps above.

## Who owns the definitions

Each package’s `Schema/` folder in the Current migration snapshot defines its current element types, data types and document types. Startup installs missing definitions through Umbraco’s package importer. A definition that a new version of the package changes reaches an existing site through Reinstall, or at startup on a site that asks for it.

### Definitions a new version changes

The installer records each definition it creates or resets. The record is the SHA-256 of the definition as the package had it, kept in Umbraco's key-value table under `AppBlocks:Definition:<key>`. A definition whose file differs from its record was changed by a version of the package installed since.

| Where | What it shows or does |
|---|---|
| Startup | Logs a warning that names the changed definitions, and leaves them as the site has them |
| **Settings → AppBlocks → Definitions** | Shows how many definitions of each package the installed version changed, with their names |
| **Reinstall** | Resets every definition and records it |
| Startup with `AppBlocks:Definitions:UpdateAtStartup` set to `true` | Resets the changed definitions and records them. A definition whose record matches stays as the site has it |

Set `AppBlocks:Definitions:UpdateAtStartup` on a site where the application owns the definitions, so that a release applies them with no step in the backoffice. A reset does to one definition what Reinstall does to all: content keeps its values by property alias, and the values of a property the package no longer has are removed. The log names each definition a start resets.

A site installed before the installer kept records has none. Startup counts those definitions and logs the count. Reinstall records them, and so does the first start with `UpdateAtStartup`, which resets each of them once.

`SchemaInstaller.UpdateAsync` does the same from code, for a host that installs definitions at a point of its own choosing.

**A definition the site keeps its own version of.** A host that imports its own version of a package's definition, such as the Forms container grid with the site's allowed blocks, registers the definition's key:

```csharp
builder.AddAppBlocks(appBlocks => appBlocks.SiteOwnsDefinition(formsContainerGridKey));
```

The installer creates that definition when it is missing and otherwise leaves it to the site, at startup and in a Reinstall, whose result says so. The Definitions screen leaves it out of the changed definitions.

### Reinstall

**Settings → AppBlocks → Definitions → Reinstall** resets every definition to the installed package, by key, in one transaction: names, properties, allowed children, data type settings and folders. Use it after upgrading or during development after editing a schema file.

- Content keeps its values, because each property is matched by alias. Values of a property the package no longer has are removed.
- A type of the site's own that has taken one of the package's aliases is left as it is, and the screen says so.
- Reinstall works when automatic schema migrations are turned off, because an administrator starts it.
- A site that imports these definitions through a synchronization tool, and changes some of them on purpose, gets them reset by a Reinstall until its next import.

**Uninstall** on the same screen removes every definition and the folders it leaves empty. It refuses while documents, library elements, block configurations, compositions or saved block values still use a definition, or while a property of the site uses one of the data types, and names what to remove first. After an Uninstall, startup leaves the definitions out until someone chooses Reinstall.

### Definition keys

`BlockDefinitionKeys.Key` derives keys from a name and a fixed seed. Existing definitions also contain older GUIDs. Preserve a definition's stored key and alias when editing it.

A site that imports definitions before AppBlocks starts can call `SchemaInstaller.EnsureAsync` from a service scope first. The call is safe to repeat and follows the schema migration setting.

## Browser code

The editor uses the three project web roots in `jsconfig.json` to resolve imports across packages. Umbraco supplies the backoffice modules at runtime.

| App_Plugins folder | Where the modules run |
| --- | --- |
| `AppBlocks` | Core backoffice settings and Management API helpers. |
| `ApplicationBlocks` | Public block runtime and shared backoffice editors. The reports companion contributes modules under the same folder. Public entry points import browser-safe modules. |
| `DataSourceAuthoring`, `AppBlocks.InteractiveReports`, `AppBlocks.Documents` | Feature-specific backoffice editors and previews. These may import the shared backoffice modules. |

From the AppBlocks root, run `dotnet build AppBlocks.slnx` to generate the Umbraco manifest schema, then `npm ci` and `npm test` to run the Node tests.

## Public contracts

Each library records its public surface in `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt`. Review analyzer additions and removals alongside the change. Before 1.0, a site-implemented interface may gain a member. Prefer a default implementation and add the upgrade note under `Unreleased` in [the changelog](../CHANGELOG.md).

Before releasing, rename the `Unreleased` heading to the exact package version. Start a fresh `Unreleased` section for subsequent changes. The release workflow takes the version's section, falls back to `Unreleased` if needed, and appends any `Release-Note` commit trailers.
