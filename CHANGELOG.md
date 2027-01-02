# Changelog

## 0.2.0-alpha.1

- AppBlocks needs Umbraco 19 and .NET 11. Sites on Umbraco 18 stay on 0.1.0-alpha.15.
- **Keep `<CompressionEnabled>false</CompressionEnabled>` in the site's project**, where Umbraco's template puts it. Without it the .NET 11 SDK stops the build at Umbraco's own backoffice files: *Endpoints not found for related asset*.
- Umbraco's own upgrade moves the *AppBlocks: Browser autofill* data type to its single dropdown and rewrites the limits of *Application: Field width* and the Forms container. AppBlocks ships them in that form, so its startup check changes nothing.
- Umbraco 19 checks the blocks in a page when it publishes the page. A page that leaves out a mandatory setting, such as the heading of a fieldset, or holds a choice its list does not offer is refused until an editor corrects it. The published version stays up meanwhile.
- **Give each page block keys of its own.** Umbraco 19 keeps the values of a block by its key, so two pages that share a key show each other's values, conditions included. Umbraco gives a copied page new keys. Code that builds several pages with `AppBlockValues` must use different `id` values for each.
- `AntiSpamGate` takes Umbraco's `IPreviewSessionService` in place of `IPreviewService`. A preview skips the anti-spam check only for an editor whose backoffice sign-in comes with the request.
- .NET 11 turns a floating-point number into the decimal of its exact binary value: 0.1 becomes 0.1000000000000000055511151231. AppBlocks keeps showing the number that was stored. **Check your own C# classes** for `Convert.ToDecimal` or a cast on a floating-point column. In a class that the Code plugin generated, change the `"number"` line of `Show` to `"number" => value is double or float ? decimal.Parse(((IFormattable)value).ToString(value is float ? "G7" : "G15", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture) : Convert.ToDecimal(value, CultureInfo.InvariantCulture),`.
- The reports plugin moves to InteractiveReports 1.3.1, whose exports round floating-point columns on .NET 11 as before.

## Up to 0.1.0-alpha.15

### Consolidated packages

`AurorisNet.Umbraco.AppBlocks` contains the database, SQL, identity, definitions, data-source, form, block and API implementations. It also includes the default fields, content, layout, tabular and conditional components. Sites can remove direct references to the former internal-layer and default component packages. Recompile consumers against the new assemblies. Existing namespaces, Umbraco definition keys and aliases, view paths and browser asset URLs are preserved.

Each optional plugin now includes its own blocks. The following names use the package prefix `AurorisNet.Umbraco.AppBlocks.`.

| Former component package | Package to reference |
|---|---|
| `PeoplePickerFormComponent` | `AccountPickers` |
| `AntiSpamFormComponent` | `AntiSpam` |
| `AttachmentsFormComponent` | `Attachments` |
| `InteractiveReportsFormComponent`, `GroupPickerDataTypeComponent` | `InteractiveReports` |
| `Schedules` | `ScheduleFormComponent` |

`Abstractions`, `Testing`, `Documents`, `Code` and `ScheduleFormComponent` remain separate packages.

### SQL builder and editor

- Added `AurorisNet.Umbraco.AppBlocks.Sql`, an optional package. [Settings → AppBlocks → SQL](plugins/Sql/src/README.md) builds queries on a diagram and runs typed SQL, on any of the site's connections. Umbraco Administrators, `appBlocksAdministrator` and groups listed in `AppBlocks:AdministratorGroups` can use it, and it can run any statement the connection's account may run. A query can be saved as a SQL data source, a view or, with the Code plugin, a table-valued function.
- With that package installed, the fields that take a query have a **Build** button that opens it in the builder. The inline SQL of lists of values and report definitions uses a new property editor, `AppBlocks.SqlText`, and data type, *AppBlocks: SQL*. Stored values stay as they are.
- The builder and editor have not been tried on an Oracle database yet.
- `SqlDialect.CheckRowSource` is public.

