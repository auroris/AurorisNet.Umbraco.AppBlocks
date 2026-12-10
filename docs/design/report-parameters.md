# Plan: report parameters in AppBlocks

Interactive Reports (IR) now has report parameters: values a reader chooses in a parameter bar, which the server binds into the base SQL, with one cutoff (`asOf`) shared by a summary report and the reports that follow it. The feature is on IR `main` (0d3a44e) and is not yet released; AppBlocks references IR 1.0.8. The specification is `docs/design/PARAMETERS.md` in the IR repository, with WP-16 to WP-18. One more IR package, WP-19, adds epoch-second bindings and settles the Oracle session zone before IR releases. This plan wires parameters into AppBlocks so that the RDAO Service Portal's reporting page becomes configuration: one summary report with the parameter bar, plus download-only reports that follow it.

- **IR dependency (R1).** Build against IR source until IR releases, then reference the release.
- **Report bind variables (R2).** Data source SQL names IR's bindings as `:REPORT.name`.
- **Declaring parameters (R3).** On the Interactive Report block, with lists of values for choices and the site time zone.
- **Followers and download-only (R4).** Two block settings, and a mount order that IR needs.
- **Saved views, refreshes and printing (R5).** What changes for a report with parameters.

The owner decided D1 to D9 on 2026-12-10, adopting the review's recommendations. They are recorded under **Decisions** and applied throughout.

AppBlocks keeps no backward compatibility before 1.0.0: no migrations or fallbacks for older content, saved views or starting views. Nothing in this plan composes mail. Email belongs only to the Email link block.

## Not in this plan

- **IR's own changes.** WP-19 in the IR repository adds `asOfSeconds`, `nameStartSeconds` and `nameEndSeconds`, restores or documents the Oracle session zone, and corrects `PARAMETERS.md` and `EMBEDDING.md`. Two IR changes are possible later and unmeasured: a follower that listens for `ir-parameters` on the document instead of looking up its source once, which would let R4's mount ordering go, and binding instants as `datetime2` on SQL Server.
- **Lists of values on report definition nodes.** A node's **Report options (JSON)** already takes IR's `parameters` with fixed `choices` (R3). The RDAO page uses blocks.
- **Parameter values from the page address.** IR leaves them out of scope. `:PARAM.` keeps its meaning.
- **Choices for number or date parameters, several values in one parameter, or parameters that depend on each other.** IR does not have them.
- **Suggestion lists for free-text parameters**, such as the RDAO page's directory units in a `datalist`.
- Extra header rows in CSV or HTML downloads.
- **A row limit setting for report blocks.** A download-only block has no row limit (D9). Other block reports keep IR's default `maxRows` of 100,000.
- **Moving the portal's installer-owned data sources into uSync.** This plan changes their SQL where they are.

## The contract AppBlocks builds on

Read from the code on IR `main`, not only the specification, plus WP-19.

- **Definition.** `ReportDefinition.Parameters` is an ordered `Dictionary<string, ReportParameterSpec>`. Each spec has `Type` (`text`, `number`, `date`, `period`), `Label`, `Required`, `Default` (a `JsonElement`) and `Choices` (`{ value, label }`, text only, 1 to 200). `ReportDefinition.TimeZone` is an IANA id, or `UTC`. Without it, the server's local zone applies. IR's JSON reads both from a node's options JSON as it is.
- **Default tokens.** A date takes `today` or `yyyy-MM-dd`. A period takes `thisMonth`, `lastMonth` or `lastQuarter`. A text default is trimmed, and an empty one counts as none.
- **Validation.** `ReportDefinitionCompiler.Compile` runs `ReportParameters.ValidateDefinition`, so `ManagedReportCompiler.CompileManaged` refuses a bad declaration with IR's message, such as `Report 'x': parameters.period.default: invalid default for parameter type`. AppBlocks surfaces these messages and repeats none of IR's checks.
- **Bindings.**
  - A `text`, `number` or `date` parameter binds as `name`.
  - A `period` binds `nameFrom` and `nameTo` (dates), `nameStart` and `nameEnd` (UTC instants), and, after WP-19, `nameStartSeconds` and `nameEndSeconds` (`Int64`, whole seconds since 1970-01-01 UTC, from `ToUnixTimeSeconds()`).
  - Every report with parameters binds `asOf` (a UTC instant) and, after WP-19, `asOfSeconds`.
  - IR binds only the names it finds as `@name` or `:name` in the code of the definition's SQL, matched without regard to case. On Oracle it renames them to `ir_prm_N`. A name it does not bind fails at the database as an unbound parameter.
- **Resolved values.** The schema response carries `parameters` (in order, with the default resolved for the request), `timeZone` and `today`. The query result's `document.parameters` and `document.asOf` are the resolved values. The `ir-parameters` event carries `{ parameters, asOf }`.
- **The cutoff in a resubmitted document.** IR's working document keeps `asOf` until **Apply**. A host that resubmits or restores a document keeps the old cutoff unless it deletes `asOf` (R5).
- **Element.** `parameter-source="id"` and `download-only` are attributes of `<interactive-report>`. A download-only element exports CSV through `download-base`, and only with the `download` control. It is labelled by `report-title`, and it saves no file when the result is cut at `maxRows`.
- **Saved reports.** The server removes `asOf` when it saves, updates or imports a report. A saved report keeps its `parameters`.

