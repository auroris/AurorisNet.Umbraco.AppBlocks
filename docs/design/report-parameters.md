# Plan: report parameters in AppBlocks

Interactive Reports (IR) now has report parameters: values a reader chooses in a parameter bar, which the server binds into the base SQL, with one cutoff (`asOf`) shared by a summary report and the reports that follow it. The feature is on IR `main` (0d3a44e) and is not yet released; AppBlocks references IR 1.0.8. The specification is `docs/design/PARAMETERS.md` in the IR repository, with WP-16 to WP-18. This plan wires it into AppBlocks so that the RDAO Service Portal's reporting page becomes configuration: one summary report with the parameter bar, plus download-only reports that follow it.

- **IR dependency (R1).** Build against IR source until IR releases, then reference the release.
- **Report bind variables (R2).** Data source SQL can name IR's bindings as `:REPORT.name`.
- **Declaring parameters (R3).** On the Interactive Report block, with lists of values for choices and the site time zone.
- **Followers and download-only (R4).** Two block settings, and a mount order that IR needs.
- **Saved views and printing (R5).** What changes for a report with parameters.

AppBlocks keeps no backward compatibility before 1.0.0: no migrations or fallbacks for older content, saved views or starting views. Nothing in this plan composes mail. Email belongs only to the Email link block.

## Not in this plan

- **Changes to IR.** AppBlocks uses IR `main` as it is. The findings at the end of the contract section are for the IR owner to judge.
- **Lists of values on report definition nodes.** A node's **Report options (JSON)** already takes IR's `parameters` with fixed `choices` (R3). The RDAO page uses blocks.
- **Parameter values from the page address.** IR leaves them out of scope. `:PARAM.` keeps its meaning.
- **Choices for number or date parameters, several values in one parameter, or parameters that depend on each other.** IR does not have them.
- **Suggestion lists for free-text parameters**, such as the RDAO page's directory units in a `datalist`.
- **CSV file names that carry the period**, and extra header rows in CSV or HTML downloads.
- **A row limit setting for report blocks.** A block report keeps IR's default `maxRows` of 100,000.
- **The Cases plugin**, and with it the case code's `OfficeTime` (`CaseWorkflow.cs`, `RequestEvents.cs`, `ServiceCaseResource.cs`, `RequestFormResource.cs`).
- **Moving the portal's installer-owned data sources into uSync.** This plan changes their SQL where they are.

## The contract AppBlocks builds on

Read from the code on IR `main`, not only the specification.

- **Definition.** `ReportDefinition.Parameters` is an ordered `Dictionary<string, ReportParameterSpec>`. Each spec has `Type` (`text`, `number`, `date`, `period`), `Label`, `Required`, `Default` (a `JsonElement`) and `Choices` (`{ value, label }`, text only, 1 to 200). `ReportDefinition.TimeZone` is an IANA id, or `UTC`. Without it, the server's local zone applies. IR's JSON reads both from a node's options JSON as it is.
- **Default tokens.** A date takes `today` or `yyyy-MM-dd`. A period takes `thisMonth`, `lastMonth` or `lastQuarter`. A text default is trimmed, and an empty one counts as none.
- **Validation.** `ReportDefinitionCompiler.Compile` runs `ReportParameters.ValidateDefinition`, so `ManagedReportCompiler.CompileManaged` refuses a bad declaration with IR's message, such as `Report 'x': parameters.period.default: invalid default for parameter type`. AppBlocks surfaces these messages and repeats none of IR's checks.
- **Bindings.** IR binds a `text`, `number` or `date` parameter as `name`, and a `period` parameter as `nameFrom`, `nameTo`, `nameStart` and `nameEnd`. Every report with parameters also binds `asOf`. IR binds only the names it finds as `@name` or `:name` in the code of the definition's SQL, matched without regard to case. On Oracle it renames them to `ir_prm_N`. `nameStart`, `nameEnd` and `asOf` are UTC instants (`DbType.DateTimeOffset`). On SQLite they are text in Microsoft.Data.Sqlite's form, `yyyy-MM-dd HH:mm:ss.FFFFFFF`.
- **Resolved values.** Neither `reportTimeZone` nor `resolvedParameters` exists. The schema response carries `parameters` (in order, with the default resolved for the request), `timeZone` and `today`. The query result's `document.parameters` and `document.asOf` are the resolved values. The `ir-parameters` event carries `{ parameters, asOf }`.
- **Element.** `parameter-source="id"` and `download-only` are attributes of `<interactive-report>`. A download-only element exports CSV through `download-base`, and only with the `download` control. It is labelled by `report-title`, and it saves no file when the result is cut at `maxRows`.
- **Saved reports.** The server removes `asOf` when it saves, updates or imports a report. A saved report keeps its `parameters`.