### Procedures and C#

- Upgrade core, Code and Interactive Reports together. [Procedures](docs/procedures.md) can serve GET or POST and supply data source operations. The native SQL data source supports create-only submissions. The Testing package adds `ProceduresClient`.
- **Review Production before upgrading.** Sites now supply Roslyn. With a usable compiler, existing C# files can execute in every environment. Set `AppBlocks:Code:CSharp=false` before deploying to keep them disabled. Explicit `AppBlocks:EnableRuntimeCompilation=false` still works when the new setting is absent. Read-only mode blocks editing and Test while allowing existing code to execute.
- **Review administrator groups.** Umbraco Administrators, `appBlocksAdministrator` and groups listed in `AppBlocks:AdministratorGroups` can now edit C# and deploy procedures. Both management APIs use the shared administrator policy without a separate Settings section requirement.
- Unknown API paths now return 404 regardless of method. A known path with the wrong method returns 405 with the supported methods in `Allow`.
- New procedures default to a signed-in GET route. Removing the route preserves the caller rule. Internal procedures can explicitly defer to the data source. Methods returning `IResult` are limited to HTTP.
- C# registration saves edits and checks for concurrent file changes. A failed build cannot attach new caller rules or routes to older code.
- An access policy in the C# folder that is not compiled or cannot be constructed now refuses every operation it would govern, with an error in the log, the section and the health check. Before, data sources ran without it. An existing site whose folder holds such a policy and does not compile, or that turns the compiler off, refuses its data sources until that is corrected. See [Access policies that cannot run](plugins/Code/src/README.md#access-policies-that-cannot-run).
- A procedure that fails unexpectedly is logged with the database's error number or state and its stack trace. The message text, which can quote data, is logged at the Debug level.
- Overwrite verifies the current database target, including collisions on first deployment. Reconcile changed routines before renaming. PostgreSQL shows the old and proposed signatures before recreating a routine.
- Raised the minimum `Microsoft.Bcl.Cryptography` version to 10.0.16 for [GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg).

**Public members added, changed or removed.**

- `FormDetailSubmission.Changes` takes a list of `FormRowChange` in Forms. The Tabular endpoint's `TabularChange` derives from it, so a caller can submit the same rows alone or with their parent record.
- The Layout component now interprets authored column splits and region settings. Removed its former helpers from `AppBlockLayout` (`AreaSpans`, `IsTwoColumns`, `Modifier`, `Split`, `SplitAlias` and `CollapsibleAlias`).
- Added `IAccountPickerScope` and `UmbracoAccountScope`. `IAccountPickerProvider.SearchAsync` and `ResolveAsync` take an `IAccountPickerScope` in place of an `AccountPickerDefinition`. Added `AccountPickerSettings.Scope(Guid, Guid)`, which a settings type that is its own scope answers with itself.
- Added `AntiSpamServices`. The constructors of `AntiSpamSettingsController` and `AntiSpamCatalogue` take it.
- `ManagedReportCompiler` and `ReportBlocks.TargetRelationship` are public.
- Added `IAppBlockPlugin.RequiresGridAllowance`, true by default. The blocks of the default packs answer false: a form renders them where they were saved, as it did when they were the core's.
- Added `IAppFieldBlock`, the contract of a block that binds one resource field, with `Accepts`, `Writes`, `OffersChoices`, `StoresMultipleValues`, `AllowsFreeText`, `Check`, `Kind` and `ValueKind`, and `AppBlockSettings`, which reads a block's properties from a published element or a draft block value. Added `AppFieldControl`, the model a field block's view receives from the form's frame. Field views that used to assign `LabelFor` must move that decision to `IAppFieldBlock.PrepareControl`. The default target is the field id.
- Added `AddBasicFormComponents`, `AddBasicListFormComponents` and the `Blocks` list of each, for a validator or form built without a site.
- Removed `AppBlocksValidator.Compatible`. Ask the registered `IAppFieldBlock` for the alias with `Accepts`.
- Removed `AppBlockField.UsesChoices`, `AllowsFreeText`, `StoresMultipleValues` and `MaxOptions`. The field blocks answer the first three through `IAppFieldBlock`. `AppBlockField.IsHidden` and `Width` read the `hidden` and `width` properties of any block, and `AppBlockLayout.OccupiesCell` asks the block's plugin, which for a hidden field answers false. `BlockDefinitionKeys.FieldAliases` stays as the list of shipped field aliases; the engine no longer consults it.
- A form and the validator know the field blocks only through their registered `IAppFieldBlock`. Code that builds an `AppBlocksValidator` or calls `FormDefinition.ResolveAsync` with its own list of plugins includes the default packs' blocks.