What differs from `PARAMETERS.md` and matters here:

1. **`timeZone` is an existing field with a second effect.** It also sets the database session's zone when IR opens a connection: `ALTER SESSION SET TIME_ZONE` on Oracle and `SET TIME ZONE` on PostgreSQL. IR's portable date functions use that zone, so the two effects belong together. An Oracle pool keeps the zone after IR returns the connection. WP-19 restores it on release or documents it. Until then, AppBlocks' own statements on that pool can inherit it. This affects `CURRENT_DATE`, `CURRENT_TIMESTAMP` and `TIMESTAMP WITH LOCAL TIME ZONE`, but not `:NOW`, `:NOW_UTC` or `SYSDATE`.
2. **IR needs an IANA id or `UTC`.** It refuses Windows ids (`HasIanaId`). AppBlocks' site zone already refuses non-IANA ids, so the two agree.
3. **A definition's `defaultState` may carry `parameters` and `asOf`.** IR keeps an earlier `asOf`, so a starting view with `asOf` would freeze the report at that moment. R3 refuses it.
4. **The follower looks up its source once, with `ownerDocument.getElementById`, when it loads.** The source need only be in the document, not loaded. AppBlocks mounts each report from a `<template>` asynchronously, so R4 puts a source in the document before its followers load.
5. **Instants on SQLite.** IR binds them as Microsoft.Data.Sqlite's `DateTime` text, `yyyy-MM-dd HH:mm:ss[.fffffff]` with trailing zeros trimmed. AppBlocks and the RDAO portal store their stamps in the same form, so an exact tie compares equal. They do not compare with the `T…Z` text that `:NOW_UTC` binds on SQLite. A column filled from `:NOW_UTC` and filtered by `:REPORT.periodStart` would be wrong by up to a day.

## R1. Interactive Reports dependency

- **Until IR releases.** Build and test with `-p:UseInteractiveReportsSource=true -p:InteractiveReportsRoot=<checkout of IR main with WP-19>`. The `ProjectReference` items and `InteractiveReports.targets` in `plugins/InteractiveReports/src/AppBlocks.InteractiveReports.csproj` already support this and build IR's browser bundle from that checkout. The browser fixtures read the widget from `INTERACTIVE_REPORTS_ROOT`, or from `../AurorisNet.InteractiveReports`, after `npm ci` and `npm run build:client` there.
- **When IR releases.** Change the three `PackageReference` versions from `1.0.8` to `1.1.0` (D7). NuGet reads a version as a lower bound, so there is no pin.
- **The upgrade brings more than parameters.** IR `main` has 103 commits after 1.0.8, including the Preact client and the visualization redesign, which changed the `chart` composable.
  - The first commit (R1) is the upgrade alone. It fixes what no longer compiles and any fixture or browser test that reads the widget's DOM, and it changes nothing else.
  - It checks each AppBlocks script that reads the widget: `report-print.js`, `report-state.js`, `starting-columns.js` and `block-preview.js`.
  - Saved views that hold a chart from IR 1.0.8 do not open after the upgrade. There is no migration. The guide says so.
- **Merging.** R1 merges alone as soon as IR 1.1.0 is released, so the client rewrite lands apart from the parameters work. The rest merges after it.

## R2. Report bind variables in data source SQL

A block report always reads through a `DataSourceDefinition`: a table, an SQL query or a published data source. Its SQL passes through `SqlTemplate`, which refuses an unknown `:name`. AppBlocks' planner also reads the schema with every variable bound, so IR's own `@name` would fail on SQL Server ("Must declare the scalar variable"). One new bind variable carries IR's names through.

- **`:REPORT.name`.** `name` is one of IR's bind names: a parameter name; a period's `nameFrom`, `nameTo`, `nameStart`, `nameEnd`, `nameStartSeconds` or `nameEndSeconds`; `asOf` or `asOfSeconds`.
  - `BindVariableKind.Report` in `SqlTemplate.cs`, parsed from `REPORT.`. `SqlTemplate.IsIdentifier` already limits the name to letters, digits and underscores.
  - **Where it is allowed.** Only in a row source. A row restriction, custom statement, handler or field default that uses it is refused: "{label} cannot use :REPORT.{name}: report parameters bind only in a row source." A row restriction must not depend on a value the reader controls, and the others never run inside a report.
  - **In the report.** `DataSourceReadQuery.Build` renders it as the dialect's own marker with the bare name (`plan.Dialect.Marker(name)`), `@periodStart` or `:periodStart`, and adds no AppBlocks parameter. IR then binds it. `SqlTemplate.Render` takes an optional marker function for this. `DataSourceReadQuery` only builds the SQL handed to IR (`Preview` and `Bind`), so the marker never reaches a command AppBlocks runs itself.
  - **Everywhere else** it binds NULL: the planner's schema read, forms, Tabular, lists of values and API endpoints. The same data source then still reads outside a report, as `:APP.` does without a provider.