Findings that differ from `PARAMETERS.md` and matter here:

1. **`timeZone` is not new.** It is the existing field that also sets the database session's zone when IR opens a connection: `ALTER SESSION SET TIME_ZONE` on Oracle and `SET TIME ZONE` on PostgreSQL. Oracle pools keep that session state, so AppBlocks' own statements on a pooled connection can inherit it. This affects `CURRENT_DATE`, `CURRENT_TIMESTAMP` and `TIMESTAMP WITH LOCAL TIME ZONE`, but not `:NOW`, `:NOW_UTC` or `SYSDATE`. See decision D3.
2. **IR accepts `UTC` and refuses Windows ids** (`HasIanaId`). The specification only asks that `FindSystemTimeZoneById` finds the zone. AppBlocks' site zone already refuses non-IANA ids, so the two agree.
3. **A definition's `defaultState` may carry `parameters` and `asOf`.** IR keeps an earlier `asOf`, so a starting view with `asOf` would freeze the report at that moment. R3 refuses it.
4. **The follower looks up its source once, with `ownerDocument.getElementById`, when it loads.** AppBlocks mounts each report from a `<template>` asynchronously, so a follower can load before its source is in the document and show "source missing". R4 orders the mounts.
5. **On SQLite, bound instants drop trailing zeros** (`06:00:00`, not `06:00:00.000`). Stored text with more digits than the bound value sorts after it even when the two are the same moment. `>=` and `<` stay correct at an exact tie, and `>` and `<=` do not. The RDAO mapping notes it.

## R1. Interactive Reports dependency

- **Until IR releases.** Build and test with `-p:UseInteractiveReportsSource=true -p:InteractiveReportsRoot=<checkout of IR main>`. The `ProjectReference` items and `InteractiveReports.targets` in `plugins/InteractiveReports/src/AppBlocks.InteractiveReports.csproj` already support this and build IR's browser bundle from that checkout. The browser fixtures read the widget from `INTERACTIVE_REPORTS_ROOT`, or from `../AurorisNet.InteractiveReports`, after `npm ci` and `npm run build:client` there.
- **When IR releases.** Change the three `PackageReference` versions from `1.0.8` to the release (D7). NuGet reads a version as a lower bound, so there is no pin.
- **The upgrade brings more than parameters.** IR `main` has 103 commits after 1.0.8, including the Preact client and the visualization redesign, which changed the `chart` composable. The first commit (R1) is the upgrade alone. It fixes what no longer compiles and any fixture or browser test that reads the widget's DOM, and it changes nothing else.
- **Merging.** The branch merges to `main` after the IR release, in the commit that changes the package versions, so `main` never needs IR's source.

## R2. Report bind variables in data source SQL

A block report always reads through a `DataSourceDefinition`: a table, an SQL query or a published data source. Its SQL passes through `SqlTemplate`, which refuses an unknown `:name`. AppBlocks' planner also reads the schema with every variable bound, so IR's own `@name` would fail on SQL Server ("Must declare the scalar variable"). A new bind variable carries IR's names through.