**Browser modules.**

- `ApplicationBlocks/block-preview.js` exports `previewFrames`, through which a pack's preview frames its blocks. `ApplicationBlocks/preview-model.js` no longer exports `codeSize`, `fieldTypes` or `fieldPreview`; `fieldFrame(content, input)` draws a field's frame around the control a pack draws.
- `ApplicationBlocks/forms.js` imports no field module. A field's control registers through `registerFormPart` as a part that names its field (`FieldControl` in `contracts.js`), and `formPartsFor` returns the form's parts as `all`. `mountFieldRules` takes the form, its fields, a function from a field to its control, and the value reader.
- `mountColor` moved from `ApplicationBlocks/field-controls.js` to `App_Plugins/AppBlocks.BasicFormComponents/color-field.js`. The field views write the tags of their packs' page scripts: `color-field.js`, `display-link.js` and `email-link.js` of the basic pack, `shuttle-field.js` and `search-select-field.js` of the list pack. A page that renders a field's markup by hand loads that script.

### Installing the plugin packages

- The `AurorisNet.Umbraco.AppBlocks` package brings in all ten supporting layers and the default packs. Sites using attachments, schedules, anti-spam, account pickers, interactive reports or the C# editor install the component or plugin in the table above, at the same version as the core. Install them before starting the upgraded site so their definitions and submission checks are available.
- A published form that depends on a missing block's component refuses reads and submissions. Install the component, or remove the control and republish the form.
- Recompile integrations that reference moved types. Namespaces and the main project path are preserved. Source references to InteractiveReports and Documents now point to `plugins/<Name>/src/AppBlocks.<Name>.csproj`.
- `AppBlocksBuilder.AddApplicationDatabase` keeps fluent registration. Code calling the static `ApplicationDatabase.AddApplicationDatabase` method directly passes a `ConnectionRegistry`. When constructing layer services explicitly, supply the connection, definition or key-segment registry their constructor requests.
- Use `form.BlocksOf("appAntiSpam")` in place of `FormDefinition.AntiSpam`. `BlocksOf(alias)` returns the matching blocks visible to the current caller. Submission gates implement `IFormSubmissionGate`. Duplicate Anti-spam block errors now appear before duplicate field, field rule, parent form and link errors.
- List-of-values submission validation is now `FormChoices.ValidateAsync`. Form-specific condition checks are extension methods in `AurorisNet.AppBlocks.Forms`. Hosts that construct the registries and validators directly can use their new constructor signatures or resolve them through DI.
- The attachment SQL is shipped by `AppBlocks.Attachments`. Existing databases keep their `AppBlocks:Attachments/Schema` history. Each installed component contributes its block to the Forms container grid.

### SQL planner contracts

`AppBlocks.Sql` publishes `SqlTemplate`, `SqlParameters`, `SqlUse`, `TypedValue`, `DataSourcePlan`, `DataSourcePlanner`, `PlanColumn`, `InsertValue`, `FieldValues`, `BindVariableValues` and `SqlPreviewTrace`. These contracts serve the layers that validate and execute queries and may evolve with those layers before 1.0.

### Fixes and behaviour changes

**Browser and views.**