- **Names a data source uses.** `DataSourceDefinition` gains `ReportNames`, the `:REPORT.` names of its row source, beside the existing `:APP.` names.
- **Inline SQL on a report definition node** is IR SQL and does not pass through `SqlTemplate`. It uses IR's placeholders directly, `@periodStart` or `:periodStart`, as `docs/interactive-reports.md` will say.

## R3. Declaring parameters

### On the block

- **The property.** The Interactive Report block (`appReport`) gains **Parameters** (`parameters`, Configuration tab), a Block List of a new element type, **Report parameter** (`appReportParameter`) (D1). The data type is **Application: Report parameters**, and it allows only that element. The order of the list is the order of the bar.
- **The element's properties.**

  | Property | Alias | Editor | Meaning |
  |---|---|---|---|
  | Name | `name` | Text box | IR's parameter name. The SQL uses `:REPORT.name`, and for a period `:REPORT.nameFrom`, `nameTo`, `nameStart`, `nameEnd`, `nameStartSeconds` and `nameEndSeconds`. |
  | Type | `type` | Radio list: Text, Number, Date, Period | IR's `type`. |
  | Label | `label` | Text box | The field's label in the bar. |
  | Required | `required` | True/false | IR's `required`. |
  | Default | `defaultValue` | Text box | Text: the text. Number: a number, such as `12.5`. Date: `today` or `2026-12-01`. Period: `thisMonth`, `lastMonth` or `lastQuarter`. |
  | List of values | `listOfValues` | The existing **Application: List of values** picker | Text only. Fills `choices`. |

- **Building the definition.** `ReportParameterDeclarations` (new, in the plugin) reads the Block List into `Dictionary<string, ReportParameterSpec>`. A Number default becomes a JSON number. Other defaults stay JSON strings. The same code serves publishing, each request and the backoffice preview.
- **Choices from a list of values.** For each request on a report that shows the bar, `PublishedReportBlocks.Find` asks `ListOfValuesService.ChoicesAsync` with the caller's `FormExecutionContext`, as a select field does.
  - **Normalising.** Each value is trimmed. Empty values are skipped, and values repeated after trimming are dropped. A blank label takes the value. IR trims a submitted value before it compares it, so an untrimmed `char(n)` code could otherwise never be chosen.
  - **No rows**, or **more rows than the list's Maximum rows**: `choices` is left off, so the bar shows a text input. The second case is logged once per block. IR refuses an empty `choices`, and a new site has no rows yet.
  - **A list that fails**, or one with a value longer than 200 characters: `Find` answers no report, logged once per block with the list and the reason. The reader sees IR's error banner.
  - **A follower loads no choices** (D2). It shows no bar, and a choice is a filter value, not a permission, so IR's check of the copied value is not needed there. Nine schema requests at page load then run four list queries, not thirty-six.
- **The time zone.** For a report with parameters, `Find` sets `TimeZone` to `SiteTimeZoneStore.SiteTimeZone?.Id`. Without a site zone it leaves it unset, and IR uses the server's zone. It is set on each request, so a change on **Settings → AppBlocks → Time zone** applies at once. A report without parameters gets no zone (D3).
- **A data source changed after publishing.** `Find` compares the data source's `ReportNames` with the declared bind names, without regard to case. A name nobody binds makes it answer no report, logged once per block, instead of failing at the database with an unbound parameter.
- **The starting view.** **Use this view** removes `parameters` and `asOf` from the captured document, as it removes `schema`. Defaults belong on the parameters. The preview request sends the block's **Parameters** value, or for a follower its source's value, read from the document workspace as `parent-form-picker.js` reads it. The preview controller builds the declarations, choices and zone as `Find` does.

### On a report definition node

- **Report options (JSON)** already takes IR's `parameters`, with fixed `choices`, through `JsonSerializer.Deserialize<ReportDefinition>` in `PublishedReportCatalog.ReadReport`. No new property is needed.
- `AppReportDefinitionStore.FindDefinition` sets `TimeZone` on its per-request copy as a block's `Find` does.
- A node whose data source uses `:REPORT.` names is checked against its declared parameters, as a block is.

### What publishing refuses

`InteractiveReportBlock` moves from `Validate(JsonElement, List<string>)` to `Validate(AppBlockValidation)`, so it can read other blocks (R4). On the block:

- a parameter name of the form `ds` and digits: "Choose another name for {label}: names such as ds0 are AppBlocks' own parameters." IR would refuse it with "conflicts with another binding", which does not help an editor;
- a List of values on a parameter that is not Text: "Only a text parameter can take its choices from a list of values.";
- a List of values together with a Default: "A parameter whose choices come from a list of values has no default." The list depends on who reads, so the default cannot be checked when publishing;
- a List of values whose **Maximum rows** is empty or above 200: "Set Maximum rows to 200 or fewer on the list of values for {label}; a parameter offers at most 200 choices.";
- a Number default that is not an invariant decimal: "Enter a number for the default of {label}.";
- a `:REPORT.` name that no declared parameter binds, matched without regard to case: "The report's SQL uses :REPORT.{name}, which none of its parameters binds. A period named p binds pFrom, pTo, pStart, pEnd, pStartSeconds and pEndSeconds, and every report with parameters binds asOf and asOfSeconds.";
- a starting view with `parameters` or `asOf`: "Capture the starting view without parameter values. Set defaults on the parameters.";
- IR's own refusals, through `CompileManaged`, with choices left off: the name pattern, at most 20 parameters, names equal without regard to case or after a period's suffixes, `asOf` as a name, the label length, and a default that does not fit its type.

