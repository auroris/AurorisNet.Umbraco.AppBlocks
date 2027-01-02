# Developing AppBlocks

How to build and test the packages in this repository, run the demo site, and change the definitions the packages install.

## Settled decisions

What these describe is intended. A review does not report it, and a change does not "fix" it.

- **Signed-in backoffice users are trusted.** Working in the database and writing C# are expected uses of the backoffice, C# wherever the site has a Roslyn compiler, whatever installed it. Harm that only a backoffice user could do is not a vulnerability. What anonymous visitors and Members send is checked. The [`AppBlocks.Administrator` policy](site-integration.md#backoffice-controllers-for-administrators) says which backoffice users get the SQL and C# tools.
- **At most 20 minutes of tests.** A longer run means that something is wrong, so find the cause before raising a limit. Umbraco's background work competing for SQLite is one; holding it back in the test sites is a good fix.

## Build, test and pack

Building needs the .NET 10 SDK. The repository selects a stable .NET 10 feature band with `global.json`. The projects build against the Umbraco release in `AppBlocks.Versions.props` under `UmbracoVersion`.

```powershell
dotnet build AppBlocks.slnx
./tests/test-changed.ps1 -Base origin/main -List
./tests/test-changed.ps1 -Base origin/main -Site
Get-ChildItem src/*/*.csproj, plugins/*/src/*.csproj, components/*/src/*.csproj | ForEach-Object { dotnet pack $_.FullName -c Release -o artifacts/packages }
```

On a machine where several checkouts share these projects' `bin` and `obj` folders, run the builds and tests through the wrapper in the `AurorisNet.Build` checkout beside this one, so that runs take turns. The later examples write `& $dotnet` for either form:

```powershell
$dotnet = "dotnet"   # or "../AurorisNet.Build/scripts/Invoke-SharedDotnet.ps1"
```