- **`:REPORT.name`.** `name` is one of IR's bind names: a parameter name, a period's `nameFrom`, `nameTo`, `nameStart` or `nameEnd`, or `asOf`.
  - `BindVariableKind.Report` in `SqlTemplate.cs`, parsed from `REPORT.`.
  - **Where it is allowed.** Only in a row source. A row restriction, custom statement, handler or field default that uses it is refused: "{label} cannot use :REPORT.{name}: report parameters bind only in a row source."
  - **In the report.** `DataSourceReadQuery.Build`, the command handed to IR, renders it as the dialect's own marker with the bare name (`plan.Dialect.Marker(name)`), `@periodStart` or `:periodStart`, and adds no AppBlocks parameter. IR then binds it. `SqlTemplate.Render` takes an optional marker function for this.
  - **Everywhere else** it binds NULL: the planner's schema read, forms, Tabular, lists of values and API endpoints. The same data source then still reads outside a report, as `:APP.` does without a provider.
- **`:REPORT_SECONDS.name`** (only with D4 = a). Whole seconds since 1970-01-01 UTC of an instant binding (`nameStart`, `nameEnd` or `asOf`), rendered around the same marker:
  - SQL Server: `DATEDIFF_BIG(second, '1970-01-01', CAST(@x AS datetime2))`;
  - SQLite: `CAST(strftime('%s', @x) AS integer)`;
  - PostgreSQL and Oracle: the equivalent, proved by the live dialect tests.

  It binds NULL where `:REPORT.` does. The epoch values the RDAO page bound itself (`rdaoStartSec` and the others) need it.
- **Names a data source uses.** `DataSourceDefinition` gains `ReportNames`, the `:REPORT.` and `:REPORT_SECONDS.` names of its row source, beside the existing `:APP.` names.
- **Inline SQL on a report definition node** is IR SQL and does not pass through `SqlTemplate`. It uses IR's placeholders directly, `@periodStart` or `:periodStart`, as `docs/interactive-reports.md` will say.

## R3. Declaring parameters

### On the block

- **The property.** The Interactive Report block (`appReport`) gains **Parameters** (`parameters`, Configuration tab), a Block List of a new element type, **Report parameter** (`appReportParameter`). The data type is **Application: Report parameters**, and it allows only that element. The order of the list is the order of the bar.
- **The element's properties.**

  | Property | Alias | Editor | Meaning |
  |---|---|---|---|
  | Name | `name` | Text box | IR's parameter name. The SQL uses `:REPORT.name`, and for a period `:REPORT.nameFrom`, `nameTo`, `nameStart` and `nameEnd`. |
  | Type | `type` | Radio list: Text, Number, Date, Period | IR's `type`. |
  | Label | `label` | Text box | The field's label in the bar. |
  | Required | `required` | True/false | IR's `required`. |
  | Default | `defaultValue` | Text box | Text: the text. Number: a number, such as `12.5`. Date: `today` or `2026-12-01`. Period: `thisMonth`, `lastMonth` or `lastQuarter`. |
  | List of values | `listOfValues` | The existing **Application: List of values** picker | Text only. Fills `choices`. |

- **Building the definition.** `ReportParameterDeclarations` (new, in the plugin) reads the Block List into `Dictionary<string, ReportParameterSpec>`. A Number default becomes a JSON number. Other defaults stay JSON strings. The same code serves publishing, each request and the backoffice preview.
- **Choices from a list of values.** For each request, `PublishedReportBlocks.Find` asks `ListOfValuesService.ChoicesAsync` with the caller's `FormExecutionContext`, as a select field does. Each `FormChoice` becomes `{ value, label }`, and a blank label takes the value.
  - A list that returns no rows leaves `choices` off, so the bar shows a text input. IR refuses an empty `choices`, and a new site has no rows yet.
  - A list that fails, or returns more rows than its **Maximum rows**, makes `Find` answer no report. The failure is logged once per block, with the list and the reason. The reader sees IR's error banner.
  - The lists run on every request IR makes for the report, followers included.