On a node, in `PublishedReportCatalog.ReadReport`:

- `timeZone` in Report options: "Report options cannot contain timeZone; the site's time zone applies." This follows the existing refusal of `contextParams`;
- a data source whose `:REPORT.` names the node's parameters do not bind, with the message above.

## R4. Followers and download-only

### Block settings

The Interactive Report block gains two properties on its Configuration tab:

- **Parameters from** (`parameterSource`). A picker that lists the other Interactive Report blocks on this page by **Heading**, as `parent-form-picker.js` lists forms. It stores the block's content key.
  - The report follows that block's parameters and cutoff, and shows no bar.
  - It takes its parameter declarations from that block, without choices, and declares none of its own (D2).
- **Download only** (`downloadOnly`, true/false). The block is a CSV button labelled by its **Heading**, with a status line. Without **Parameters from**, it also shows its own parameter bar. `Find` sets `MaxRows` to 0, no limit, for a download-only block (D9).

### What publishing refuses

Every check is made from the follower's side and needs only the one block it names. `AppBlocksValidator` already holds every block of the value by key. `AppBlockValidation` gains one member, `Other(Guid key)`, which answers another block of the same block value: its element type alias and the saved text of its properties, or null when the value has no block with that key. The follower's own `Validate` makes the checks, so the validator locates the errors on the follower as it does any block's. In `Validate`:

- **Parameters from** that names no Interactive Report block in the same block value: "Choose a report on this page for Parameters from.";
- a block that names itself;
- a source with no **Parameters**: "{heading} has no parameters to share.";
- a source that has **Parameters from** itself: "{heading} follows another report. Choose the report that shows the parameter bar.";
- a follower with **Parameters** of its own: "A report that takes its parameters from another declares none of its own.";
- a follower whose SQL uses `:REPORT.` names the source's parameters do not bind, with the R3 message;
- **Download only** without a **Heading**: "A download-only report needs a Heading: it labels the button.";
- **Download only** with **Visible controls** that leave out `download`: "A download-only report needs the download control."

### Rendering

- `InteractiveReportPresenter` gives every report element `id="app-report-{blockContentKey:N}"`.
- A follower gets `parameter-source="app-report-{sourceKey:N}"`. A download-only block gets `download-only` and no Print link.
- The template carries `data-report-id` and, on a follower, `data-parameter-source`.
- **Mount order in `reports.js`.**
  - A module-level map holds one promise per report id. Either side gets or creates the entry by id, because a follower placed first in the document mounts before its source has made one.
  - `showReport` resolves its id in a `finally`, so the promise settles on every exit: after `template.replaceWith(report)`, after the sign-in notice, when the template is gone, and when the widget import fails.
  - A follower whose source template is on the page waits for that promise before it inserts its element. A follower whose source is not on the page does not wait, and IR shows its "source missing" banner. This covers a source omitted by a Security condition.
- `reports.js` does not call `enableReportPrinting` on a download-only element.
- `block-preview.js` draws a download-only block as a button with its Heading, and a follower with "Follows {heading}".
- **On the server**, `Find` for a follower reads the source block from the same page with `AppBlockContent`. When the source block is missing, has no parameters or follows another, `Find` answers no report and logs it once per block, as it does a missing key column.

### The management summary

The portal's summary today is a table, not tiles: one row per service, a Total row in the footer, service codes shown as labels and numbers to two decimals. One Interactive Report block shows it with IR's grid, and nothing is missing:

- the base SQL joins `REQUEST_TYPE` for the labels and adds a sort column that puts Total last;
- the starting view selects and labels the columns, sorts by that column and hides it, and sets the number formats.

IR has no pinned total row, and its specification asks for one written in SQL, as here. If the owner wants headline tiles, IR's KPI tiles cover them: a second follower block, not download-only, whose starting view filters to the Total row and shows up to 8 metrics, such as Received, Successful closures and Closing backlog. KPI tiles show values only, with no comparison or target, which the page does not have today.

## R5. Saved views, refreshes and printing

### Saved views

- **What a saved view keeps.** It keeps its `parameters` and never `asOf`. IR removes `asOf` on save, update and import, so `SavedViewStore` does not change. A saved view opens with its parameters and a fresh cutoff.
- **On a source.** Choosing a saved view changes the parameters, so the followers update.
- **On a follower** that is not download-only, opening a saved view takes the source's current parameters, as IR documents. A download-only block loads no saved views.
- **Changing the declarations.** Renaming, removing or retyping a parameter makes the saved views that carry it fail with IR's validation error at `parameters.{name}` when they are opened. There is no migration. The guide says to delete such a view and save it again, or to have a report administrator delete it on the administration page.

### Refreshes after a form

`reports.js` resubmits or restores a report's document in two places, and both would keep the old cutoff:

- after a form in a panel saves, it calls `report.submitReportDocument(report.getReportDocument())`;
- before it leaves for a form page, `remember()` stores the document in `sessionStorage`, which returns as `initialDocument`.