Use `./tests/test-changed.ps1 -All` to run every project and browser suite and the [clean-install test](#clean-install-test) to exercise a packaged site. Pull requests select tests by changed path. CI started by hand runs every project and browser suite. The release workflow skips its tests when such a run has passed on the commit it releases, and otherwise runs the same CI jobs first. Each CI test job prints its project's five slowest classes. The Umbraco release checks build, test and pack every project against the release under test, without the browser suites. None of these runs the clean-install test, so run it by hand before a release. To build and test against another release, set `-p:UmbracoVersion=<release>` on the build and pack commands. The `--no-build` runs use the binaries from that build.

## Run part of a suite

Build the solution once after editing, then use Microsoft.Testing.Platform from the repository root. Building just `tests/AppBlocks.Tests` also builds its dependencies for core-only work.

```powershell
& $dotnet test --no-build --project tests/AppBlocks.Tests --list-tests
& $dotnet test --no-build --project tests/AppBlocks.Tests --filter-class AurorisNet.AppBlocks.Tests.SchemaCheckTests
& $dotnet test --no-build --project tests/AppBlocks.Release.Tests --filter-method AurorisNet.AppBlocks.Tests.ReleaseSchemaTests.Base_and_current_match_for_the_first_release
& $dotnet test --no-build --project tests/AppBlocks.Tests --filter-not-trait Category=Site
& $dotnet test --no-build --project tests/AppBlocks.Tests --filter-trait Category=Site
```

Pass fully qualified names after `--filter-class` or `--filter-method`. Use `--list-tests` to see the available names. An empty selection returns a failure.

Each .NET test project accepts the same switches. Use `--explicit only --filter-class <full-class-name>` for an explicit scenario with its prerequisites in place. The [live database tests](#live-database-tests) give examples. LocalDB tests skip when SQL Server Express LocalDB is unavailable.

### Test sites

| Fixture | Project | Use it for |
| --- | --- | --- |
| `BlockSite` | AppBlocks.TestSupport | Core blocks, forms, real page rendering and HTTP writes. `BootAsync` accepts service overrides or an existing site directory for restart tests. |
| `AntiSpamSite` | AppBlocks.AntiSpamFormComponent.Tests | Forms with Anti-spam blocks, recorded submissions and stand-in verification services. |
| `PublicSite` | AppBlocks.Site.Tests | Report blocks and forms on public or protected pages, including sites mounted under a virtual path. |
| `SetupSite` | AppBlocks.Site.Tests | Database setup, grants and feature behavior with a restricted SQL Server account. |

The authoring HTTP, standalone Documents and installer wizard tests also boot sites inline. Put a new in-process site class in `[Collection("Standalone Umbraco")]` so xUnit serializes it and supplies the `Category=Site` trait. The wizard specifically exercises a site without a database. For an unattended SQLite install, obtain the connection string from `UmbracoTestSupport.SqliteConnectionString` before boot.

Umbraco test sites write an Information-level log under `umbraco/Logs/test-site.log` inside their temporary site. Test output includes the site path, server errors and the start of a failing HTTP response. The process releases its run directory on exit. The next run can reclaim directories left by interrupted processes.

### Where a test goes

A test that starts no site goes in the corresponding feature suite under `tests/AppBlocks.<Feature>.Tests`. These suites reference the consolidated core or Abstractions. Shared connection, temporary-folder, LocalDB and block-grid fixtures live in `tests/AppBlocks.TestFixtures`. A test that starts a site, or that needs the views, definitions or registrations of `src/AppBlocks`, lives in `tests/AppBlocks.Tests`, the site suite, a plugin's tests or a component's tests, which reference `tests/AppBlocks.TestSupport`.

A test goes with the code it tests. A test of one component's blocks, endpoints or browser code lives in `components/<Name>/tests`, and its browser tests in `components/<Name>/tests/ui`; a test of a plugin's store or services lives in `plugins/<Name>/tests`. A test that crosses several blocks, such as a form with fields, conditions and rules, stays in `tests/`. A validator or form built without a site gets the default packs' blocks from `ShippedBlocks` in `tests/AppBlocks.TestSupport`: pass `plugins: ShippedBlocks.All` to `AppBlocksValidator`, or call `AddShippedBlocks()` on its services. It uses the production pack registrations. The Forms suite links that fixture explicitly so it can exercise the same registrations.

## Dependencies from sibling checkouts

The reports plugin needs the InteractiveReports client, Core, ASP.NET Core adapter and FileDownload packages at 1.3.0. Documents uses Pressroom.Client 1.6.2 for printer discovery and health checks. To test these packages before publication, use sibling checkouts of `AurorisNet.InteractiveReports` and `AurorisNet.Pressroom`. Run the following from AppBlocks in a fresh PowerShell session.

```powershell
npm ci --prefix ../AurorisNet.InteractiveReports
./tools/Stage-Dependencies.ps1
$env:RestoreAdditionalProjectSources = (Resolve-Path artifacts/dependencies).Path
$env:NUGET_PACKAGES = Join-Path $PWD "artifacts/cache-$([guid]::NewGuid())"
dotnet build AppBlocks.slnx -c Release -p:UseInteractiveReportsSource=false -p:UsePressroomSource=false
```

The separate cache keeps test packages out of the normal NuGet cache. Use a fresh cache when rebuilding a package at the same version. With package source mapping, route `AurorisNet.InteractiveReports*` and `AurorisNet.Pressroom.Client` to the dependency feed. For the [clean-install test](#clean-install-test), pass `-DependencyFeed ./artifacts/dependencies`.

CI, release dry runs and scheduled Umbraco checks accept a feed through the GitHub Actions variable `AURORIS_DEPENDENCY_SOURCE`. Without that variable, pull request CI stages test packages from the revisions pinned in `ci.yml`. The report browser job uses the widget and fixture revision from the restored client package. Publish the upstream dependencies before a public AppBlocks release.

To edit a sibling dependency, set `UseInteractiveReportsSource` or `UsePressroomSource` to `true` in an untracked `Directory.Build.user.props`. Build the InteractiveReports client and help assets in that checkout first. Routine C# builds consume those assets. Core builds independently of both optional dependencies.

## Live database tests

The ordinary test run uses SQLite and SQL Server LocalDB and contacts no remote server. Explicit test classes exercise these operations on real servers. They run only when a command asks for them with `--explicit only`, and each reads its connection string from an environment variable, which keeps credentials out of source control.

**SQL Server.** Supply an empty, disposable database and an account with `db_owner` on it. The tests cover form data sources, application schema installation and attachment storage.

```powershell
$env:APPBLOCKS_SQLSERVER_CONNECTION = "Server=HOST,1433;Database=TEST_DATABASE;User ID=TEST_USER;Password=TEST_PASSWORD;Encrypt=True;TrustServerCertificate=True;"
& $dotnet test --project tests/AppBlocks.DataSources.Tests --explicit only --filter-class AurorisNet.AppBlocks.Tests.SqlServerLiveTests
```

`TrustServerCertificate=True` suits a test server with a self-signed certificate. The tests refuse to run when one of their object names already exists, and they drop their own objects afterwards.

**Oracle.** Supply a test schema whose account has `CREATE SESSION`, `CREATE TABLE`, `CREATE VIEW`, `CREATE SEQUENCE` and a tablespace quota.

```powershell
$env:APPBLOCKS_ORACLE_CONNECTION = "User Id=TEST_USER;Password=TEST_PASSWORD;Data Source=HOST:1521/SERVICE_NAME;"
& $dotnet test --project tests/AppBlocks.DataSources.Published.Tests --explicit only --filter-class AurorisNet.AppBlocks.Tests.OracleLiveTests
```

The tests run once in `oracle11g` mode and once in `oracle` mode, with the `Oracle.ManagedDataAccess.Core` driver the test project references. They create uniquely named tables, views and sequences and drop them afterwards.

`OracleReviewLiveTests` reads the same variable and runs on Oracle 11.2 or later: wide numbers, date parameters, time zones, byte-length columns, comments and application schema scripts with CRLF line endings.

```powershell
& $dotnet test --project tests/AppBlocks.DataSources.Published.Tests --explicit only --filter-class AurorisNet.AppBlocks.Tests.OracleReviewLiveTests
```

**PostgreSQL.** Supply a disposable database and an account with permission to create a schema. The tests cover form data sources: keys, column types, paging, row restrictions and bind variables.

```powershell
$env:APPBLOCKS_POSTGRES_CONNECTION = "Host=HOST;Database=TEST_DATABASE;Username=TEST_USER;Password=TEST_PASSWORD"
& $dotnet test --project tests/AppBlocks.DataSources.Published.Tests --explicit only --filter-class AurorisNet.AppBlocks.Tests.PostgresLiveTests
& $dotnet test --project plugins/Code/tests --explicit only `
    --filter-method AurorisNet.AppBlocks.Tests.DatabaseProcedureLiveTests.Postgres_function_and_procedure_round_trip_in_a_private_schema `
    --filter-method AurorisNet.AppBlocks.Tests.DatabaseProcedureLiveTests.Postgres_recreation_needs_a_preview_for_the_current_object_and_sql `
    --filter-method AurorisNet.AppBlocks.Tests.DataSourceAuthoringHttpTests.Postgres_replacement_preview_round_trips_between_management_requests_without_publishing_an_edit
```

The SQL editor's checks run on the same database. `--filter-method *.Oracle` runs them on the one `APPBLOCKS_ORACLE_CONNECTION` names.

```powershell
& $dotnet test --project plugins/Sql/tests --explicit only --filter-method *.Postgres
```

Each test creates its own uniquely named schema, refuses to run when it already exists, and drops it afterwards.

**Oracle attachment storage.** Use a separate disposable Oracle 12c or newer schema with permission and quota to create tables. The attachment test checks for existing objects, exercises the store and drops its test tables.

```powershell
$env:APPBLOCKS_ORACLE_ATTACHMENTS_CONNECTION = "User Id=TEST_USER;Password=TEST_PASSWORD;Data Source=HOST:1521/SERVICE_NAME;"
& $dotnet test --project plugins/Attachments/tests --explicit only --filter-class AurorisNet.AppBlocks.Tests.OracleAttachmentLiveTests
```

**PostgreSQL attachment storage.** Supply a disposable database and an account with permission to create a schema. The test creates its own schema, exercises storage and concurrent quota checks, and drops the schema afterwards.

```powershell
$env:APPBLOCKS_POSTGRES_ATTACHMENTS_CONNECTION = "Host=HOST;Database=TEST_DATABASE;Username=TEST_USER;Password=TEST_PASSWORD"
& $dotnet test --project plugins/Attachments/tests --explicit only --filter-class AurorisNet.AppBlocks.Tests.PostgresAttachmentLiveTests
```

## Browser tests

The tests in `tests/ui`, `plugins/*/tests/ui` and `components/*/tests/ui` drive the backoffice screens and browser runtime with Playwright. Build the solution first. Restore supplies Umbraco's static assets, and the build supplies the executable for host-backed tests. `UMBRACO_ASSETS` can point to another Umbraco static web assets directory containing `umbraco/backoffice`. `APPBLOCKS_BUILD_CONFIGURATION` selects the host's build configuration and defaults to `Debug`.

```powershell
npm ci
npx playwright install chromium
npm run test:browser
```

The report browser fixtures need a sibling checkout of Interactive Reports at `../AurorisNet.InteractiveReports`. Run `npm ci` and `npm run build:client` there first. They load its matching widget and fixtures. The root package in AppBlocks supplies Playwright. Set `INTERACTIVE_REPORTS_ROOT` for a checkout elsewhere. Set `BROWSER_PATH` to an installed Chromium browser when Playwright's own is missing.

## Clean-install test

`tests/clean-install/Invoke-CleanInstall.ps1` builds NuGet packages, installs them into new Umbraco sites and checks installation, editing, data operations and a restart in a browser. It needs PowerShell 7 and Node.js. The [test's README](../tests/clean-install/README.md) describes what it checks.

```powershell
npm ci
pwsh -NoProfile -File tests/clean-install/Invoke-CleanInstall.ps1
```

The script packs core, Abstractions, Testing and the optional features. Interactive Reports and the Pressroom client restore from NuGet.

## The demo site

```powershell
dotnet run --project samples/AppBlocks.Demo --urls http://localhost:5079
```

The demo references InteractiveReports, Code, Sql and Roslyn. The site supplies the compiler. See [procedures](procedures.md) for deployment and access settings.

The demo can seed sample content: a task table, and an article page with a Block List and a Block Grid. The seed is website code in the demo, outside the packages. Turn it on with `AppBlocksDemo:SeedContent` in the demo's `appsettings.Development.local.json`, which git ignores and publishing leaves out. Use it on a local SQLite installation only.

`DemoHttpTests` in the reports test project checks the seeded demo over HTTP. It runs when `APPBLOCKS_DEMO_SETTINGS` names that settings file, and signs in with the unattended account in it:

```powershell
$env:APPBLOCKS_DEMO_SETTINGS = "$PWD/samples/AppBlocks.Demo/appsettings.Development.local.json"
& $dotnet test --project plugins/InteractiveReports/tests --explicit only --filter-class AurorisNet.AppBlocks.InteractiveReports.Tests.DemoHttpTests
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

The searchable select uses Tom Select's browser module and stylesheet. To refresh its packaged assets after updating the pinned dependency, run `npm ci` and `npm run build` in `components/BasicListFormComponents/tools/tom-select`. The build writes `tom-select.js`, `tom-select.css` and `tom-select-LICENSE.txt` under `src/AppBlocks/wwwroot/App_Plugins/ApplicationBlocks`.

## Uppy assets

The attachment uploader is a bundle of Uppy's Core, Dashboard and XHR Upload. Its pinned dependencies and bundler are in `components/AttachmentsFormComponent/tools/uppy`. After updating them, run `npm ci` and `npm run build` there. Commit the lockfile and the generated `uppy.js`, `uppy.css` and `uppy-LICENSE.txt` under `plugins/Attachments/src/wwwroot/App_Plugins/ApplicationBlocks`.

.NET builds and sites use the committed files, so they need neither Node.js nor a CDN. The browser loads the bundle when someone opens **Upload**.

## Code organization

The core assembly contains connection management, identity, definitions, SQL and data sources, forms, API endpoints and the default blocks. Abstractions and Testing have their own packages. Each optional plugin contains its services, block and backoffice assets. Schedule ships separately.

A block becomes known to the engine by registering an `IAppBlockPlugin`: its alias, its view and how it validates. A field block registers an `IAppFieldBlock`, which also answers what the form engine asks of a field: which resource fields it accepts, whether it writes, whether it offers choices, whether a value holds several items or free text, how a submitted value is checked beyond its kind, and the kind the page runtime reads. The form renders a field's frame, its label, required mark, help text and error line, and the block's view renders its control inside it from an `AppFieldControl`.

- C# is grouped by feature, controllers included. `Management` holds the settings controller that spans features. Form inventory and sample generation are in `Forms/Authoring`, and backing-class generation is in `Code/Generation`.
- `FormEndpoints` handles HTTP admission, antiforgery and serialization. `FormSubmissionService` validates and saves a record and its detail rows, and uses `TabularOperations` for row validation. `FormRequestValues` parses the bounded request values.
- Companions call public operations of the core. `DataSourceReadQuery` supplies read SQL and its bindings, and callers authorize through `DataSourceQueries.AuthorizeAsync`. The companions have no friend-assembly access to core internals.
- `runtime.js` mounts the browser features. Forms register the core runtime. Tabular rows register from the tabular component. A component's page script registers its block through `registerBlock` or `registerFormPart` in `form-coordination.js`, and its view writes the script's tag; `forms.js` imports no component module. A field control is a form part that names the field it shows (the `FieldControl` type in `contracts.js`). Keep the runtime's entry URL and the form events when changing these modules.
- Core addresses blocks through `AppBlockContent`. The reports companion resolves its report blocks through `ReportBlocks`.

### Where code lives

| Source | Built into | Contents |
| --- | --- | --- |
| `src/AppBlocks.Abstractions` | Abstractions | Shared block, field block, form resource, document and localisation contracts |
| `src/AppBlocks` | AppBlocks | Core services and default blocks, Razor views, browser assets and Umbraco definitions |
| `src/AppBlocks/Migrations` | AppBlocks | Schema installation and release planning |
| `plugins/<Name>/src` | Optional plugin | Provider, composer, associated block, backoffice editors and controls |
| `components/ScheduleFormComponent/src` | ScheduleFormComponent | Standalone schedule block, rendering and timeline query |
| `tests`, `plugins/<Name>/tests`, `components/<Name>/tests` | Test suites | Core, feature, browser and release tests |
| `<project>/Schema/` | Owning component or plugin | Native Umbraco document type and data type definitions |
| `Migrations/<snapshot>/<package>/` | Owning package | Versioned database installation files |
| `tests/AppBlocks.TestFixtures` | Test fixtures | Connections, temporary folders, LocalDB checks, block grid values for tests that start no site |
| `tests/AppBlocks.TestSupport` | Test fixtures | `BlockSite`, the shared Umbraco test site |
| `tests/AppBlocks.Site.Tests` and `tests/AppBlocks.Release.Tests` | Integration checks | Composed-site behavior and migration history |
| `docs/business-rules.md` | AppBlocks | Embedded guide for the backoffice Business rules tab. `AntiSpamTests` also reads its examples. |

The backoffice Settings views and common management API client live in `wwwroot/App_Plugins/AppBlocks/`. Editors for data source and API nodes live in `DataSourceAuthoring/`. `ApplicationBlocks/` holds public runtime scripts, shared editors, the preview base class and the URLs that existed before the components. A component that moved a file keeps its URL there, so the folder is served from several projects; a component's new files live under `App_Plugins/AppBlocks.<Name>/`.

### Backoffice screens

Each Settings tab is a `workspaceView` manifest conditioned on `AppBlocks.Workspace`, and companions register views of their own. Management requests go through `umbHttpClient`, so Umbraco handles authentication and the application's base URL. A link into a backoffice section starts from `backofficePath`, exported by `App_Plugins/AppBlocks/api.js`. A repository shares the picker catalogue for 30 seconds for each authentication context.

### Published content lookups

`AppBlockContent.PageAsync`, `AppBlockContent.BlockAsync`, `ReportBlocks.ResolveAsync` and `FormDefinition.ResolveAsync` await published-content lookups. Call `LoadAsync` on a catalogue, a resource registry, a schedule source collection or an `AppBlocksValidator` before using its synchronous members. Controllers, publishing notifications and rendering do this already. A provider of form classes or published data sources may implement `IFormResourceProvider.GetResourcesAsync`.

Saved block values are read through Umbraco's Block Grid, Block List and Single Block converters. A form's Form Interface uses Umbraco's Single Block editor and resolves to one `BlockListItem`.

## Common changes

### Change a block definition

1. Find the definition by alias in the owning project’s `Schema/ContentTypes/` or `Schema/DataTypes/`. The package is the component that owns the block, such as `AppBlocks.BasicFormComponents` for `appText`. Keep existing keys. For a new property on a field block, use the neighboring property's data type and tab as a guide. For a new `suffix` property on `appText`, for example, derive the key with `BlockDefinitionKeys.Key("appText:suffix")`.
2. For a new block, register its `IAppBlockPlugin` and preview entry in the owning component and add it to the appropriate Block Grid or Block List data type.
3. For a field setting, read it in the field pack's view, such as `src/AppBlocks/Views/Partials/ApplicationBlocks/BasicField.cshtml`, and draw it in the pack's `block-preview.js`. A setting every field shares, such as `hidden` or `width`, goes in `AppBlockField.cs` and the frame in `src/AppBlocks/Views/Partials/ApplicationBlocks/Block.cshtml`. When publishing needs to enforce a constraint on it, check it in the block's `Validate`; when the form engine must act on it, answer through the block's `IAppFieldBlock` members. Update `runtime.css` if its presentation changes.
4. Run `SchemaCheckTests` for snapshot drift, `PackageSchemaTests` for definition keys, `BlockConditionSchemaTests` for condition properties and `BlockPreviewTests` for the preview alias table. Exercise the changed output with the component's rendering test, such as `BasicFieldRenderingTests` or `ColorPickerTests`. Check the actual preview, tab order and feature guide by hand.
5. Build and restart the demo. Startup applies the changed package definitions.

### Add an application setting

1. Put the property and its default on the feature's options class. Follow `TabularOptions.cs` and its binding in `TabularExtensions.cs`. Read the bound option in the operation that enforces it.
2. Document the full key, units, default and effect in the settings table in `docs/site-integration.md` and in `src/AppBlocks/SettingsSchema/appsettings-schema.AppBlocks.json`. Update the feature guide when users can encounter the limit.
3. For new runtime UI text, add the ID and English string to `ApplicationBlocks/runtime-text.js`, its French translation to `Localisation/fr.json` and its row to `docs/localisation.md`. `LocalisationTests` checks the IDs, text and placeholders.
4. Set the key through `BlockSite.BootAsync(configure: builder => builder.Configuration["AppBlocks:Tabular:MaxRows"] = "2")` in a feature test. Exercise both sides of the limit through the feature. Add new options classes to `SettingsSchemaTests`. Run `SettingsSchemaTests` in `tests/AppBlocks.Site.Tests` to check every bound setting against the schema and guide.

### Add an endpoint and its Testing client

1. Map the route beside the feature's other endpoints. For a form write, follow `FormEndpoints` for admission, antiforgery, definition version and master/detail checks. Send the operation through `FormSubmissionService` for validation, processors and persistence.
2. Add the corresponding method to the feature client in `src/AppBlocks.Testing/`. Reuse its URL and request helpers so the path base, API root, cookies and tokens follow the same protocol. Document the method in the Testing README.
3. Exercise success and refusal through that client in the feature's HTTP tests. `FormEndpointHttpTests` shows checks on the HTTP contract. For form and tabular endpoints, add the new client call to `ClientEndpointCoverage` in `components/TabularFormComponent/tests`. `TabularHttpTests` compares the client verbs and paths with the mapped endpoints.
4. If the browser calls the endpoint, update the corresponding module, under `ApplicationBlocks/` or in the component that owns the block, and its browser fixture under `tests/ui/` or `components/<Name>/tests/ui/`. Check the rendered action and its backoffice preview. For new action labels, follow the definition and localisation steps above.

## Who owns the definitions

Each package project’s `Schema/` folder defines its current element types, data types and document types. Core owns the default block definitions, including `appSelect`. Each plugin owns the element types for its optional blocks. A node type that a service reads as stored configuration stays with that service: data sources, lists of values and API endpoints with `AppBlocks`, report definitions with `AppBlocks.InteractiveReports`, paper reports with `AppBlocks.Documents`. A definition that moved to another package keeps its key and alias. Startup installs missing definitions through Umbraco’s package importer. On each boot the package repairs differences from its definitions, including backoffice edits.

### Definitions a new version changes

Each registered component supplies its definitions. During Umbraco startup, AppBlocks installs and repairs the registered data types first, then the document and element types that use them. Backoffice edits to a package-owned definition are overwritten on the next start. Editing a content item that uses the definition is ordinary site editing. Its values are preserved by property alias, except when a package removes a property.

**Settings → AppBlocks → Definitions** lists the installed packages and their definitions. **Reinstall** reapplies all their definitions. `SchemaInstaller.UpdateAsync` checks them and repairs differences in place. The installer reapplies registered block allowances when it repairs a Block Grid or Block List.

Give the properties of one tab different sort orders. Umbraco renumbers properties that share one each time it reads the type, so AppBlocks numbers them in the file's order, saves the type once and logs which properties to correct. `PackageDefinitions.Problems()` lists the same, so a package's own tests can keep such a definition from shipping:

```csharp
Assert.Empty(new PackageDefinitions(typeof(NoticesComposer).Assembly).Problems());
```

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

The editor uses the core, plugin and component web roots in `jsconfig.json` to resolve imports across packages. Umbraco supplies the backoffice modules at runtime.

| App_Plugins folder | Where the modules run |
| --- | --- |
| `AppBlocks` | Core backoffice settings and Management API helpers. |
| `ApplicationBlocks` | Public block runtime and shared backoffice editors. Plugins and components contribute modules under the same folder when a file kept its URL in a move. Public entry points import browser-safe modules. |
| `DataSourceAuthoring`, `AppBlocks.<Name>` | Feature-specific editors, previews and page scripts. A component's preview module registers its nested previews and framing through `nestedBlockPreviews` and `previewFrames` in `ApplicationBlocks/block-preview.js`. These may import the shared modules by relative path. |

Other repositories import `ApplicationBlocks/block-preview.js`, `preview-model.js`, `data-api.js`, `forms.js` and `account-picker.js` by URL. Keep their exports when changing them, and record a removed export in the changelog.

From the AppBlocks root, run `dotnet build AppBlocks.slnx` to generate the Umbraco manifest schema, then `npm ci` and `npm test` to run the Node tests.

## Public contracts

The SQL layer owns the plan and parameter types shared by the runtime, published data sources and the API. The runtime exposes its inspected plan, expiry and schema revision so these consumers execute the same plan they validated. Published data sources expose the version and plan used by API reads, and the first form-definition failure used by Forms. `DataSourceQueries.QueryOrderedAsync` applies the endpoint’s ordering and row limit while preserving data-source access checks. The unordered `QueryAsync` keeps its existing signature.

Forms uses the Blocks layer’s tree traversal, condition classification and read-only checks for both rendering and validation. A component's block implements `IAppBlockPlugin`, and a field block `IAppFieldBlock`, both in Abstractions; the form engine, the validator and `Block.cshtml` ask the registered blocks rather than lists of aliases. The field packs' views take `AppFieldControl` from Forms. PeoplePickerFormComponent uses path authorization and form access before doing an account lookup. ScheduleFormComponent reuses the block link-template parser. Attachments uses the database layer’s script and schema-history services. Its pending upload check reads `FormDefinition.IsSubmissionGuarded`, which asks the installed submission gates about the caller’s visible form. Code uses the data-source runtime’s connection, dialect and policy interfaces. The reports plugin uses `BlockValueSets` to compare the drafted and published values of report blocks.

| Providing layer | Members used across the boundary | Consumer |
| --- | --- | --- |
| Databases | `ConnectionRegistry.AddApplicationConnectionFactory`, `DatabaseProviderError.Describe`, `ApplicationDatabase.SchemaRevision` | Core service registration, health diagnostics and data-source plan invalidation |
| Identity | `MemberAccountTicket.Configure`, `AppBlocksAuthorization.Add`, `MapAntiforgeryToken` | Core cookie, authorization and endpoint setup |
| Sql | `ReadAccess`, `ValidateAccess`, `Unquote`, Oracle’s `WithReturning` | Definition validation and data-source execution |
| DataSources and Published | `Plan`, `PlanEntry`, `Inspect`, `Now`, `ChoiceValue`, `PlanOf`, `SourceVersion`, `FirstFormFailure` | Published-source preview, list lookups, API reads and form diagnostics |
| Blocks | `Children`, `PathTo`, `ConditionAlias`, `ConstantResult`, `VariesByRequest`, `ReadOnlyOnPathAsync`, `IsComparison`, `Compare`, `BlockTypeAliasesManifest` | Form visibility, validation, page rendering and backoffice composition |
| Forms, TabularFormComponent and Api | `ReadOnlyFields`, `AddApplicationForms`, `AddTabular`, `MapApplicationForms`, `MapTabular`, `AddApiEndpoints`, `MapApiEndpoints` | Core Razor views and startup |
| Forms | `IFormDetailHandler`, `FormDetail` | `FormSubmissionService` prepares and commits the detail batches. `TabularDetailHandler` supplies their row checks, audit and response. |
| Forms and Blocks | `AppBlockView.CultureQuery`, `AppBlockView.Heading`, `AppPageAssets.Module`, `AppPageAssets.Stylesheet` | Block presenters build culture-aware URLs and headings. The Interactive Report view declares the assets needed to render reports on a page or in a refreshed panel. |
| InteractiveReports | `IReportBlockSource`, `ReadSourceReport`, `DataSourceReportParameters.From` | The report store, row-access service and administration controller find page reports through `PublishedReportBlocks`. The component and preview controller share source compilation. |
| Abstractions and Forms | `IAppBlockPlugin`, `IAppFieldBlock`, `AppBlockSettings`, `AppFieldControl`, `AppBlockValidation`, `AppFormValidation` | Components' block classes and views |

Each library records its public surface in `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt`. Review analyzer additions and removals alongside the change. Before 1.0, a site-implemented interface may gain a member. Prefer a default implementation and add the upgrade note under `Unreleased` in [the changelog](../CHANGELOG.md).

Before releasing, rename the `Unreleased` heading to the exact package version. Start a fresh `Unreleased` section for subsequent changes. The release workflow takes the version's section, falls back to `Unreleased` if needed, and appends any `Release-Note` commit trailers.