- **The time zone.** For a report with parameters, `Find` sets `TimeZone` to `SiteTimeZoneStore.SiteTimeZone?.Id`. Without a site zone it leaves it unset, and IR uses the server's zone. It is set on each request, so a change on **Settings → AppBlocks → Time zone** applies at once. A report without parameters gets no zone (D3).
- **The starting view.** **Use this view** removes `parameters` and `asOf` from the captured document, as it removes `schema`. Defaults belong on the parameters. The preview request sends the block's **Parameters** value, or for a follower its source's value, read from the document workspace as `parent-form-picker.js` reads it. The preview controller builds the declarations, choices and zone as `Find` does.

### On a report definition node

- **Report options (JSON)** already takes IR's `parameters`, with fixed `choices`, through `JsonSerializer.Deserialize<ReportDefinition>` in `PublishedReportCatalog.ReadReport`. No new property is needed.
- `AppReportDefinitionStore.FindDefinition` sets `TimeZone` on its per-request copy as a block's `Find` does.
- A node whose data source uses `:REPORT.` names is checked against its declared parameters, as a block is.

### What publishing refuses

On the block, in `InteractiveReportBlock.Validate`:

- a List of values on a parameter that is not Text: "Only a text parameter can take its choices from a list of values.";
- a List of values together with a Default: "A parameter whose choices come from a list of values has no default." The list depends on who reads, so the default cannot be checked when publishing;
- a List of values whose **Maximum rows** is empty or above 200: "Set Maximum rows to 200 or fewer on the list of values for {label}; a parameter offers at most 200 choices.";
- a Number default that is not an invariant decimal: "Enter a number for the default of {label}.";
- a `:REPORT.` or `:REPORT_SECONDS.` name that no declared parameter binds: "The report's SQL uses :REPORT.{name}, which none of its parameters binds. A period named p binds pFrom, pTo, pStart and pEnd, and every report with parameters binds asOf.";
- `:REPORT_SECONDS.` on a name that is not an instant: "Only pStart, pEnd and asOf have seconds.";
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
  - It takes its parameter declarations from that block (D2) and declares none of its own.
- **Download only** (`downloadOnly`, true/false). The block is a CSV button labelled by its **Heading**, with a status line. Without **Parameters from**, it also shows its own parameter bar.

### What publishing refuses

A report block sits outside forms, and `IAppBlockPlugin` validates one block at a time or one form's blocks. `IAppBlockPlugin` gains `ValidateBlocks(IReadOnlyList<AppBlockValidation> blocks)`. `AppBlocksValidator` calls it with the plugin's blocks of one block value, in document order, after it walks the value. The default does nothing, like `ValidateForm`. The report block uses it to refuse:

- **Parameters from** that names no Interactive Report block in the same block value: "Choose a report on this page for Parameters from.";
- a block that names itself;
- a source with no **Parameters**: "{heading} has no parameters to share.";
- a source that has **Parameters from** itself: "{heading} follows another report. Choose the report that shows the parameter bar.";
- a follower with **Parameters** of its own: "A report that takes its parameters from another declares none of its own.";
- a follower whose SQL uses `:REPORT.` names the source's parameters do not bind, with the R3 message.

In `Validate`, for one block:

- **Download only** without a **Heading**: "A download-only report needs a Heading: it labels the button.";
- **Download only** with **Visible controls** that leave out `download`: "A download-only report needs the download control."

### Rendering

- `InteractiveReportPresenter` gives every report element `id="app-report-{blockContentKey:N}"`.
- A follower gets `parameter-source="app-report-{sourceKey:N}"`. A download-only block gets `download-only` and no Print link.
- The template carries `data-report-id` and, on a follower, `data-parameter-source`.
- **Mount order in `reports.js`.** A module-level map holds one promise per report id. `showReport` resolves its id after `template.replaceWith(report)`, or after it replaces the template with the sign-in notice. A follower whose source template is on the page waits for that promise before it inserts its element. A follower whose source is not on the page does not wait, and IR shows its "source missing" banner. This covers a source omitted by a Security condition.
- `reports.js` does not call `enableReportPrinting` on a download-only element.
- `block-preview.js` draws a download-only block as a button with its Heading, and a follower with "Follows {heading}".
- **On the server**, `Find` for a follower reads the source block from the same page with `AppBlockContent`. When the source block is missing, has no parameters or follows another, `Find` answers no report and logs it once per block, as it does a missing key column.