A period that ends today has `periodEnd` equal to the cutoff, so the record just saved would be missing. Both places delete `asOf` and keep `parameters`. A follower refreshes only when its source does, and the guide says so.

### Printing

- **The cutoff.** The Print dialog posts `report.getReportDocument()`, which after a query carries the resolved `parameters` and `asOf`. Preview and submit both run with that `asOf`, so a print shows the same cutoff as the screen. The data fingerprint check between preview and submit then compares runs with the same cutoff.
- **The parameter line** (D6).
  - `ReportPrintEndpoints.Render` inserts one more `<p class="report-meta">` before `</header>`, as it already inserts a `<style>`.
  - It lists each parameter's label and value. A value with choices shows its choice's label, not its stored code. A period shows "{from} to {to}". The line ends with "Data through {asOf}" in the report's zone.
  - Its strings go in `VisitorText` with French translations.
- The paper-report **Print** link, which prints one record, does not change.

## Files

### R1

| File | Change |
|---|---|
| `plugins/InteractiveReports/src/AppBlocks.InteractiveReports.csproj` | The three IR package versions, at merge. |
| `report-print.js`, `report-state.js`, `starting-columns.js`, `block-preview.js` and whatever else the upgrade breaks | Compile fixes, fixtures and browser tests only. |
| `docs/developing.md` | One sentence: until the release, build with IR's source. |
| `docs/interactive-reports.md` | Saved views with a chart from IR 1.0.8 do not open. |

### R2

| File | Change |
|---|---|
| `src/AppBlocks.Sql/DataSources/SqlTemplate.cs` | The `Report` kind, parsing, where it is allowed, and the marker function for `Render`. |
| `src/AppBlocks.Sql/DataSources/DataSourceDefinition.cs` | `ReportNames`. |
| `src/AppBlocks.DataSources/DataSources/DataSourceReadQuery.cs` | Renders report variables as native markers. |
| `src/AppBlocks.Forms/Blocks/AppBlocksValidator.cs` | Field defaults refuse `:REPORT.`. |
| `src/AppBlocks.Sql/PublicAPI.Unshipped.txt` and the other changed projects' `PublicAPI.Unshipped.txt` | New members. |

### R3 and R4