- Searchable select and Shuttle load their scripts again: their views named files that did not exist. The Shuttle's two lists are named for screen readers.
- Rendered blocks carry no style attributes, so they work under a nonce-based Content Security Policy. Schedule bars with nothing to open are no longer tab stops. See [Content Security Policy](docs/site-integration.md#content-security-policy).
- Forms show client-side check failures in the accessible error summary with inline messages, never take focus on page load, and ignore stale responses. Tabular rows name their cells and buttons by row, with four new texts (`deleteRowNumber`, `undoDeleteRowNumber`, `rowMarkedDeleted`, `cellInRow`). `runtime.js` exports `mount(root)` for markup added after the page loads.
- A form and a tabular form word their own checks (required, too long, out of range, incomplete) in the page's language. Before, they showed the browser's wording, which is in the language of its interface, so a French page in an English browser said "Please fill out this field." There are 11 new texts. See [Localisation](docs/localisation.md#browser-runtime-texts).
- A Text box has a **Browser autofill** setting for the visitor's own name, email address, telephone and address. See [Browser autofill](docs/fields.md#browser-autofill).
- An Interactive Report block may span 12, 8, 6 or 4 columns of the Forms container, as Rich text does; 12 stays the default.
- Schedules bind `:PARAM.before`, the day after the last day shown. Use `START < :PARAM.before` where the start column holds a time of day.

**Saving and data sources.**

- On SQLite, `ApplicationDatabase.CreateCommand` and `AddParameter` write date-times as `yyyy-MM-dd HH:mm:ss[.fffffff]` in UTC with trailing zeros removed, the form data source writes and Interactive Reports' parameters use, instead of always three fraction digits. A stamp at the same instant as a cutoff now compares equal as text. Stored stamps are not rewritten. A backing class's `:ARG.` value that is a `DateTimeOffset` binds on SQLite as a date-time field writes it, in the data source's convention, instead of as text with its offset; generated C# writes SQLite date-times in the same form.
- A master/detail save refuses a detail block that the saved record makes read-only before anything commits, and a new detail row is held to its parent record. Tabular saves inside an Anti-spam-protected form are checked.
- Umbraco's audit log records who added, changed or tested a connection, ran the test of a data source or an API endpoint, saved anti-spam keys, set the time zone, or reinstalled or uninstalled the definitions. Entries hold no connection string, key, SQL or value. See [Logging](docs/site-integration.md#logging).
- The backoffice catalogue shows data source SQL and connection names only to administrators.
- A provider conversion error is answered with 422 and logged with the data source. An Oracle `NUMBER` of more than 28 significant digits is now answered as a refused read on forms, previews, lists, schedules and API endpoints. The first fix caught the wrong exception type. On Oracle, convert a `:PARAM.` value with `TO_DATE` or `TO_TIMESTAMP` before comparing it with a date column (see [Business rules](docs/business-rules.md)).
- A custom `UPDATE` or `DELETE` that changes no row is answered as a conflict (409).
- An unavailable data source no longer holds up requests every five seconds. It is retried in the background with back-off, and its outage is logged when it starts, every five minutes and at recovery. List fields read only the lists a page uses, and a failed catalogue load is retried. A list field whose choices fail to load logs the reason.
- A disposable policy registered with `AddDataSourcePolicy` is disposed with its scope.
- SQL Server row sources that start with `WITH` or sort with `ORDER BY` get a plain publishing error. SQLite and Oracle comments no longer nest when checking for a single statement. SQLite refuses fractions for integer columns. PostgreSQL `timetz` columns load. List choices spell dates as their fields do.
- **Load earlier entries** works on a history whose row restriction ends in a comment. Before, the earlier page was refused with a syntax error.
- A tabular form and a schedule tell a visitor only that their data is not available, in the page's language, and the log has the reason. Before, they showed the data source's own problem, which can quote the database driver. The text `rowsUnavailable` replaces `rowsSourceUnavailable`.
- The Schedule block's messages about missing, refused or unreadable data are translated, with seven new texts. See [Localisation](docs/localisation.md#server-rendered-texts).
- SQLite connections have functions and a collation for languages with accents: `appblocks_fold` for matching, `appblocks_lower` and `appblocks_upper` for showing, and `APPBLOCKS_TEXT` for sorting. An API endpoint's **Order by** now puts `École` between `abri` and `Etat-major` on SQLite instead of after `Zoo`. The order is French (Canada) unless `AppBlocks:SqliteSortCulture` names another culture. SQLite's own `lower` and `upper` are unchanged. See [Text on SQLite](docs/connections.md#text-on-sqlite).
- A form class can set `RemembersCreates`, and a create sent again after a lost answer then returns the first record instead of making a second, as it does for a SQL data source. Off by default. See [Create receipts](docs/business-rules.md#create-receipts).
- A form can save and delete a record whose key holds a `/`, such as `1000-1/2`. Before, the form looked for `1000-1%2F2` and answered 404.

**Health Check.**

- The AppBlocks health check warns about load-balanced servers, missing definitions and an unwritable `AppBlocks:DataRoot`. An Anonymous access line lists the forms, blocks and API endpoints reachable without signing in. A removed-attachments line offers a purge, and Documents reports its Pressroom settings and reachability. Contributors can set each line's severity and offer actions through `IAppBlocksHealthReporter`. See [Health check](docs/site-integration.md#health-check).

**PostgreSQL.**

- A `:PARAM.` value takes its type from the column it is compared with, so comparisons with integer, timestamp and other non-text columns work, and `(:PARAM.x IS NULL OR ...)` publishes.

**Attachments.**

- Umbraco's audit log records each purge of removed files, whether it was run from the health check or through the management API.
- Removed files keep their space until an administrator purges them, and now count against a second limit, `Attachments:MaxStoredBytesPerOwner`, which is twice `Attachments:MaxTotalBytesPerOwner` unless set. Before, uploading and removing in turn could fill the database. The [settings guide](docs/site-integration.md#file-types) recommends an `Attachments:AllowedExtensions` list.
- Every message an Attachments block or an account picker shows a visitor is translated, and a site can reword it. These were English on every page: a refused change, missing or unavailable file storage, the anonymous upload limit, the words shown in place of an account name, and what a picker's search refuses.
- Deleting a record through a form deletes its attachment links.

- Uploads and downloads stream on SQLite and SQL Server, and make one copy instead of two on PostgreSQL and Oracle. A cancelled open no longer leaks a connection. Attachments storage works on Oracle 12c and newer again: its bind variables used names Oracle reserves.
- Pending expiry runs at most once a minute for each process and deletes in batches. The quota lock no longer spans the blob write.
- A too-large body is answered with 413 and a broken one with 400.
- Rename and remove ask in an in-page dialog and keep keyboard focus, with two new texts (`fileRemoved`, `fileNoLongerListed`). The Uppy stylesheet carries the page nonce, and a failed load is retried.

**Interactive Reports.**

- The log names who exported or printed a report, and Umbraco's audit log records each change of a saved report's owner.
- `AppBlocks:RateLimitPolicy` now covers the website's report queries, saved views, downloads and printing, and paper reports. A site that set a tight limit for forms should check it against a page with reports: each report sends several requests as it opens.
- A report whose **Empty message** is blank shows the viewer's own message, “No data found”, in the page's language. It used to show an empty row.
- Interactive Reports no longer changes cached report definitions in place, keeps the lifetime a site registers its stores with, shares one saved-view check between concurrent requests, reads a report block's values in the request culture, and opens a report with an invalid starting view on its default view.
- A printed report's "Data through" line shows the cutoff on the same clock as the parameter bar, using the offset Interactive Reports 1.2.0 sends with each result. Before, a report zone the server could not find, such as the Windows zone `Alberta Standard Time` on a server whose .NET has no mapping for it, printed the cutoff in UTC but labeled it with that zone's name. A print that still has no offset and an unknown zone now says UTC.
- The InteractiveReports plugin requires InteractiveReports 1.3.0, which takes report periods and cutoffs from .NET's own time-zone rules. On SQLite, searching for an accented name as it is written finds it: `École` used to find only `école primaire`. An expression in a filter or computed column may nest 64 levels, and each `OR`, `AND` or `+` in a chain counts as one; use `IN_LIST` for a long list of values.
- Reports offer an Excel download beside CSV and HTML. Downloaded and printed reports are in the page's language, English or Canadian French.
- On SQLite, a report's search ignores case and accents, and accented letters sort in language order: `ecole` finds `École`, which sorts under E.
- Rows with equal sort values keep one order from page to page when the data source has key columns or the report block a record key column.
- **Controls** on a report accepts a minus sign to hide a control and leave the others: `-download`. The server refuses what is hidden. `-help` hides the viewer's Help button.

**Documents.**

- Umbraco's audit log records who saved or deleted a Pressroom configuration.
- The Documents plugin requires Pressroom.Client 1.6.2. When the printers cannot be loaded, its settings screen still says that Pressroom refused the API key for a 401 or 403, and now says when Pressroom answered with a server error.

**Definitions and installation.**

- Schema reconciliation logs removed properties and alias clashes as warnings. Uninstall is no longer blocked by a plain-HTML rich text value.
- A package definition whose properties share a sort order is saved once. Before, it was saved again at every start, which cleared caches and rebuilt the generated models while visitors waited. The log names the properties to number, and `PackageDefinitions.Problems()` lets a package's tests check its definitions.
- SQL publishing is refused when the access policy is not registered. More credential forms are redacted from provider errors.

### Earlier changes in this release

- Member account keys now use the member’s GUID key in `:USER_KEY`, account pickers, saved-view owners and report administrators. Convert stored numeric member keys before upgrading.
- `InteractiveReport:IdentityClaim` now defaults to `urn:appblocks:account-key`.
- Removed `SchemaInstaller.ContentUpgrades`, `ContentStepRunner`, and the associated step and result types. Applications supply page changes through their own release process. `ContentPatcher` remains available for changes that preserve editor drafts.

- The package namespaces now start with `AurorisNet.AppBlocks`. See the [namespace migration guide](docs/site-integration.md#migrating-c-namespaces).
- Register form classes, policies and bind variables explicitly. The assembly-scanning helpers have been removed. Plugins that install Umbraco definitions register `PackageDefinitions` for their assembly. This replaces `AppBlocksPackagePlan` and `InstallPackageDefinitions`.
- Form classes may expose a stable `IFormResource.ResourceKey`. The default is null. The default provider now resolves every form class that supplies a key. Form results accept successful and error HTTP statuses.
- Update `Views/_ViewImports.cshtml` in hosts that keep their own copy and update source files in the site's C# code folder before the first start. Recompile the folder and check its data source policies before opening the site.
- Use `AddAppBlocks` and each installed plugin’s composer to register features. Their Umbraco pipeline filters map the endpoints.
- Startup now rejects out-of-range option values, duplicate form aliases or resource keys, and unknown field kinds. Correct the setting or form class named in the startup error.
- Pass the form alias with its exact case to `AddFormValidation` so the validation runs for that form.
- Report, download and paper-report URLs now follow `AppBlocks:ApiRoot`. Sites that changed the API root must update callers that use paths beginning with `/api`.
- When an application schema supplies SQL for other dialects only, opening it for the connection's dialect now fails. Supply that dialect's scripts before deploying.
- Reinstall restores a renamed package content type's alias when available. If a site type already owns the alias, it keeps it and the installer reports the conflict.
- Update log filters to the `AurorisNet.AppBlocks` prefix. Form, tabular, attachment and print operations use `ApplicationForms`, `ApplicationTabular`, `ApplicationAttachments` and `ReportPrinting` under that prefix.
- Visitor validation and report notices use the site's text sources and shipped English and French. Settings schema completion uses Umbraco's project schema.