### The management summary

The portal's summary today is a table, not tiles: one row per service, a Total row in the footer, service codes shown as labels and numbers to two decimals. One Interactive Report block shows it with IR's grid, and nothing is missing:

- the base SQL joins `REQUEST_TYPE` for the labels and adds a sort column that puts Total last;
- the starting view selects and labels the columns, sorts by that column and hides it, and sets the number formats.

IR has no pinned total row, and its specification asks for one written in SQL, as here. If the owner wants headline tiles, IR's KPI tiles cover them: a second follower block, not download-only, whose starting view filters to the Total row and shows up to 8 metrics, such as Received, Successful closures and Closing backlog. KPI tiles show values only, with no comparison or target, which the page does not have today.

## R5. Saved views and printing

### Saved views

- **What a saved view keeps.** It keeps its `parameters` and never `asOf`. IR removes `asOf` on save, update and import, so `SavedViewStore` does not change. A saved view opens with its parameters and a fresh cutoff.
- **On a source.** Choosing a saved view changes the parameters, so the followers update.
- **On a follower** that is not download-only, opening a saved view takes the source's current parameters, as IR documents. A download-only block loads no saved views.
- **Changing the declarations.** Renaming, removing or retyping a parameter makes the saved views that carry it fail with IR's validation error at `parameters.{name}` when they are opened. There is no migration. The guide says to delete such a view and save it again, or to have a report administrator delete it on the administration page.

### Printing

- **The cutoff.** The Print dialog posts `report.getReportDocument()`, which after a query carries the resolved `parameters` and `asOf`. Preview and submit both run with that `asOf`, so a print shows the same cutoff as the screen. The data fingerprint check between preview and submit then compares runs with the same cutoff.
- **The parameter line** (D6). `ReportPrintEndpoints.Render` inserts one more `<p class="report-meta">` before `</header>`, as it already inserts a `<style>`. It lists each parameter's label and resolved value, a period as "{from} to {to}", and "Data through {asOf}" in the report's zone. Its strings go in `VisitorText` with French translations.
- The paper-report **Print** link, which prints one record, does not change.

## Files

### R1

| File | Change |
|---|---|
| `plugins/InteractiveReports/src/AppBlocks.InteractiveReports.csproj` | The three IR package versions, at merge. |
| Whatever the upgrade breaks | Compile fixes, fixtures and browser tests only. |
| `docs/developing.md` | One sentence: until the release, build with IR's source. |

### R2