| File | Change |
|---|---|
| `components/InteractiveReportsFormComponent/src/Schema/ContentTypes/appreport.xml` | `parameters`, `parameterSource`, `downloadOnly`, with keys from `BlockDefinitionKeys.Key("appReport:...")`. |
| `components/InteractiveReportsFormComponent/src/Schema/ContentTypes/appreportparameter.xml` (new) | The element type. |
| `components/InteractiveReportsFormComponent/src/Schema/DataTypes/ApplicationReportParameters.xml` (new) | The Block List. |
| `components/InteractiveReportsFormComponent/src/Schema/DataTypes/ApplicationReportParameterType.xml` (new) | The radio list. |
| `components/InteractiveReportsFormComponent/src/Schema/DataTypes/ApplicationParameterSource.xml` (new) | A text box with editor `AppBlocks.ParameterSource`. |
| `components/InteractiveReportsFormComponent/src/wwwroot/App_Plugins/ApplicationBlocks/parameter-source-picker.js` (new), its `umbraco-package.json` | The picker. |
| `plugins/InteractiveReports/src/DataSources/ReportParameterDeclarations.cs` (new) | Reading, publishing checks, normalised choices. |
| `plugins/InteractiveReports/src/DataSources/PublishedReportCatalog.cs` | Refuses `timeZone`, checks a node's `:REPORT.` names, and passes declarations to `ReadSourceReport`. |
| `plugins/InteractiveReports/src/Blocks/AppReportDefinitionStore.cs` | The zone on a node's request copy. |
| `plugins/InteractiveReports/src/Reports/ReportSourcePreviewController.cs` | The request takes the parameters. |
| `src/AppBlocks.Abstractions/Blocks/IAppBlockPlugin.cs` (`AppBlockValidation`), `src/AppBlocks.Forms/Blocks/AppBlocksValidator.cs` | `Other(Guid key)` and its implementation over the value's blocks. |
| `components/InteractiveReportsFormComponent/src/Blocks/InteractiveReportBlock.cs` | `Validate(AppBlockValidation)` with every refusal above. |
| `components/InteractiveReportsFormComponent/src/Blocks/PublishedReportBlocks.cs` | Declarations (own or the source's), choices on the source only, zone, the stale-name check and `MaxRows` for download-only, in `Find`. |
| `components/InteractiveReportsFormComponent/src/InteractiveReportPresenter.cs`, `Views/Partials/ApplicationBlocks/InteractiveReportBody.cshtml` | The id, `parameter-source`, `download-only` and data attributes. |
| `components/InteractiveReportsFormComponent/src/wwwroot/App_Plugins/ApplicationBlocks/reports.js` | Mount order, `asOf` removed in `remember()` and after a panel save, and no printing on download-only. |
| `components/InteractiveReportsFormComponent/src/wwwroot/App_Plugins/ApplicationBlocks/report-state.js` | Sends the parameters to the preview, and strips `parameters` and `asOf` from the captured view. |
| `components/InteractiveReportsFormComponent/src/wwwroot/App_Plugins/AppBlocks.InteractiveReports/block-preview.js` | Download-only and follower previews. |

### R5

| File | Change |
|---|---|
| `plugins/InteractiveReports/src/Reports/ReportPrintEndpoints.cs` | The parameter line, with choice labels. |
| `plugins/InteractiveReports/src/Localisation/fr.json`, `docs/localisation.md` | Its strings. |

## Tests

- **SQL (R2).**
  - `SqlTemplate` parses `:REPORT.` and refuses it outside a row source.
  - `DataSourceReadQuery` renders `@name` or `:name` for each dialect, and the planner binds NULL.
  - Through the IR store, a period report over a SQLite data source binds `periodStart`, `periodEnd`, `asOf` and `asOfSeconds`.
  - **Output columns.** On SQLite and SQL Server, a report that selects bound values as columns (`:REPORT.periodStart AS PERIOD_START_UTC`, `:REPORT.periodFrom AS FROM_OFFICE_DATE`, `:REPORT.asOfSeconds AS AS_OF_SEC`) reads them, and its CSV shows the expected text. The planner binds NULL where IR binds a typed value.
- **Publishing (R3, R4).** Each message above, in `ReportBlockComponentTests` and a new `ReportParameterPublishTests`, including IR's own message surfacing through `CompileManaged`. Each cross-block refusal is located on the follower.
- **`Find`.**
  - Declarations in order; Number defaults as JSON numbers.
  - Choices: trimmed, empty and repeated values dropped; an empty list or one over its Maximum rows gives a text parameter; a failing list or a value over 200 characters gives no report and one log line.
  - A follower carries no choices and runs no list query.
  - The zone set from the site setting, and left unset without it or without parameters.
  - A data source naming `:REPORT.` names that nobody binds gives no report.
  - A download-only block has `MaxRows` 0.
  - A follower takes its source's declarations; a missing source gives no report.
- **Node.** Options with `parameters` publish and query; options with `timeZone` are refused.
- **HTTP.** The schema returns `parameters`, `timeZone` and `today`. A query echoes `document.parameters` and `asOf`. A CSV export with an earlier `asOf` keeps it. All go through the Testing client.
- **Browser.** `components/InteractiveReportsFormComponent/tests/ui/report-parameters.browser.test.mjs`:
  - a source, a follower and a download-only follower, with the follower placed first in the document;
  - a source whose widget import fails still releases its follower, which shows IR's banner;
  - Apply updates the follower;
  - the button stays disabled until the source's first result, and the saved CSV carries the source's cutoff;
  - a truncated result saves no file;
  - after a panel form saves, and after returning from a form page, the report runs with a new cutoff and the same parameters;
  - **Use this view** drops `parameters` and `asOf`.
- **Printing.** `ReportPrintTests`: preview and submit with parameters share `asOf` and pass the fingerprint check. The line shows the labels, a choice's label rather than its code, the period and the cutoff.
- **Snapshots and baselines.** `SchemaCheckTests`, `PackageSchemaTests`, `BlockPreviewTests` and the definition-key baseline.

## Docs

| File | Change |
|---|---|
| `docs/interactive-reports.md` | A new section, **Report parameters**: declaring them, `:REPORT.` names, lists of values, the zone, **Parameters from**, **Download only**, and what happens to saved views, refreshes and printing. Inline SQL on nodes uses IR's placeholders. On SQLite, `:REPORT.` instants compare correctly with stamps stored as `yyyy-MM-dd HH:mm:ss[.fffffff]`, not with the `T…Z` text that `:NOW_UTC` binds there. On Oracle, a report with parameters sets the pooled session's zone, which other statements on that connection inherit unless IR restores it (WP-19). |
| `docs/business-rules.md` | One paragraph under **Row restriction and bind variables** for `:REPORT.`, pointing to the section above. |
| `docs/site-integration.md` | The `AppBlocks:TimeZone` row adds report parameters. |
| `components/InteractiveReportsFormComponent/src/README.md` | One paragraph. |

## Decisions

Decided by the owner on 2026-12-10.

- **D1. A block declares its parameters in a Block List** of **Report parameter** elements (R3). Only a real property can pick a list of values, and editors do not write JSON.
- **D2. A follower declares nothing.** It takes its source's declarations, so the RDAO page declares seven parameters once, not nine times. IR binds only the names a report's SQL uses, so shared declarations cost nothing. A follower loads no choices.
- **D3. Only reports with parameters get the site zone, and node options cannot set `timeZone`.** This keeps IR's Oracle and PostgreSQL session-zone effect (difference 1) off every other report. The RDAO portal runs on SQL Server and SQLite, which have no session zone.
- **D4. IR binds epoch seconds** (WP-19): `asOfSeconds`, `nameStartSeconds` and `nameEndSeconds`, as `Int64` from `ToUnixTimeSeconds()`. AppBlocks adds no seconds variable; the names are ordinary `:REPORT.` names. The values are computed in .NET exactly as the portal computes them today. No portable date difference exists between SQL Server and SQLite.
- **D5. The RDAO CSVs drop the zone and filter-summary columns** (`REPORTING_ZONE`, `OFFICE_TIME_ZONE`, `APPLIED_FILTERS`). They keep `EXPORTED_AT_UTC` (`:NOW_UTC`), `EXPORTED_BY` (`:USER_KEY`), `EXPORT_AS_OF_UTC`, `PERIOD_START_UTC` and `PERIOD_END_UTC`. **Export information** keeps its six filter columns. The UTC bounds are unambiguous, and a literal zone in the SQL would be a second copy of the setting.
- **D6. Printed reports state their parameters,** with choice labels, and the cutoff (R5). The summary block is printable, and a printed period report without its period misleads.
- **D7. IR releases as 1.1.0**, after WP-19 and after the RDAO page is proved from source (Order and checks). AppBlocks references 1.1.0.
- **D8. On the RDAO page, Current owner is a select and Unit is free text.**
  - Current owner's list reads the case data (`SELECT DISTINCT CURRENT_OWNER_REF, CURRENT_OWNER FROM RDAO_REPORT_CASE WHERE CURRENT_OWNER_REF IS NOT NULL`, at most 200). Its value is `CURRENT_OWNER_REF`, which the filter already matches.
  - Units can pass 200, so Unit stays free text.
  - Both lose today's `datalist` suggestions, which come from portal C# (`UnitChoices`, `MemberGroupChoices`).
- **D9. A download-only block has no row limit,** as the portal's definition nodes have none today (`maxRows` 0). Service details has one row per answered field per case and is the likeliest to pass 100,000.

## The RDAO reporting page

### The page after the change

**Staff → Reporting** (`uSync/Content/reporting.config`) holds:

1. The rich text "Reporting period".
2. One Interactive Report block, **Monthly management report**.
   - Source: the published data source `requests.export.monthly.data`.
   - **Parameters**:

     | Name | Type | Label | Required | Default | List of values |
     |---|---|---|---|---|---|
     | `period` | Period | Office dates | yes | `thisMonth` | |
     | `service` | Text | Service | | | RDAO services: `SELECT CODE, LABEL_EN FROM REQUEST_TYPE UNION ALL SELECT 'PASSWORD_RESET', 'Password reset'` |
     | `subtype` | Text | Subtype | | | RDAO subtypes: `SELECT DISTINCT SUBTYPE, SUBTYPE_LABEL FROM RDAO_REPORT_CASE` |
     | `unit` | Text | Unit | | | |
     | `owner` | Text | Current owner | | | RDAO case owners (D8) |
     | `stage` | Text | Current stage or status | | | |
     | `outcome` | Text | Closure outcome | | | RDAO closure outcomes: `SELECT CODE, LABEL_EN FROM REQUEST_STATUS WHERE IS_OPEN = 0` |

   - Starting view: the sixteen columns of today's `columns` setting, their labels, two-decimal number formats, and Total last (R4).
3. Optionally, a KPI follower for headline totals (R4).
4. The rich text "Download CSV".
5. Eight Interactive Report blocks with **Download only** and **Parameters from** set to the summary, headed Cases CSV, Activity CSV, Stages CSV, Documents CSV, Service details CSV, Monthly management report CSV, Closing backlog CSV and Export information CSV. Each reads its `requests.export.{name}.data` source.

Each list of values is an inline-SQL **List of values** on the portal's registered connection, with **Maximum rows** 200.

IR's bar gives **Apply**, **Reset**, the presets This month, Last month and Last quarter, the "parameters changed" status and "Data through {asOf} ({zone})". These replace the portal's buttons and messages. The site sets `AppBlocks:TimeZone` to the office's zone.

### SQL: from `:APP.rdao*` to IR's names

The SQL lives in `Migrations/1.0.0-Current/Installation/RdaoReportQueries.cs` and `ReportingPages.cs` (mirrored in `1.0.0-Base`). The installer writes it into the export data sources.

| Today | After |
|---|---|
| `:APP.rdaoStart` | `:REPORT.periodStart` |
| `:APP.rdaoEnd` | `:REPORT.periodEnd`. Like `rdaoEnd`, this is the earlier of the midnight after the last date and the cutoff, with the same 30-minute step past a missing midnight. |
| `:APP.rdaoAsOf` | `:REPORT.asOf` |
| `:APP.rdaoStartDate`, `:APP.rdaoEndDate` | `:REPORT.periodFrom`, `:REPORT.periodTo` |
| `:APP.rdaoStartSec`, `:APP.rdaoEndSec`, `:APP.rdaoAsOfSec` | `:REPORT.periodStartSeconds`, `:REPORT.periodEndSeconds`, `:REPORT.asOfSeconds` (D4) |
| `:APP.rdaoEndMs` | `1000 * :REPORT.periodEndSeconds`. The age is in whole days, so whole seconds are enough. |
| `:APP.rdaoService`, `rdaoSubtype`, `rdaoUnit`, `rdaoOwner`, `rdaoStage`, `rdaoOutcome` | `:REPORT.service`, `subtype`, `unit`, `owner`, `stage`, `outcome` |
| `:APP.rdaoExported` | `:NOW_UTC`. On SQLite this binds ISO text with `T` and `Z`. |
| `:APP.rdaoUser` | `:USER_KEY` |
| `:APP.rdaoZone`, `:APP.rdaoFilters` | Dropped (D5) |
| `:APP.rdaoMemberSid` (not reporting: `RequestEvents.cs` and the intake defaults in `RequestApplication.cs`) | `:USER_SID`, which binds the same `IDataSourceUserResolver` SID |

- The guard `:APP.rdaoStart<:APP.rdaoEnd` becomes `:REPORT.periodStart<:REPORT.periodEnd`.
- An invalid period no longer binds NULL: IR refuses it before the query.
- **SQLite comparisons improve.** The portal's stored stamps are Microsoft.Data.Sqlite `DateTime` text with trailing zeros trimmed (`011-report-cases.sql` reads digits past position 23). IR binds the same form, so an exact tie compares equal. Today's portal binds a fixed `.fff`, which is the form that mis-sorts at a tie.
- `ReportingDefinitions` keeps writing the eight data sources and stops writing the eight `requests.export.*` report definition nodes. The blocks read the data sources, and only `reporting.js` used the nodes. The data sources already restrict reads to the staff group, so access holds.

### The office zone

`OfficeTime.Zone` reads `SiteTimeZoneStore.SiteTimeZone ?? TimeZoneInfo.Local`, and the `WComptDoA:TimeZone` setting goes. `WindowsName` stays for SQL Server. This serves `OfficeTime`'s users that neither this plan nor the Cases plugin replaces:

- `Views/DoaAssignmentPaper.cshtml` (`Office.Text`);
- `PortalPageContext.cs` (`data-office-today`);
- `RequestResourceProvider.cs`;
- the installer's write of `REQUEST_SETTING.TIME_ZONE` in `RequestApplication.cs`, which the request-list and KPI views read through `AT TIME ZONE`.

The site then has one zone setting.

### Portal files deleted

- `src/RdaoServicePortal.Web/Requests/Reporting/RdaoReportParameters.cs`, and its registration in `HostConfiguration.cs`.
- `src/RdaoServicePortal.Web/wwwroot/App_Plugins/RdaoServicePortal/reporting.js`.
- `src/RdaoServicePortal.Web/Views/Partials/ReportFilter.cshtml`, `ManagementReport.cshtml` and `CsvDownload.cshtml`.
- `src/RdaoServicePortal.Web/uSync/ContentTypes/rdaoreportfilter.config`, `rdaomanagementreport.config` and `rdaocsvdownload.config`, and `uSync/DataTypes/RDAOReportFilter.config` and `RDAOCSVExport.config`. Their keys stay in `Migrations/usync-ledger.jsonl` as retired rows.

### Portal files changed

- `Requests/PortalControlBlock.cs` loses the three blocks and `ReportFormId`.
- `portal.css` loses the `.rdao-reporting*` and `.rdao-csv-button` rules. `.rdao-report-table` stays only where other views use it.
- `block-preview.js`, `preview-content.js` and `umbraco-package.json` lose the three blocks' entries.
- `uSync/Content/reporting.config` gets the new blocks. The lists of values are new content.
- `RdaoReportQueries.cs` and `ReportingPages.cs` get the SQL above, in both installer folders.
- `RequestEvents.cs` and `RequestApplication.cs` use `:USER_SID`.
- `Requests/OfficeTime.cs` reads the site zone.
- `docs/Reporting.md`, `docs/design.md` and `docs/implementation-guide.md` describe the new page and CSV columns.
- Tests: `ReportingTests.cs` and `ReportingPageAccessTests.cs` move to the block reports through the Testing client. `PortalViewsTests.cs` and `tests/ui/portal-controls.test.mjs` lose the reporting cases.

### Still not covered

- **Suggestions for Unit and Stage.** They become plain text inputs (D8).
- **The empty choice reads blank.** Today it says "All services", "All subtypes" or "All outcomes". IR draws a blank first option.
- **Reset restores the default period.** Today's **Reset filters** clears only the case filters and keeps the dates.
- **CSV file names.** Today they are `RDAO-{name}-{from}-{to}.csv`. IR names a file from the report's title, the block's **Heading**, and each period's dates: `{Heading}-{from}-{to}.csv`, without the `RDAO-` prefix unless the Heading has it.

## Order and checks

1. **IR WP-19** lands on IR `main`.
2. **AppBlocks R1 to R5** on `claude/fervent-bardeen-y7e9a2`: R1, then R2, then R3 with R4, then R5. R3 and R4 share the block's files and land as one commit. Before each commit:
   - `dotnet build AppBlocks.slnx -p:UseInteractiveReportsSource=true -p:InteractiveReportsRoot=<IR main>`;
   - the affected test projects with the same properties and `--filter-not-trait Category=Site`, then the site tests of the InteractiveReports plugin and component;
   - the changed browser fixtures, with `INTERACTIVE_REPORTS_ROOT` at the same IR checkout after `npm ci` and `npm run build:client`.
3. **Prove the RDAO page before IR releases.** On a portal branch built against the AppBlocks branch and IR source:
   - run the eight sources through block reports on SQLite and on SQL Server;
   - compare each CSV with today's for one period.

   Any IR fix found here lands before the release.
4. **Release IR 1.1.0** (D7).
5. **Merge.** R1 merges with the package versions set to 1.1.0, then R2 to R5. Then the portal change follows the AppBlocks release.
6. Where LocalDB is not available, SQL Server suites are not run, and the pull request says so. Step 3 needs SQL Server, so it runs where SQL Server is available.
