# Interactive Reports package

`AurorisNet.Umbraco.AppBlocks.InteractiveReports` adds the **Interactive Report** block, powered by [Interactive Reports](https://github.com/auroris/AurorisNet.InteractiveReports). This page covers the block's source, who may see a report, its links to a form page, saved views, downloads, printing, storage and administration.

The package supplies the report block and its rendering partials, the report editors, the browser runtime, the JSON and download endpoints, saved views and report authorization. AppBlocks supplies the connections, data sources, forms and page access.

Reports can read a published data source backed by a table, SELECT or table-returning database function. In-memory procedures and create-only sources are unavailable in the report picker. Use a table-valued or pipelined function, or a view, when a report needs SQL pushdown. Procedure caller rules and policies apply to previews, saved views and exports as well as ordinary report reads. A policy receives deferred report arguments when the report engine has yet to bind them and must deny access if it cannot make the required decision. See [procedures in SQL data sources](data-sources.md).

## Adding a report

Install the package. Its composer registers it, and at startup it installs the report element type and data types beside AppBlocks' own.

1. Add **Interactive Report** to the allowed blocks of a Block Grid or Block List.
2. Add the block to a page and choose its source in **Table or SQL query**.
3. Configure the block's **Starting view**: columns, sorting, filters, paging and presentation.

| Source | What to enter |
|---|---|
| Table | A table or view of a connection from **Settings → AppBlocks → Connections**, listed as `DataSourceName.TableName`, with the schema where it is needed |
| Published data source | Pick the published SQL document. Its key identifies the source after a rename or move. |
| SQL query | A connection and a SELECT. The query may use `:PARAM.name` and the signed-in user's bind variables, such as `:USER_KEY` |

The source and the starting view are saved on the block. Connection credentials stay in AppBlocks' configuration.

An AppBlocks administrator (`AppBlocks.Administrator`, see [Site integration](site-integration.md)) can preview an unpublished source to configure its view, as only they may publish one. A report administrator who is not an AppBlocks administrator cannot. A preview is private to its creator, who must still be an AppBlocks administrator to read it, and expires after ten minutes.

## Who may see a report

A report block follows AppBlocks' page access and the registered data source policies.

**A report on a page without Public Access is public, export included.** An anonymous visitor can view, query and download it. Protect the page when its rows are not for everyone. [`AppBlocks:RateLimitPolicy`](site-integration.md) limits how often one visitor may do so.

- Saved views are hidden from an anonymous visitor, and printing through Documents is not offered.
- A report whose SQL uses a `:USER_` bind variable never runs for an anonymous visitor. The page shows a sign-in notice and the endpoints answer 401.
- A custom `IReportAccessPolicy` or `IDataSourcePolicy` can refuse anonymous visitors, who then get the sign-in notice. A replacement policy that wants the standard rule calls `AnonymousReportAccess.Allows`.

### Report definition nodes and configured reports

A report that is not a block, such as a report definition node or a report configured in the `InteractiveReport` section, requires an account. A report definition node's **Access** tab narrows that:

| Access | Who may open the report |
|---|---|
| **Signed-in accounts** (the default, and the meaning of an empty value) | Any signed-in Member or backoffice User |
| **Specific groups** | Members of the Member Groups picked in **Access groups** |

Report administrators keep their access, and an authorization policy named in the report's options still applies. The package lets report definition nodes sit under the **Data sources** root.

## Endpoints

| Route | Purpose |
|---|---|
| `/api/reports` | Report schema and rows for the website |
| `/api/download` | Downloads for the website |
| `/umbraco/reports`, `/umbraco/report-download` | The same for the backoffice |

The website routes use `AppBlocks:ApiRoot`, which defaults to `/api`. The two backoffice routes use `/umbraco`.

## Linking a report to a form

On the Interactive Report block, open **Form links** and choose where the buttons go.

| Workflow | Settings |
|---|---|
| Edit beside the report | Add a Form block to a Forms container on the same page. Turn on **Form is a sidebar** on the form and **Form on this page** on the report. |
| Open a separate form page | Use the **Form page** picker. Both actions open that Umbraco page. If the target form is a sidebar, it opens on arrival. |
| Create on a different page | Set **Create form page**. This overrides the destination for Create only. |

Set **Record key column** to the report column that identifies the row, such as `LINE_ID`. **Open** passes that value to the form. **Create** opens a new record. **Open label** and **Create label** change the text shown by the report. Links to a form on another page also carry `return`, the report page as the visitor has it open, so the form's Cancel and the end of a delete lead back to the report ([Return page](business-rules.md#wiring-a-custom-resource)).

A report automatically targets the only sidebar on a page, even beside an inline master form. A single form also supplies its own **Record key query parameter**. Use **Open form** or **Create form** to target a specific form on its destination page. AppBlocks stores the block key and reads the current query parameter from that form. Same-page form links and links to sidebars require an unambiguous match. Leave the destinations empty and **Form on this page** off for a report without form links.

### Master and detail on one page

On the detail Form block, open **Master/detail**. Choose the **Parent form** and the **Link field** on the detail resource. If the parent lives on another page, choose its **Parent page** first. The parent key defaults to `id` and the detail key to `detailId`. You can give either Form Interface a different **Record key query parameter**. Configure the report’s form links to target the detail form.

For an order and its lines, the parent form might use `orderId` and the line form `lineId`. Pick the order form and the line resource’s `orderId` field. At `/orders/?orderId=42` the report lists lines for order 42. Create assigns that order to the new line. Open, Save and Delete check that an existing line belongs to it. The report source must expose the link field or its mapped database column. It can still be a custom SELECT. A form needs no field block for the link. If one is added, the value is read only.

The parent form must be able to load a saved record for this visitor before the report offers detail rows or actions. The detail resource applies its own access checks. A sidebar save writes the detail immediately. For a new master and draft lines that should save together, use a Tabular form block inside the master. Existing reports with a manually configured parameter filter can keep using it.

The sidebar keeps the master’s unsaved fields in place. Saving or deleting closes it and refreshes the originating report with its current view. Cancel, Close and Escape dismiss it. A validation error leaves the sidebar open. A form used on its own has a launcher labeled with its heading. On a page where a report targets the sidebar, the report supplies the controls.

### Button visibility

Each of the two has a setting for who sees it:

| Choice | Who sees the link or button |
|---|---|
| **Public** | Everyone the report's page admits |
| **Form page decides** (the default, and the meaning of an empty value) | Those the form page lets add or change records. See below |
| **Groups** | Those in a backoffice User Group or Member Group picked under the setting. At least one group is required |
| **Hidden** | Nobody |

Every Open link choice except Hidden needs the record key column. A published block whose Open link lacks its key column offers no Open link, and the log says so once.

The backoffice group pickers store group keys. Membership is checked against the caller as AppBlocks resolves them for data sources, for Members and backoffice Users alike.

### Form page decides

The create button appears for a caller the form page lets add a record, and the open link for a caller it lets change records. Both are worked out for each request, as that caller.

| The form's Form Interface | How it decides |
|---|---|
| Selects a SQL data source | From the source's **Allow insert** or **Allow update**, its write groups, its anonymous-writes setting and any `:USER_` binding in its writes |
| Is marked **Read only** | Offers neither |
| Selects a C# form class | Asks the class's `InitializeAsync` for that caller, with the master page’s parameters for a same-page target. The button shows when the new record it returns allows `Create`. The link shows whenever it answers with a record |

A C# class decides about changing an existing record when that record loads, so the link cannot know in advance. A class that refuses the caller hides both, and a class that throws keeps both. A link to a particular form asks that form. For an ordinary page link with several inline forms, one form that allows the action is enough. A page whose forms do not resolve keeps the link.

Registered `IDataSourcePolicy` rules and a data source's backing class decide at the write itself. A caller that only they refuse sees the link, and the form then refuses the save. **The form endpoints check every write, so these settings are a convenience for readers and the form remains the rule.**

## Report parameters

A report's parameters are values the reader chooses in a parameter bar above the report, such as a period or a service. The server binds them into the report's SQL, with one cutoff, `asOf`, that fixes the moment the data is read.

### Report bind variables

The SQL of a block report's data source names the values as `:REPORT.name`. Each parameter binds its own name. A period named `period` binds `periodFrom` and `periodTo`, the first and last dates, and `periodStart` and `periodEnd`, the UTC instants that bound it: local midnight on the first date, and local midnight after the last date or the cutoff, whichever is earlier. It also binds `periodStartSeconds` and `periodEndSeconds`, the same instants as whole seconds since 1970-01-01 UTC. `periodEndMs` gives the same cutoff in milliseconds since 1970-01-01 UTC. Every report with parameters binds `asOf`, the cutoff as a UTC instant, and `asOfSeconds`.

```sql
SELECT CASE_ID, OPENED_AT, :REPORT.periodStart AS PERIOD_START_UTC
FROM CASES
WHERE OPENED_AT >= :REPORT.periodStart AND OPENED_AT < :REPORT.periodEnd
  AND (:REPORT.service IS NULL OR SERVICE = :REPORT.service)
```

- Only a row source may use them. [Business rules](business-rules.md#report-bind-variables) lists what refuses them.
- In a report, Interactive Reports binds them with their types: text, a decimal, a date, an instant or a 64-bit integer. Outside a report, such as in a form over the same data source, they bind NULL.
- The seconds are for arithmetic that must run on more than one database, such as `(:REPORT.asOfSeconds - :REPORT.periodStartSeconds) / 86400` whole days.
- **On SQLite,** an instant binds as `yyyy-MM-dd HH:mm:ss[.fffffff]` text with trailing zeros removed, the form Microsoft.Data.Sqlite writes a `DateTime` in and AppBlocks' own stamps use. Such stamps compare correctly, a tie included. SQLite binds `:NOW_UTC` in the same format.
- **Inline SQL on a report definition node** is Interactive Reports' own SQL and does not pass through AppBlocks' bind variables. It uses the database's placeholders directly, `@periodStart`, or `:periodStart` on Oracle.

### Declaring parameters

An Interactive Report block declares its parameters in **Parameters**, on its **Configuration** tab. Each is a **Report parameter**, and the list's order is the bar's order.

| Property | Meaning |
|---|---|
| **Name** | The name the SQL uses: `:REPORT.name`. A letter, then up to 29 letters, digits or underscores. Names such as `ds0` are AppBlocks' own and are refused. |
| **Type** | Text, Number, Date or Period. |
| **Label** | The field's label in the bar, 1 to 100 characters. |
| **Required** | The report runs only with a value. |
| **Default** | Text: the text. Number: a number, such as `12.5`. Date: `today` or `2026-12-01`. Period: `thisMonth`, `lastMonth` or `lastQuarter`. |
| **List of values** | Text only: the choices the bar offers. |

The bar offers **Apply**, **Reset**, the presets This month, Last month and Last quarter, and "Data through {cutoff} ({zone})".

- **Choices from a list of values** are read for each request, as the reader may read the list, as a select field's are. Each value is trimmed, and empty and repeated values are left out. A blank label shows the value.
  - Set the list's **Maximum rows** to 200 or fewer, as a parameter offers at most 200 choices; publishing refuses more. A parameter with a list has no **Default**.
  - A list with no rows, or with more rows than its **Maximum rows**, leaves a text input; the second is logged. A list that fails, or that holds a value longer than 200 characters, leaves no report, and the reader sees the report's error. Both are logged once per block.
- **The time zone.** A report with parameters reads its dates in the site's zone, **Settings → AppBlocks → Time zone** or `AppBlocks:TimeZone`, so a period starts at the office's midnight. A change applies at once. Without a site zone, the web server's zone applies. A report without parameters gets no zone.
  - **On Oracle,** a report with parameters sets the zone of the session it uses, and a pooled connection keeps it after the report returns it. Other statements on that connection then inherit it, unless Interactive Reports restores it. This changes `CURRENT_DATE`, `CURRENT_TIMESTAMP` and `TIMESTAMP WITH LOCAL TIME ZONE`, but not `:NOW`, `:NOW_UTC` or `SYSDATE`.
- **The starting view** holds no parameter values or cutoff: **Use this view** leaves them out, and publishing refuses a starting view with them. Set defaults on the parameters. The preview declares the block's parameters, or those of the report it follows.
- **Publishing refuses** a `:REPORT.` name in the SQL that no parameter binds, and Interactive Reports' own refusals, such as a default that does not fit its type, at most 20 parameters, or two names equal without regard to case.
- **A data source changed after publishing** to name a value the report's parameters do not bind leaves no report, logged once per block.

A **report definition node** declares parameters in **Report options (JSON)** as Interactive Reports' `parameters`, with fixed `choices`. Report options cannot contain `timeZone`: the site's zone applies, as for a block. A node whose data source names a `:REPORT.` value its parameters do not bind is refused.

### Reports that follow another

- **Parameters from** names another Interactive Report block on the page, by its **Heading**. The report then follows that block's parameters and cutoff and shows no bar. It declares none of its own: it takes the declarations of the report it follows, without choices. A report's SQL binds only the names it uses, so one declaration serves every report that follows it.
  - The report it follows must be in the same block value, must have parameters and must not follow another itself. Publishing says so on the follower.
  - When the report it follows is not on the page, such as one a Security condition leaves out, the follower shows that its source is missing. On the server it answers no report, logged once per block.
- **Download only** makes the block a button, labelled by its **Heading**, that saves the report as a CSV file, with a status line. The file is named after the **Heading** and the period's first and last dates, such as `Cases-2026-10-01-2026-10-31.csv`. Like other content blocks, an Interactive Report block spans 12, 8, 6 or 4 of the grid's twelve columns, so download-only buttons can sit three to a row. It needs a **Heading** and the `download` control. With **Parameters from** it saves with the values and cutoff of the report it follows, and its button waits for that report's first result; without, it shows its own bar. It has no row limit. It offers no Print link and no saved views.
- Each report's element has the id `app-report-{block key}`, and a follower's `parameter-source` names its source's. The page puts a source in the document before its followers load, wherever they are placed.

### Refreshes after a form

A report that runs again after a form in a panel saves, or that a reader returns to from a form page, keeps its parameters and takes a fresh cutoff, so the record just saved is included. A follower refreshes when the report it follows does.

### Saved views and printing with parameters

- **A saved view** keeps its parameter values and never a cutoff, so it opens with its values and a fresh cutoff. Choosing a saved view on the report with the bar changes the values, and the reports that follow it update. A follower that opens a saved view takes the current values of the report it follows. A download-only report has no saved views.
- **Changing the declarations,** by renaming, removing or retyping a parameter, makes the saved views that carry it fail to open with an error at `parameters.{name}`. There is no migration: delete such a view and save it again, or have a report administrator delete it on the administration page.
- **Printing** prints the values and the cutoff the screen shows: the Print dialog sends the report's current document, and the print runs at its cutoff. The printed header adds one line: each parameter that has a value, by its label, a choice by its label rather than its stored value, a period as its two dates, then "Data through" the cutoff on the report zone's clock, as the parameter bar shows it. If the server can neither give that zone's offset nor find the zone, the line shows the cutoff in UTC, labeled UTC. A record's paper report **Print** link does not change.

## Saved views

A saved view belongs to one identity: the Member when a Member is signed in, otherwise the backoffice User.

- Website routes use the Member session. A site that explicitly enables `AppBlocks:WebsiteIdentity:IncludeBackOfficeUsers` also accepts a backoffice session and uses the Member for ownership when both are active.
- The backoffice routes authenticate the backoffice User only, so views saved there belong to the User.
- A report block's page access applies on the backoffice routes too. The page resolves its user from every session on the request, the Member cookie included, and admits the backoffice caller when the User is among them.
- The owner key is read through `InteractiveReport:IdentityClaim` when the site sets it, as the engine stores owners. The default `IReportAccessPolicy` compares owners the same way.

Saved views that hold a chart made with Interactive Reports 1.0.8 do not open with 1.1.0, which changed how a chart is stored. There is no migration: delete such a view and save it again.

### Where saved views are stored

Saved views go in `IR_SAVED_REPORTS` on the `AppBlocksDb` connection, which opens `AppBlocks.sqlite.db` beside Umbraco's SQLite database. To store them elsewhere, set one of these. Either takes precedence over `AppBlocksDb`:

| Setting | Value |
|---|---|
| `InteractiveReport:SavedReports:Connection` | A registered connection |
| `InteractiveReport:SavedReports:DataSource` | A configured connection-string name |

The saved report administration page at `/api/reports/admin` also reads `IR_ADMINISTRATORS`. AppBlocks decides who is an administrator itself, so nothing a reader does needs that table.

Where the account may, the report store creates the tables on first use. On Oracle 11.2 that includes a sequence and a trigger behind the key. Where the account may not, **Settings → AppBlocks → Database setup** shows the permission to grant or a script to run, and either takes effect on the next request. [Database setup](database-setup.md) has the permissions for each database type.

- The script works for an account with no DDL rights. The account needs read and write on the tables, which the script grants on SQL Server and PostgreSQL.
- On PostgreSQL and Oracle, an account with no DDL rights is refused the store's DDL even when the objects exist. The store then checks that it can read the table and carries on.
- `InteractiveReport:SavedReports:AutoCreate` set to `false` stops the store from trying to create the tables.

Until the tables exist, reports load, query and export on their starting view. The **Report** actions and the saved-view selector are absent, and readers see no error. The reason is logged once, and a backoffice administrator sees a line on the block that links to the setup screen. The administration page keeps reporting failures to administrators. While the saved-view connection cannot be opened, AppBlocks waits 5 seconds before it tries the connection again, so an outage does not cost every report a connection attempt.

A site that replaces `ISavedReportStore` with its own answers for that store's storage, and the setup screen says so.

## Controls

**Controls** on a report block or a report definition node lists the controls to show, separated by spaces. Empty shows them all. The server refuses what a hidden control would do.

- The names are `search`, `columns`, `rename`, `columnSettings`, `filter`, `sort`, `pagination`, `controlBreak`, `highlight`, `aggregate`, `compute`, `groupBy`, `pivot`, `chart`, `calendar`, `savedReports` and `download`.
- A minus sign hides a control: `-chart -download` shows every control but those two.
- The Help button stays whatever the list shows. `-help` hides it.

## Row order

Rows with equal sort values keep one order from page to page when the report knows what identifies a row. That is the **Key columns** of its data source or, without them, the block's **Record key column**. A report definition node can name `keyColumns` in its options.

On SQLite, a report searches without regard to case or accents and sorts accented letters in language order, by the rules in [Text on SQLite](connections.md#text-on-sqlite).

## Downloads

**Actions → Download** offers CSV, Excel and HTML, each with all matching rows and the current report's filters, columns, labels, masks, sorting and totals. The HTML is one self-contained file in A4 portrait.

- The `InteractiveReport.Client.FileDownload` package generates the HTML. Documents and Pressroom are not needed.
- The headings and totals a file adds are in the page's language, English or Canadian French.
- Every format follows the report's `download` control and the server's export authorization.
- Each download is logged with the report's name, the format and the reader's user name, under `AurorisNet.AppBlocks.ReportActivity`. A visitor without an account is logged as anonymous.
- `POST /api/download/{name}/{format}`, and `/umbraco/report-download/{name}/{format}`, serve the file as an attachment. The format is `csv`, `xlsx` or `html`.
- A truncated or oversized result returns an error in place of an incomplete file.

## Printing

**Actions → Print** uses the optional `AurorisNet.AppBlocks.DocumentOutput.IDocumentOutputService` contract of the base AppBlocks assembly. Install `AurorisNet.Umbraco.AppBlocks.Documents` and add Pressroom configurations in its settings to offer it.

The menu item is absent when the service is missing or has no PDF or printer destination. It also follows the report's `download` control and export authorization. This package has no dependency on Documents or Pressroom and handles no Pressroom URLs, API keys or printer discovery.

The dialog offers the configured destinations, all matching rows (the default) or the current page, a paper size, an orientation and a preview.

- **Paper sizes.** A4, Letter and Legal, with the first selected. `AppBlocks:InteractiveReports:PaperSizes` lists others, in order, from `Letter`, `Legal`, `Tabloid`, `A3`, `A4` and `A5`. A print request may name any of those six.
- **Content.** The document prints the authorized server query's columns, labels, masks, filtering, sorting, grouped and pivot rows, breaks and totals. A chart prints its underlying data table, and interactive renderers become text. The footer of a current-page print identifies aggregates that cover all matching rows.
- **Formatting.** The document uses the language and culture of the request that prepared the preview and the site's time zone, or the web server's when the site sets none. The dialog takes its colours, borders and radii from the blocks' `--app-` tokens.
- **Limits.** An export limit produces an error. The report is never printed incomplete.

### Print endpoints

| Route | Purpose |
|---|---|
| `GET /api/reports/{name}/print/options` | The destinations, paper sizes and an antiforgery token |
| `POST /api/reports/{name}/print/preview` | Stores an HTML snapshot for five minutes, bound to the user, the report and the page query |
| `POST /api/reports/{name}/print/submit` | Checks export access and the data again, consumes the preview token once and calls Documents |

Both POSTs require the antiforgery token that `options` returns. Changed data or destinations require a new preview. No client-supplied HTML or report rows are submitted to Documents.

Preview tokens live in a bounded memory cache. A site with several instances needs session affinity for this flow, and an eviction or a restart requires another preview.

A PDF destination downloads a file, and Documents' HTML fallback is identified as such. A printer destination returns a submission receipt, which does not confirm physical printing. **Neither the browser nor the server retries a print request**, uncertain failures included.

A form's or report's record-level **Paper report** link is separate from printing the interactive report.

## Connections

The package uses AppBlocks' connections. Connections registered with `AddAppBlocks`, before or after this package, are available to reports, appear read-only under **Settings → AppBlocks → Connections** and can be chosen by a report block:

```csharp
using AurorisNet.AppBlocks;

umbraco.AddAppBlocks(connections =>
    connections.AddConnection("Business", services => new SqlConnection(connectionString)));
```

Customize the report engine itself with `AddAppBlocksInteractiveReports`:

```csharp
using AurorisNet.AppBlocks;

umbraco.AddAppBlocksInteractiveReports(reports =>
{
    // Interactive Reports authorization, row restrictions, context parameters or logging.
});
```

Both calls are safe to repeat. A connection added directly to the report builder is available to configured reports, report definition nodes and forms. It stays off the Connections list and a report block refuses it, so register a site's connections with `AddAppBlocks`.

To hand a builder's connections to a report engine composed without this package, call `reports.AddConnectionsFrom(connections)`.

**Oracle 11.2** and **Oracle 12+** select Interactive Reports' Oracle SQL compatibility modes, which AppBlocks shares across forms and report blocks. [Connections](connections.md#oracle-modes) describes both modes and the driver the site installs.

## Administration

**Settings → AppBlocks → Interactive Reports** lists public and private saved reports. Administrators can:

- Reassign a saved report's owner. Owner choices search backoffice Users and Members, and an account identity can be typed in.
- Delete user-created reports.
- Create public reports from configured reports, published report definitions or published report blocks.

Each change of owner is written to Umbraco's audit log with the User who made it and both owners. Ownership and deletion act on saved-report metadata, including reports whose source page is protected or removed. Viewing report data and creating public reports follow the source's page and data access rules. Configured report documents are read-only. After a concurrent change, refresh before trying again.

### Report administrators

The default report policy recognizes two backoffice User Groups, and either is enough:

- **Administrators** (`admin`).
- **Interactive Reports Administrator** (`interactiveReportsAdministrator`), when the site creates it.

The package creates no User Groups and grants no section access. Manage groups, Settings section access and memberships in Umbraco's Users section. Member Groups never grant report administration. Replace `IReportAccessPolicy` to apply the application's own rules.

## Settings

| Setting | Default | What it does |
|---|---|---|
| `AppBlocks:ReportAdministratorGroups` | none | Further backoffice User Group aliases that grant report administration |
| `AppBlocks:IncludeBackOfficeReports` | `false` | Turns on the optional backoffice reports. `AppBlocksOptions.IncludeBackOfficeReports`, through `Configure<AppBlocksOptions>`, does the same |
| `AppBlocks:InteractiveReports:PaperSizes` | `A4`, `Letter`, `Legal` | The paper sizes the Print dialog offers, in order |
| `InteractiveReport:SavedReports:Connection`, `DataSource` | `AppBlocksDb` | Where saved views are stored |
| `InteractiveReport:SavedReports:AutoCreate` | `true` | Whether the store creates its tables |
| `InteractiveReport:IdentityClaim` | `urn:appblocks:account-key` | The claim the owner key of a saved view is read through |

Configured report definitions stay in the `InteractiveReport` configuration section. The report definition APIs are in `PublishedReportCatalog`. The base package's `PublishedDataCatalog` supplies sources and lists of values.

## Building and testing

```powershell
dotnet pack plugins/InteractiveReports/src -c Release -o artifacts/packages
dotnet test --project plugins/InteractiveReports/tests
```

The build restores `AurorisNet.InteractiveReports`, `AurorisNet.InteractiveReports.AspNetCore` and `AurorisNet.InteractiveReports.Client.FileDownload` from NuGet, browser assets included. [Developing AppBlocks](developing.md#dependencies-from-sibling-checkouts) describes building against a source checkout.

To run the print tests alone:

```powershell
dotnet test --project plugins/InteractiveReports/tests -c Release --filter-class '*ReportPrintTests'
node --test components/InteractiveReportsFormComponent/tests/ui/report-print.browser.test.mjs
```