| File | Change |
|---|---|
| `src/AppBlocks.Sql/DataSources/SqlTemplate.cs` | `Report` (and `ReportSeconds`) kinds, parsing, where they are allowed, and the marker function for `Render`. |
| `src/AppBlocks.Sql/DataSources/SqlDialect.cs`, `OracleDialect.cs` and the other dialects | `Seconds(string marker)`, only with D4 = a. |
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
| `plugins/InteractiveReports/src/DataSources/ReportParameterDeclarations.cs` (new) | Reading, publishing checks, choices. |
| `plugins/InteractiveReports/src/DataSources/PublishedReportCatalog.cs` | Refuses `timeZone`, checks a node's `:REPORT.` names, and passes declarations to `ReadSourceReport`. |
| `plugins/InteractiveReports/src/Blocks/AppReportDefinitionStore.cs` | The zone on a node's request copy. |
| `plugins/InteractiveReports/src/Reports/ReportSourcePreviewController.cs` | The request takes the parameters. |
| `components/InteractiveReportsFormComponent/src/Blocks/InteractiveReportBlock.cs` | `Validate` and `ValidateBlocks`. |
| `src/AppBlocks.Abstractions/Blocks/IAppBlockPlugin.cs`, `src/AppBlocks.Forms/Blocks/AppBlocksValidator.cs` | `ValidateBlocks` and its call. |
| `components/InteractiveReportsFormComponent/src/Blocks/PublishedReportBlocks.cs` | Declarations (own or the source's), choices and zone in `Find`. |
| `components/InteractiveReportsFormComponent/src/InteractiveReportPresenter.cs`, `Views/Partials/ApplicationBlocks/InteractiveReportBody.cshtml` | The id, `parameter-source`, `download-only` and data attributes. |
| `components/InteractiveReportsFormComponent/src/wwwroot/App_Plugins/ApplicationBlocks/reports.js` | Mount order, and no printing on download-only. |
| `components/InteractiveReportsFormComponent/src/wwwroot/App_Plugins/ApplicationBlocks/report-state.js` | Sends the parameters to the preview, and strips `parameters` and `asOf` from the captured view. |
| `components/InteractiveReportsFormComponent/src/wwwroot/App_Plugins/AppBlocks.InteractiveReports/block-preview.js` | Download-only and follower previews. |

### R5

| File | Change |
|---|---|
| `plugins/InteractiveReports/src/Reports/ReportPrintEndpoints.cs` | The parameter line (D6). |
| `plugins/InteractiveReports/src/Localisation/fr.json`, `docs/localisation.md` | Its strings. |

## Tests

- **SQL (R2).**
  - `SqlTemplate` parses `:REPORT.` and refuses it outside a row source.
  - `DataSourceReadQuery` renders `@name` or `:name` for each dialect, and the planner binds NULL.
  - Through the IR store, a period report over a SQLite data source binds `periodStart`, `periodEnd` and `asOf`.
  - With D4 = a, `:REPORT_SECONDS.` gives the same seconds as .NET on SQLite. SQL Server, PostgreSQL and Oracle are covered by the live dialect tests where those suites run.
- **Publishing (R3, R4).** Each message above, in `ReportBlockComponentTests` and a new `ReportParameterPublishTests`, including IR's own message surfacing through `CompileManaged`, and each `ValidateBlocks` refusal.
- **`Find`.**
  - Declarations in order; Number defaults as JSON numbers.
  - Choices from a list: an empty list gives a text parameter; a failing list or one over its limit gives no report and one log line.
  - The zone set from the site setting, and left unset without it or without parameters.
  - A follower takes its source's declarations; a missing source gives no report.
- **Node.** Options with `parameters` publish and query; options with `timeZone` are refused.
- **HTTP.** The schema returns `parameters`, `timeZone` and `today`. A query echoes `document.parameters` and `asOf`. A CSV export with an earlier `asOf` keeps it. All go through the Testing client.
- **Browser.** `components/InteractiveReportsFormComponent/tests/ui/report-parameters.browser.test.mjs`:
  - a source, a follower and a download-only follower, with the follower placed first in the document;
  - Apply updates the follower;
  - the button stays disabled until the source's first result, and the saved CSV carries the source's cutoff;
  - a truncated result saves no file;
  - **Use this view** drops `parameters` and `asOf`.
- **Printing.** `ReportPrintTests`: preview and submit with parameters share `asOf` and pass the fingerprint check. With D6, the line shows the labels, the period and the cutoff.
- **Snapshots and baselines.** `SchemaCheckTests`, `PackageSchemaTests`, `BlockPreviewTests` and the definition-key baseline.

## Docs

| File | Change |
|---|---|
| `docs/interactive-reports.md` | A new section, **Report parameters**: declaring them, `:REPORT.` names, lists of values, the zone, **Parameters from**, **Download only**, and what happens to saved views and printing. Inline SQL on nodes uses IR's placeholders. |
| `docs/business-rules.md` | One paragraph under **Row restriction and bind variables** for `:REPORT.` (and `:REPORT_SECONDS.`), pointing to the section above. |
| `docs/site-integration.md` | The `AppBlocks:TimeZone` row adds report parameters. |
| `components/InteractiveReportsFormComponent/src/README.md` | One paragraph. |

## Owner decisions

- **D1. Where a block declares its parameters.** Recommended: a Block List of **Report parameter** elements (R3), as conditions and rules are declared. Alternative: a JSON text area in IR's shape, as on nodes. That is shorter to build, but it cannot pick a list of values, and editors write JSON.
- **D2. What a follower declares.** Recommended: nothing. It takes its source's declarations, so the RDAO page declares seven parameters once, not nine times. IR binds only the names a report's SQL uses, so a declared name a follower does not need costs nothing. Alternative: each block declares its own.
- **D3. Which reports get the site zone.** Recommended: only reports with parameters, and node options cannot set `timeZone`. This keeps IR's Oracle and PostgreSQL session-zone side effect (finding 1) off every other report. The RDAO portal runs on SQL Server and SQLite, so the side effect does not reach it. Separately, the IR owner could consider not pinning the session zone from `timeZone`.
- **D4. The RDAO Stages hours and Backlog age.** They need epoch seconds of the cutoff and the period's bounds. The portal now binds those itself (`rdaoStartSec`, `rdaoEndSec`, `rdaoAsOfSec`, `rdaoEndMs`), so one SQL text works on SQLite and SQL Server. IR binds only instants, and no date arithmetic is common to both databases.
  - (a) **Recommended.** `:REPORT_SECONDS.name` in AppBlocks (R2): four dialect expressions and their tests.
  - (b) Drop `TOTAL_HOURS`, `HOURS_IN_PERIOD` and `AGE_DAYS` from the CSVs and document the instants for spreadsheet arithmetic.
  - (c) Separate SQL per database for those two data sources. One set of uSync files cannot carry both.
- **D5. Metadata columns in the RDAO CSVs.** No binding gives the zone (`REPORTING_ZONE`, `OFFICE_TIME_ZONE`) or the filter summary (`APPLIED_FILTERS`, JSON built in C#).
  - Recommended: drop those three. Keep `EXPORTED_AT_UTC` (`:NOW_UTC`), `EXPORTED_BY` (`:USER_KEY`), `EXPORT_AS_OF_UTC`, `PERIOD_START_UTC` and `PERIOD_END_UTC`. **Export information** keeps its six filter columns.
  - The UTC columns are unambiguous, and the page states the zone beside the cutoff.
  - Alternative: write the zone as a literal in the SQL, a second copy of the site setting.
- **D6. Printed reports state their parameters.** Recommended: yes, one line (R5). A printed period report without its period misleads its reader. The RDAO page does not print today, so the alternative is to leave printing as IR renders it.
- **D7. The IR release.** Recommended: release IR `main` as 1.1.0 and reference 1.1.0. It adds features and changes the report document. Merge AppBlocks after that release.
- **D8. Unit and owner on the RDAO page.**
  - Recommended: **Current owner** becomes a select from a list of values over the case data (`SELECT DISTINCT CURRENT_OWNER_REF, CURRENT_OWNER FROM RDAO_REPORT_CASE WHERE CURRENT_OWNER_REF IS NOT NULL`, at most 200).
  - **Unit** stays free text, since units can pass 200.
  - Both lose today's `datalist` suggestions, which come from portal C# (`UnitChoices`, `MemberGroupChoices`).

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

IR's bar gives **Apply**, **Reset**, the presets This month, Last month and Last quarter, the "parameters changed" status and "Data through {asOf} ({zone})". These replace the portal's buttons and messages. Set `AppBlocks:TimeZone` to the office's zone.

### SQL: from `:APP.rdao*` to IR's names

The SQL lives in `Migrations/1.0.0-Current/Installation/RdaoReportQueries.cs` and `ReportingPages.cs` (mirrored in `1.0.0-Base`). The installer writes it into the export data sources.

| Today | After |
|---|---|
| `:APP.rdaoStart` | `:REPORT.periodStart` |
| `:APP.rdaoEnd` | `:REPORT.periodEnd`. Like `rdaoEnd`, this is the earlier of the midnight after the last date and the cutoff. |
| `:APP.rdaoAsOf` | `:REPORT.asOf` |
| `:APP.rdaoStartDate`, `:APP.rdaoEndDate` | `:REPORT.periodFrom`, `:REPORT.periodTo` |
| `:APP.rdaoStartSec`, `:APP.rdaoEndSec`, `:APP.rdaoAsOfSec` | `:REPORT_SECONDS.periodStart`, `.periodEnd`, `.asOf` (D4) |
| `:APP.rdaoEndMs` | `1000 * :REPORT_SECONDS.periodEnd` (D4). The age is in whole days, so whole seconds are enough. |
| `:APP.rdaoService`, `rdaoSubtype`, `rdaoUnit`, `rdaoOwner`, `rdaoStage`, `rdaoOutcome` | `:REPORT.service`, `subtype`, `unit`, `owner`, `stage`, `outcome` |
| `:APP.rdaoExported` | `:NOW_UTC`. On SQLite this binds ISO text with `T` and `Z`. |
| `:APP.rdaoUser` | `:USER_KEY` |
| `:APP.rdaoZone`, `:APP.rdaoFilters` | Dropped (D5) |
| `:APP.rdaoMemberSid` (not reporting: `RequestEvents.cs` and the intake defaults in `RequestApplication.cs`) | `:USER_SID`, which binds the same `IDataSourceUserResolver` SID |

- The guard `:APP.rdaoStart<:APP.rdaoEnd` becomes `:REPORT.periodStart<:REPORT.periodEnd`.
- An invalid period no longer binds NULL: IR refuses it before the query.
- On SQLite, check that the report views store instants in Microsoft.Data.Sqlite's form (finding 5). Today the portal binds `yyyy-MM-dd HH:mm:ss.fff`. Two text comparisons are exposed at an exact tie: `ENDED_AT>:APP.rdaoStart` in the cohort and `ENDED_AT<=:APP.rdaoAsOf` in Stages. If the stored text carries more digits than IR's, compare the `_SEC` columns there instead.
- `ReportingDefinitions` keeps writing the eight data sources and stops writing the eight `requests.export.*` report definition nodes. The blocks read the data sources, and only `reporting.js` used the nodes.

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
- `docs/Reporting.md`, `docs/design.md` and `docs/implementation-guide.md` describe the new page and CSV columns.
- Tests: `ReportingTests.cs` and `ReportingPageAccessTests.cs` move to the block reports through the Testing client. `PortalViewsTests.cs` and `tests/ui/portal-controls.test.mjs` lose the reporting cases.

`OfficeTime.cs` stays for the case code until the Cases plugin. It keeps reading `WComptDoA:TimeZone`, so the site should set that and `AppBlocks:TimeZone` to the same zone until then.

### Still not covered

- **Suggestions for Unit and Stage.** They become plain text inputs (D8).
- **The empty choice reads blank.** Today it says "All services", "All subtypes" or "All outcomes". IR draws a blank first option.
- **Reset restores the default period.** Today's **Reset filters** clears only the case filters and keeps the dates.
- **CSV file names.** Today they are `RDAO-{name}-{from}-{to}.csv`. IR names a file from the report title.
- **Row limit.** A CSV over 100,000 rows saves no file and says so. The definition nodes today set no limit (`maxRows` 0).
- **Two zone settings until the Cases plugin**, as above.

## Order and checks

1. R1, then R2, then R3 with R4, then R5. R3 and R4 share the block's files and land as one commit. Each part is one commit on its branch.
2. Before each commit:
   - `dotnet build AppBlocks.slnx -p:UseInteractiveReportsSource=true -p:InteractiveReportsRoot=<IR main>`;
   - the affected test projects with the same properties and `--filter-not-trait Category=Site`, then the site tests of the InteractiveReports plugin and component;
   - the changed browser fixtures, with `INTERACTIVE_REPORTS_ROOT` at the same IR checkout after `npm ci` and `npm run build:client`.
3. The branch merges after the IR release, in the commit that sets the package versions (D7).
4. The portal change follows the AppBlocks release that carries this plan.
5. Where LocalDB is not available, SQL Server suites are not run, and the pull request says so.
