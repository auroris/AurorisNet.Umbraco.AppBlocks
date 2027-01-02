# Adding AppBlocks to a site

How AppBlocks installs into an Umbraco site, how its blocks render and are styled, how pages with blocks are cached, every setting, and the extension points a companion package uses.

## Installation

Reference `AurorisNet.Umbraco.AppBlocks` for forms, data sources, default blocks, backoffice screens and routes. Add the feature packages your site uses: `.Attachments`, `.ScheduleFormComponent`, `.AntiSpam`, `.AccountPickers`, `.InteractiveReports`, `.Code`, `.Sql` or `.Documents`. Each optional package contains its associated blocks and services.

At startup AppBlocks installs its element types and data types through Umbraco's package importer.

- Installation needs no synchronization package and no import configuration.
- The definitions a site lacks, and their folders, are installed in one transaction. A failed installation is tried again at the next startup.
- On every start, AppBlocks resets any of its definitions that differ from the ones it ships, including removing properties a site added to them, and leaves matching definitions alone. To customise a block, make a copy of it. A site that must keep its own version of a definition registers it with `SiteOwnsDefinition`, as [Developing AppBlocks](developing.md#definitions-a-new-version-changes) describes.
- Automatic installation follows `Umbraco:CMS:PackageMigration:RunSchemaAndContentMigrations`.
- The types sit under **AppBlocks** folders in the Data Types and Document Types trees, with subfolders for Forms, Data sources and Interactive Reports.

**Settings → AppBlocks → Definitions** shows which package definitions are installed, and which differ from their package definitions. **Reinstall** resets every definition to the installed package, and **Uninstall** removes them all. [Developing AppBlocks](developing.md#who-owns-the-definitions) describes both. Its [Reinstall](developing.md#reinstall) section covers what **Uninstall** removes and when it refuses.

AppBlocks does not support load-balanced (multi-server) sites at this time. Run it on a single server. The [health check](#health-check) warns when Umbraco reports a server role that shows several servers.

Install `AurorisNet.Umbraco.AppBlocks.InteractiveReports` for interactive reports and `AurorisNet.Umbraco.AppBlocks.Documents` for documents. Each depends on AppBlocks and registers itself. See the [Interactive Reports](interactive-reports.md) and [Documents](documents.md) guides.

## Rendering

A site that renders blocks with Umbraco's `blockgrid/Components` or `blocklist/Components` partials shows the Forms container with no change, because AppBlocks ships a partial for it in both folders.

A site with another rendering convention invokes the `AppBlocksBlock` view component with `block`, a `BlockGridItem`, or `listItem`, a `BlockListItem`. Pass `page` when rendering outside the current routed page.

```cshtml
@await Component.InvokeAsync("AppBlocksBlock", new { block = Model })
```

## Styling

`App_Plugins/ApplicationBlocks/runtime.css` styles forms, their fields and tabular rows. The blocks of other components load their own stylesheets and use the same custom properties. The blocks inherit the site's font and base size. Colours, radii and shadows are custom properties with an `--app-` prefix.

The defaults are declared on `:where(:root)`, which has no specificity. A site's own rule that sets a token on `:root` or on `.application-blocks` therefore wins wherever its stylesheet loads. Restyle the blocks by setting tokens:

```css
.application-blocks {
    --app-accent: #5143a3;        /* buttons, links, focus rings and today's column */
    --app-accent-strong: #3f3482; /* the primary button on hover */
    --app-accent-soft: #eeebf8;   /* tinted backgrounds: new rows, today's column */
    --app-radius: .5rem;          /* the form card and regions */
    --app-radius-sm: .25rem;      /* controls, buttons and tables */
}
```

The top of the stylesheet lists every token: the surfaces (`--app-surface`, `--app-surface-2`, `--app-surface-3`), the borders, the text colours (`--app-text`, `--app-muted`), the danger colours for errors and the Delete button, `--app-shadow` and `--app-focus`.

`--app-focus` is a focus ring computed from `--app-accent` on the root. A site that sets `--app-accent` on `.application-blocks` only must set `--app-focus` there as well, such as `--app-focus: 0 0 0 3px color-mix(in srgb, #5143a3 28%, transparent)`.

### The form's frame

| Token | Default |
|---|---|
| `--app-form-max-width` | `72rem` |
| `--app-form-padding` | `1.75rem`, and `1.15rem` on narrow screens |
| `--app-form-background` | `--app-surface` |
| `--app-form-border` | `1px solid` in `--app-border` |
| `--app-form-radius` | `--app-radius`, and `--app-radius-sm` on narrow screens |
| `--app-form-shadow` | `--app-shadow` |

A form with no card around it sets three of them:

```css
.application-blocks { --app-form-padding: 0; --app-form-border: 0; --app-form-shadow: none; }
```

A form whose **Label position** is `left` puts each label beside its input. A field narrower than 26rem, which includes every field on a phone, stacks its label above the input.

### Schedules and layout classes

A schedule's bar colours are `--ah-schedule-kind-1` to `--ah-schedule-kind-8`, and `--ah-schedule-marker-height` is the height of a marker band. The [Schedule block guide](../components/ScheduleFormComponent/src/README.md) describes the columns that colour rows and bars from data.

The `ah-*` classes (`ah-grid`, `ah-layout`, `ah-region`, and each block's title and help) are for the site's theme to style. Inside `.appblocks-native` the stylesheet styles them itself, so a site with no theme still gets a grid, column layouts and framed regions.

### Content Security Policy

AppBlocks markup carries no `style` attributes. Grid columns and spans come from `data-` attributes that `runtime.css` maps to Umbraco's grid custom properties: columns and column spans up to 24, and row spans up to 12. A larger value lays out as 12 columns, fills its row, or takes one row. A hidden block has the `hidden` attribute and the class `app-block-invisible`. A Schedule writes its positions and colours in one `style` element that carries the request's nonce.

A site sets that nonce in `HttpContext.Items` under the key `AppPageAssets.CspNonceItem` (`CspNonce`), which AppBlocks' script tags carry too. `style-src` with the nonce is enough. `style-src-attr 'unsafe-inline'` is not needed.

### Scripts for a site's own pages

Two runtime modules are public. Importing either one mounts nothing.

- `App_Plugins/ApplicationBlocks/data-api.js` sends requests to AppBlocks' endpoints with the visitor's cookies and the site's path base. The [API endpoints guide](api-endpoints.md#calling-endpoints-from-a-page) lists its exports.
- `App_Plugins/ApplicationBlocks/schedule.js` builds a schedule's bars and row labels on a table the page lays out. The [Schedule block guide](../components/ScheduleFormComponent/src/README.md#a-schedule-of-your-own) describes the markup.

`runtime.js` is the module the blocks load. It mounts every block on the page, and it exports `mount(root)` for markup added after the page has loaded, such as a tab's content or a partial update. Call `mount(element)` once the element is in the document. Calling it again mounts only what is new. It returns a function that releases what it mounted, to call before the markup leaves the page.

A script that changes a form's record through another endpoint, such as a block that saves part of the record itself, tells the forms on the page with an event on the document: `document.dispatchEvent(new CustomEvent("app-form:refresh"))`. Each form that shows a saved record and holds no unsaved edits then reads its record again, as when the page loaded. A form with unsaved edits keeps them and shows the change after its next save.

### Texts

The blocks' own texts, such as **Saved.** and **Delete this record?**, come in English and French, chosen by the culture Umbraco serves the page in. [Localisation](localisation.md) lists every text and how to replace it.

## Previews in the backoffice

In a block grid, each AppBlocks block shows a preview in place of Umbraco's default card. Full width, Three columns and their form layout variants keep Umbraco's card and their areas.

A preview keeps Umbraco's header, with the block's icon, label, **Not published** tag and edit link. Beneath it the preview draws the block's content, then the block's areas:

- A field's card shows its authored label or, when that is empty, its binding. The preview shows a disabled control with its placeholder, default value and help text.
- Rich text and HTML appear as authored. CSS and JavaScript show a line count. Open the block to edit the full source.
- A form region shows its heading. Its disclosure button folds the region for the current editor tab. Editors can fold a region and navigate away without saving.
- A form shows its publish validation errors above its fields. Follow a location to open that block in Umbraco. A duplicate binding lists every occurrence under its enclosing region.
- Forms, tabular forms, schedules, attachments and the anti-spam check appear as representative markup that names the form class or data source they use.
- A Forms container shows the forms inside it. A form's Form Interface shows the same preview inside its single-block property.
- With Interactive Reports installed, a report shows its heading, buttons and the columns of its starting view.

The backoffice sends the working form to the AppBlocks publish validator when its layout or values change. Rendering the preview never submits a form or runs an authored script or report action. Authored HTML is sanitized and drawn in a sandboxed frame with same-origin stylesheets and images.

### Replacing a preview

Each preview is a `blockEditorCustomView` extension registered for `block-grid`, with the alias `AppBlocks.Preview.<content type alias>`, such as `AppBlocks.Preview.appHtml`. The Form Interface's single-block preview is `AppBlocks.Preview.appFormInterface.Single`, and the report preview is `AppBlocks.Reports.Preview.appReport`.

AppBlocks leaves each view's `weight` unset, which is 0. A block editor shows the custom view with the highest weight, so a site replaces a preview by registering its own view for the same `forContentTypeAlias` and `forBlockEditor` with a higher weight:

```json
{
  "type": "blockEditorCustomView",
  "alias": "MySite.Preview.appHtml",
  "name": "HTML preview",
  "element": "/App_Plugins/MySite/html-preview.js",
  "forContentTypeAlias": "appHtml",
  "forBlockEditor": "block-grid",
  "weight": 100
}
```

Naming `AppBlocks.Preview.appHtml` in the view's `overwrites` removes AppBlocks' view. To return a block to Umbraco's default card, an `appEntryPoint` excludes the preview: its `onInit(host, extensionRegistry)` calls `extensionRegistry.exclude("AppBlocks.Preview.appHtml")`.

### Making previews look like the site

`App_Plugins/ApplicationBlocks/block-preview.js` exports two arrays that every preview reads when it draws. A site adds to them from an `appEntryPoint`:

- `previewStylesheets` holds stylesheet URLs. It starts with AppBlocks' runtime stylesheet, and a site adds its frontend stylesheet.
- `previewStyles` holds CSS text applied after the stylesheets and the preview's own rules. A site adds preview-only overrides, such as showing every panel of a component that its pages reveal with script.

Relative URLs resolve against the site root, path base included.

```js
// App_Plugins/MySite/preview-styles.js, registered as an appEntryPoint
import { previewStylesheets, previewStyles } from "../ApplicationBlocks/block-preview.js";

export function onInit() {
    previewStylesheets.push("css/site.css");
    previewStyles.push(".tab-panel{display:block}.carousel-controls{display:none}");
}
```

### Previews for another package's blocks

A package previews its own blocks by extending `BlockPreview` from the same module, which gives them the same header, frame, sanitizer and areas.

A subclass overrides `renderContent(alias, content, settings)`. It receives the block's content and settings values by property alias and returns markup as a string, or an empty string to show the header and areas alone. `App_Plugins/ApplicationBlocks/preview-model.js` has the helpers AppBlocks' previews use, such as `escape`, `heading`, `note`, `button` and `table`. `this.mediaImage(value)` draws a media picker's image.

The package defines its element and registers manifests for its own content type aliases only:

```js
// App_Plugins/MyPackage/block-preview.js
import { BlockPreview } from "../ApplicationBlocks/block-preview.js";
import { heading, note, escape } from "../ApplicationBlocks/preview-model.js";

export default class QuotePreview extends BlockPreview {
    renderContent(alias, content, settings) {
        return heading(content.title) + `<blockquote>${escape(content.quote)}</blockquote>` + note(content.author || "Add an author.");
    }
}
customElements.define("my-package-block-preview", QuotePreview);
```

```json
{
  "type": "blockEditorCustomView",
  "alias": "MyPackage.Preview.myQuote",
  "name": "Quote preview",
  "element": "/App_Plugins/MyPackage/block-preview.js",
  "forContentTypeAlias": "myQuote",
  "forBlockEditor": "block-grid"
}
```

The header follows the manifest's `forBlockEditor`: `block-list` and `block-single` get those editors' headers and no areas, and any other value gets the grid's. These are Umbraco's `UMB_BLOCK_GRID`, `UMB_BLOCK_LIST` and `UMB_BLOCK_SINGLE` values. They differ from property editor aliases such as `Umbraco.BlockGrid`, which stored block layouts use.

A package whose blocks can sit inside a Forms container also registers how to draw them there. From an `appEntryPoint` it calls `nestedBlockPreviews.set("myQuote", (content, settings) => markup)`, with `nestedBlockPreviews` imported from the same module. AppBlocks resolves each saved element key to its alias using the installed definitions and the site's element types.

## Access and caching

### Who reaches a block

Umbraco's Public Access on the page is the baseline. A block on a protected page refuses whoever the page refuses. On a page without Public Access, an anonymous visitor reaches the page's interactive blocks, and whatever is behind each block decides what they get:

- **A C# form class with no check of its own is public.**
- A SQL data source has an **Access** setting: **Public**, which follows the page, **Not public** or **Specific groups**. Anonymous writes also need **Allow anonymous writes** on the source.
- A query or row restriction that uses a `:USER_*` value requires sign-in.
- Paper report downloads require a signed-in account.

Blocks also work for a signed-in Umbraco Member or backoffice User. Backoffice administrators receive no application permissions automatically. The [business rules guide](business-rules.md#where-each-rule-belongs) describes every layer, and how a site admits someone Umbraco refuses with an `IProtectedPageAdmission`.

### Page cache headers

`AppBlocks:NoStorePages` controls the cache headers AppBlocks adds to pages:

| Value | Behavior |
| --- | --- |
| `AppBlocksPages` (default) | Sends `no-store` and prevents output-cache storage for a page with a block whose output depends on who asks: a block with Visibility, Security or Read Only conditions, a form, attachments, a schedule, a tabular form, or a companion's block that requires a user or varies by data. The page's Public Access login and denied responses get the same headers. A page of content blocks alone is cached as Umbraco and the site decide. |
| `AllPages` | Applies that behavior to every page Umbraco routes. |
| `Off` | The site and Umbraco control caching. Evaluating visitor or item-based block Security or Read Only conditions still sets `no-store` and prevents output-cache storage. |

```json
{ "AppBlocks": { "NoStorePages": "AppBlocksPages" } }
```

### Endpoint cache headers

The blocks' own endpoints, below `/api` or `AppBlocks:ApiRoot`, send `no-store` in every mode. An output cache policy the site adds still applies to them, so exclude them from it. [API endpoints](api-endpoints.md), below `/api/data` or `AppBlocks:ApiBasePath`, send `no-store` too.

Antiforgery and other middleware of the site may set cache headers of their own, including when the setting is `Off`.

A cookie for a disabled or locked-out account is refused on every page, open pages included. AppBlocks never treats such a caller as an anonymous visitor.

## Settings

AppBlocks runs with no configuration. `src/AppBlocks/SettingsSchema/appsettings-schema.AppBlocks.json` describes these settings for an editor that reads JSON schemas.

| Setting | Default | What it does |
| --- | --- | --- |
| `AppBlocks:NoStorePages` | `AppBlocksPages` | Which pages AppBlocks keeps out of caches. See [Page cache headers](#page-cache-headers). |
| `AppBlocks:ApiRoot` | `/api` | Where forms, attachments, tabular forms and the antiforgery token endpoint answer, and the path `IsApiRequest` treats as API-style. Pages with blocks carry it in an `appblocks-api-root` meta tag, which the runtime and `data-api.js` read. The website's reports, downloads and paper reports also use this root. The backoffice uses `/umbraco/reports` and `/umbraco/report-download`. |
| `AppBlocks:TimeZone` | none | The site's time zone, as an IANA id such as `America/Edmonton`. Date-and-time fields, date-time text, the Today button, documents and reports with parameters then use its clock, not the browser's or the web server's. Unset, they behave as before. Set here, it wins over **Settings → AppBlocks → Time zone**, which keeps its value in `App_Data/AppBlocks/site.json` on each server: a site with several servers sets it here. A value that is not an IANA id stops the start. |
| `AppBlocks:SqliteSortCulture` | `fr-CA` | The culture whose rules sort text on SQLite, such as `en-CA`. See [Text on SQLite](connections.md#text-on-sqlite). A value that names no culture stops the start. |
| `AppBlocks:ApiBasePath` | `/api/data` | Where [API endpoints](api-endpoints.md#base-path) answer. |
| `AppBlocks:ApiEndpoints:MaxRouteSegments` | `8` | The most segments an API endpoint's route may have. |
| `AppBlocks:AdministratorGroups` | none | Extra backoffice groups with AppBlocks administrator rights, including procedure deployment and C# editing. Umbraco Administrators and the `appBlocksAdministrator` group already have these rights. |
| `AppBlocks:CodeDirectory` | `AppBlocks/Code` | The [C# code](../plugins/Code/src/README.md) folder. |
| `AppBlocks:Code:CSharp` | `true` | Compile the folder in any environment with a usable site-provided Roslyn compiler. |
| `AppBlocks:Code:ReadOnly` | `false` | Refuse editor changes and procedure tests. Existing code and procedures still run. |
| `AppBlocks:Code:MaxFileBytes` | `1048576` | Largest accepted C# file, in bytes. |
| `AppBlocks:Code:MaxFiles` | `2000` | Maximum number of C# files. |
| `AppBlocks:Procedures:MaxBodyBytes` | `1048576` | Largest POST body a routed procedure accepts, in bytes. |
| `AppBlocks:Procedures:CommandTimeoutSeconds` | `30` | Timeout for procedure commands. Zero waits indefinitely. |
| `AppBlocks:DataRoot` | the content root | The folder whose `App_Data` holds AppBlocks' settings files and its fallback database files. |
| `AppBlocks:Forms:MaxBodySize` | `1048576` | The largest form submission, in bytes. A larger one is answered with 413. |
| `AppBlocks:DataSources:CommandTimeoutSeconds` | `30` | How long a data source statement may run. `0` waits without limit. A statement that runs out of time is answered with 503. |
| `AppBlocks:DataSources:MaxChanges` | `200` | The most row changes in one tabular save, or in one block's rows of a form's save. |
| `AppBlocks:DataSources:ReceiptLifetimeMinutes` | `15` | How long a create receipt is kept, so that a retried create returns its record. See [Concurrency and duplicate submissions](business-rules.md#concurrency-and-duplicate-submissions). |
| `AppBlocks:DataSources:ReceiptCapacity` | `10000` | How many create receipts the in-memory store holds. |
| `AppBlocks:Tabular:MaxRows` | `1000` | Maximum rows per record when listing or saving. A save that would exceed the block or site limit is rolled back. |
| `AppBlocks:Schedule:MaxDays` | `400` | The longest window of day columns. |
| `AppBlocks:Schedule:MaxHourDays` | `31` | The longest window of hour columns, in days. |
| `AppBlocks:Schedule:MaxRows` | `2000` | The most rows a schedule reads. |
| `AppBlocks:Schedule:MaxBars` | `5000` | The most bars a schedule reads. |
| `AppBlocks:Schedule:WeekendDays` | Saturday and Sunday | The days a schedule shades as the weekend, such as `["Friday", "Saturday"]`. |
| `AppBlocks:AntiSpam:<service>:SiteKey`, `SecretKey` | none | [Anti-spam](../plugins/AntiSpam/src/README.md) keys. The settings screen cannot change a key set here. |
| `AppBlocks:AntiSpam:VerifyHostname` | `true` | Refuses a token that the service says was solved on another host. Set it to `false` behind a proxy that hides the request's host from the site, or with a service's published test keys. |
| `AppBlocks:EnableRuntimeCompilation` | unset | Obsolete. An explicit `false` disables compilation when `AppBlocks:Code:CSharp` is unset. |
| `AppBlocks:WebsiteIdentity:IncludeBackOfficeUsers` | `false` | Include signed-in backoffice users when resolving a website identity. |
| `AppBlocks:AllowSystemConnectionsInReportBlocks` | `false` | Allow report blocks to query system connections. |
| `Attachments:MaxFilesPerOwner` | `50` | Maximum active files per record or pending submission. Zero disables the count limit. |
| `Attachments:MaxTotalBytesPerOwner` | `104857600` | Maximum combined active file size in bytes per record or pending submission. Zero disables the size limit. |
| `Attachments:MaxStoredBytesPerOwner` | twice `MaxTotalBytesPerOwner` | Maximum combined size in bytes per record or pending submission with its removed files, which keep their space until an administrator purges them. Zero disables it. |
| `AppBlocks:RateLimitPolicy` | none | Name of an ASP.NET Core rate limiter policy registered by the host. Enable `UseRateLimiter` after routing. Applies to forms, tabular data, APIs, antiforgery, attachments, the website's report queries, saved views, downloads and printing, and paper reports. The report viewer's script and help files and the backoffice's own report addresses are not limited. For public uploads, partition by client IP and allow for multiple files and list refreshes per form. A report sends several requests as it opens and one for each search, sort and page. |
| `Attachments:MaxAnonymousPendingFiles` | `500` | Maximum anonymous pending files across the store, including removed files awaiting cleanup. |
| `Attachments:MaxAnonymousPendingBytes` | `1073741824` | Maximum combined anonymous pending bytes across the store. |
| `Attachments:AllowAnonymousPendingWithAntiSpam` | `false` | Allow anonymous pending uploads before a form with Anti-spam has been submitted. |
| `Attachments:Connection` | `AppBlocksDb` | The database that stores uploads. See [Connections](connections.md). |
| `Attachments:MaxFileSize` | `26214400` (25 MB) | The largest file any Attachments block accepts, in bytes. |
| `Attachments:AllowedExtensions` | excludes executable and script types | The extensions every Attachments block is limited to, such as `[".pdf", ".png"]`. Set it before the site takes its first file; see [File types](#file-types). |
| `Attachments:RetentionDays` | `30` | How long a removed file stays before an administrator's purge deletes it. |
| `Attachments:PendingLifetimeHours` | `24` | How long a file uploaded to an unsaved record waits for the save. An hourly Umbraco job deletes expired pending uploads, and pending-file requests run the same cleanup at most once a minute for each server process. |

The companions add settings of their own: `AppBlocks:ReportAdministratorGroups`, `AppBlocks:IncludeBackOfficeReports` and `AppBlocks:InteractiveReports:PaperSizes` in the [Interactive Reports](interactive-reports.md) guide, and `AppBlocks:Documents:*` in the [Documents](documents.md) guide.

### File types

Without `Attachments:AllowedExtensions`, an Attachments block takes every type except Umbraco's disallowed upload extensions and a list of executable and script types. No such list is complete: it leaves out `.jar`, `.iso`, `.chm`, `.msix` and Office files with macros, such as `.docm`, among others. Name the types the site needs instead. Most sites that collect documents and pictures need no more than these:

```json
{
  "Attachments": {
    "AllowedExtensions": [ ".pdf", ".docx", ".xlsx", ".pptx", ".odt", ".ods", ".txt", ".csv", ".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic" ]
  }
}
```

The setting applies to new uploads and renames. Files stored earlier stay available. A block's own list can narrow the site's list and cannot add to it. The check reads the file name's extension and not its contents, so keep a malware scanner on the computers that open the files.

## Companion packages

A companion package adds blocks, controllers, content nodes and pages of its own beside the ones AppBlocks provides. Each AppBlocks plugin ships its services alongside the block definitions, views and browser assets that use them.

### Blocks

A companion adds a block by registering an `IAppBlockPlugin`, as each of AppBlocks' components does. These members control page caching and where editors can place the block.

| Member | When true |
| --- | --- |
| `RequiresUser` | The block acts for the signed-in person, as a report does. Its page is kept out of caches. |
| `CanNestInForm` | Publishing allows the block inside a form. The default is `!RequiresUser`. |
| `VariesByData` | The block's output can change without a publish, such as a public list read from a database. Its page is rendered for each request and kept out of caches. |

`VariesByData` answers `RequiresUser` unless the plugin implements it. A public block that reads a database sets `VariesByData` and leaves `RequiresUser` false.

```csharp
public sealed class NoticesBlock : IAppBlockPlugin
{
    public string Alias => "noticeBoard";
    public string ViewPath => "~/Views/Partials/Notices/Board.cshtml";
    public bool RequiresUser => false;
    // The notices come from the database, so a cached copy of the page would go stale.
    public bool VariesByData => true;
    public void Validate(JsonElement block, List<string> errors) { }
}
```

A block can implement `FieldsOf` to identify the fields it writes or mirrors, `OccupiesCell` to control grid placement and `RendersQueryValues` to refresh a panel when its query changes. `LoadAsync` prepares data for the synchronous `Validate` and `ValidateForm` callbacks. `RequiresGridAllowance` answers true, so a published form refuses a saved block that its grid no longer allows; the blocks of AppBlocks' default packs answer false.

#### Field blocks

A block that binds one field of its form's resource, as a text box or a select does, implements `IAppFieldBlock`. The form renders the field's frame, its label, required mark, help text and error line, around the block's view, and passes the view an `AppFieldControl` with the field, its id, binding, kind, label and what the form decided: read only, locked, required, several values, the default. The form calls `IAppFieldBlock.PrepareControl` before rendering the label. By default the label points to the field id. A composite control can return an `AppFieldPresentation` with the id of its visible input, or `null` as the target when a display link names itself with `aria-labelledby`. The view receives the same presentation through `AppFieldControl.Presentation` and can read `LabelFor`. A hidden field renders as a hidden input without the block's view.

| Member | What the form engine asks |
| --- | --- |
| `Accepts(field, settings)` | Whether the block can bind the resource field, such as a number box a `number` field |
| `Writes` | Whether a submitted value may change the record. A block that only shows its field answers false |
| `OffersChoices` | Whether the block offers the field's choices or those of the list of values in its `listOfValues` property |
| `StoresMultipleValues(settings)`, `AllowsFreeText(settings)` | Whether a value holds several items as one line of CSV, and whether it may be typed text in place of a choice |
| `Check(value)` | Why a submitted value is refused beyond its field's kind, or null |
| `Kind(field, settings)` | The kind the page runtime reads from the field's `data-kind` |
| `ValueKind` | The kind of value the block edits when no resource describes its field |

`AppBlockSettings` reads the block's saved properties the same way from a published element and from a block value being validated. A field block's page script registers its control through `registerFormPart` in `App_Plugins/ApplicationBlocks/form-coordination.js`; a part that names its field with `field` is shown and refreshed with it (the `FieldControl` type in `contracts.js`).

For a block that can appear in a form, inject `AppPageAssets Assets` into its Razor view. Register styles with `Assets.AddStylesheet` and declare the URL of a provider's external classic script with `Assets.WidgetScript`. Emit the block's module as shown below. These declarations let a side panel load the assets when a record condition first reveals the block.

```cshtml
<script type="module" src="@Assets.Module(Url.Content("~/App_Plugins/MyPlugin/block.js"))" nonce="@AppPageAssets.Nonce(Context)"></script>
```

### Form submissions

Register an `IFormSubmissionGate` to check a form before it reads or writes a record. Gates run in registration order. A refusal stops processing. Deletes remove gate-specific controls before passing the data to the resource.

A companion whose blocks sit in a form can check and rewrite the submitted values on the server by registering an `IFormSubmissionProcessor`. `ProcessAsync` receives the form, the submitted values, the stored record and the execution context. It runs after admission, antiforgery and field validation, and before the record is saved. It returns the values to save, or a `FormResult` that refuses the submission. A processor changes only the fields its own blocks bind.

### Controllers for signed-in Members

A companion's API controller for signed-in Members uses the `AppBlocks.Member` authorization policy, `AppBlocksAuthorization.MemberPolicy`. The policy reads Umbraco's Member cookie and admits a Member whose account is approved and not locked out. It reads the account on every request.

The policy answers an API-style request with a status a script can act on:

| Caller | API-style request | Any other request |
| --- | --- | --- |
| No Member session | 401 | Umbraco's redirect to the login page |
| A Member who is locked out or unapproved | 403 | Umbraco's access-denied redirect |

A backoffice User without a Member session counts as having no Member session.

A request is API-style when one of these holds, and `AppBlocksAuthorization.IsApiRequest(httpContext)` gives the same answer to a site's code:

- Its path is under the blocks' API root, `/api` unless `AppBlocks:ApiRoot` moves it.
- Its controller is an `[ApiController]`.
- It accepts JSON.
- It carries `X-Requested-With: XMLHttpRequest`.

**Antiforgery.** A signed-in Member's script gets a token from `GET /api/antiforgery/token`, below the API root. `AppBlocksAuthorization.AntiforgeryTokenPath(configuration)` gives the path. The endpoint answers `{ "token": "...", "headerName": "RequestVerificationToken" }` with `Cache-Control: no-store`, and 401 to anyone else. The token is bound to the Member, so it validates on a controller under the policy. Send it in the named header with each change:

```csharp
using AurorisNet.AppBlocks.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

[ApiController]
[Route("api/notices")]
[Authorize(Policy = AppBlocksAuthorization.MemberPolicy)]
public sealed class NoticesController(NoticeStore notices) : ControllerBase
{
    [HttpGet]
    public IActionResult List() => Ok(notices.ForMember(ApplicationAccessPolicy.UserKey(User)));

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Post(NoticeInput input) => Ok(notices.Add(input));
}
```

`memberRequest` in `App_Plugins/ApplicationBlocks/data-api.js` does this for a page's script. It fetches the token once per page and sends it with every method except GET and HEAD. A refusal rejects with an `ApiError` whose `status` is 401 or 403:

```js
import { memberRequest, errorText } from "/App_Plugins/ApplicationBlocks/data-api.js";

const status = document.getElementById("notice-status");
try {
    await memberRequest("/api/notices", { method: "POST", body: { title: "The car park is closed on Friday" } });
} catch (error) {
    status.textContent = errorText(error, "The notice could not be posted.");
}
```

A mapped endpoint takes the same policy with `RequireAuthorization(AppBlocksAuthorization.MemberPolicy)`. The policy decides only that the caller is a current Member. The controller decides which Members may do what.

### Backoffice controllers for administrators

A companion's management API controller for administrators takes the `AppBlocks.Administrator` policy, `AppBlocksAuthorization.AdministratorPolicy`, as AppBlocks' own Settings screens do.

The policy admits an approved, unlocked backoffice User in Umbraco's Administrators group, `appBlocksAdministrator` or a group named in `AppBlocks:AdministratorGroups`. It checks the account on every request and answers anyone else with 403. Management controllers also require backoffice authentication.

```csharp
using AurorisNet.AppBlocks.Authentication;
using Microsoft.AspNetCore.Authorization;

[VersionedApiBackOfficeRoute("notices/settings")]
[Authorize(Policy = AppBlocksAuthorization.AdministratorPolicy)]
public sealed class NoticeSettingsController(NoticeSettings settings) : ManagementApiControllerBase
{
    [HttpGet]
    public IActionResult Get() => Ok(settings.Read());
}
```

Where the policy applies in AppBlocks itself:

- The connection list, database types and business rules guide are open to every backoffice user. The table list requires `AppBlocks.Administrator`.
- The data source and API endpoint **Test** actions require the policy, because they run the current SQL before it is saved or published. They also require Content section access and permission to update the node, or to create under the parent of a new node. An editor who is not an AppBlocks administrator sees a note in place of the Test button.
- [Procedures and C#](procedures.md) use this policy directly. Review group membership before upgrading. Keep `procedures.json` beside `connections.json` in `App_Data/AppBlocks` under the configured data root and deploy these files and the code folder to each server.
- The Interactive Report block's **Configure view** preview requires the policy, since it runs the block's unpublished source.
- Publishing a SQL data source, an API endpoint, a report definition, a list of values with its own SQL, or a page whose Interactive Report source changed takes the same rule. A publish with nobody signed in, such as a scheduled release, goes ahead only when the node was last saved by Umbraco's super user or by an AppBlocks administrator; otherwise an administrator must publish it.

`GET /umbraco/management/api/v1/appblocks/administrator` answers `{ "allowed": true }` or `false` for the signed-in User. A companion's screen can use it to hide what only administrators may use.

### Names a companion owns

A companion registers the names it owns from its own registration, through `builder.AddAppBlocks(appBlocks => ...)`:

- `AddKeySegmentContentType("alias")` gives the nodes of a document type a URL segment made from their own key, as data source nodes have. A definition node named like a page then never takes that page's URL. The reports companion registers its report definitions this way.
- `ReserveConnectionName("name")` stops the Connections screen from saving a connection under a name the companion opens through its own factory.

### Reporting to the health check

A plugin adds a line to the [health check](#health-check) by registering an `IAppBlocksHealthContributor`, which has a `Label` and `ProblemsAsync(ct)` returning problem strings. To give each line a severity and to offer actions, register an `IAppBlocksHealthReporter` instead. Its `ReportAsync(ct)` returns `AppBlocksHealthLine` values, each with an `AppBlocksHealthSeverity` (`Information`, `Warning` or `Error`), a message and optional `AppBlocksHealthAction` buttons (alias, name, description). An empty report reads as ready. `ExecuteActionAsync(alias, ct)` runs an action and answers with a line. It runs only for an AppBlocks administrator, and only on the contributor that offered the action.

### Nodes a package generates

API endpoints, lists of values and data sources are content nodes that editors publish. A package that generates some of them from code installs them with `OwnedNodeInstaller`. An `OwnedNode` identifies the definition by a fixed key. Use `OwnedNodes.SqlDataSource`, `ListOfValues`, `ApiEndpoint` or `SqlApiEndpoint` to write the editor values.

The Reports companion's `OwnedReports.FromDataSource` and `FromSql` take a `ReportDefinitionSpec` with the report alias, title and access. Choose `ReportAccess.SignedInAccounts` for any signed-in account or `ReportAccess.SpecificGroups` with the allowed Umbraco member group keys in `AccessGroups`. Set `Controls`, `MaxRows`, `DefaultPageSize` and `MaxPageSize` to override the report defaults. For an `appReport` block, `OwnedReports.StartingView` builds its `initialState` JSON from columns, labels, sort rules and filters.

AppBlocks publishes `AurorisNet.AppBlocks.Setup.AppBlocksReadyNotification` once during startup at `RuntimeLevel.Run`, after ensuring the package definitions and applying grid and list allowances. Subscribe to it when installing content that uses those types. Register this handler with `builder.AddNotificationAsyncHandler<AppBlocksReadyNotification, NoticeDefinitions>()` in your Umbraco composer.

```csharp
using AurorisNet.AppBlocks.Setup;

public sealed class NoticeDefinitions(IServiceScopeFactory scopes) : INotificationAsyncHandler<AppBlocksReadyNotification>
{
    public Task HandleAsync(AppBlocksReadyNotification notification, CancellationToken ct)
    {
        // A scope of its own, as the publish checks the installer runs use scoped services.
        using var scope = scopes.CreateScope();
        var installer = scope.ServiceProvider.GetRequiredService<OwnedNodeInstaller>();
        var dataSources = installer.EnsureDataSourcesRoot();
        installer.Install([
            OwnedNodes.SqlApiEndpoint(NoticesEndpointKey, "Notices API", dataSources, "notices.current",
                "notices", "NoticesDb", NoticeRules.CurrentSql, DataSourceAccess.Public),
        ]);
        return Task.CompletedTask;
    }
}
```

`EnsureDataSourcesRoot` returns the key of the published **Data sources** node at the content root, which is the parent of data sources, lists of values and API endpoints. It publishes an existing node that is unpublished. On a site with none, it creates and publishes one under the key `OwnedNodeInstaller.DataSourcesRootKey`.

The installer stores a SHA-256 fingerprint of each node's definition in Umbraco's key-value table, under `AppBlocks:OwnedNode:<key>`:

- When the definition has the stored fingerprint, the installer changes nothing and the node keeps its published version.
- When the definition has changed, the installer updates the node and publishes it. Publishing runs the checks of the node's type, so an endpoint's SQL is checked against its database at that start.
- When the checks refuse the definition, the installer throws an `OwnedNodeException` with their reasons. It publishes nothing and records nothing, so the next start tries again.

`Install` answers `Created`, `Updated`, `Unchanged` or `LeftDeleted` for each node.

The package owns the properties its definition names. An editor's change to one of them lasts until the package's definition next changes. A property the definition leaves out keeps whatever an editor gives it. A node that an editor deleted or moved to the recycle bin comes back at the next start, unless the call passes `recreateDeleted: false`. For a document type that varies by culture, give each culture's name and values in `Cultures`.

Call the installer once the things its nodes are checked against exist: the database and tables of a list or endpoint, and the data source a node selects. Install a parent before its children. `Install` with a list installs the nodes in order.

### Pages built from code

A package that installs pages with a form on them builds the block values with `AppBlockValues`, from element type aliases and field aliases. The package writes no element type key, area key or block key. Every key comes from the package's schema. A block given an `id` keeps the same key each time the page is installed, so an unchanged definition writes an unchanged value. Give each page ids of its own: Umbraco keeps the values of a block by its key, so two pages that share a key show each other's values, conditions included.

```csharp
using AurorisNet.AppBlocks.Blocks;

var forms = new AppBlockValues();
var form = forms.Form("notices", [
    forms.Field("appText", "title", new { label = "Title" }, id: "notice.title"),
    forms.Field("appDate", "postFrom", id: "notice.from", columnSpan: 6),
    forms.Field("appDate", "postUntil", id: "notice.until", columnSpan: 6),
], returnPage: noticesPageKey, actions: new { saveLabel = "Post notice" }, values: new { heading = "Notice" }, id: "notice.form");
// Any other block by its alias, with its property values by alias, placed on the grid in order.
forms.Place(forms.Add(BlockDefinitionKeys.RichTextAlias, id: "notice.intro"), form);

string json = forms.ToJson();
```

- `ToJson` gives the value of a property that uses the **AppBlocks: Forms container** data type, such as a Forms container block's `forms` property. Use it in `OwnedNode` values or a content service save.
- `Form` takes the alias of a registered C# class or the document key of a published SQL data source. It writes the Form Interface with the key parameter, `id` unless given, and the return page. It places the fields in the form's `fields` area and an Actions block in its `actions` area.
- `Field` refuses an alias that is not a field block.
- Use `appFormFullWidth`, `appFormColumns`, `appFormThreeColumns` or `appFormRegion` to arrange fields inside a Form. For example, `forms.Add("appFormColumns").Place("left", title).Place("right", date)` places the two fields side by side. The page layouts accept standalone blocks such as rich text and attachments.
- `AppBlockItem.Place(area, ...)` refuses an area the block's grid entry lacks.

**Allowing a block in a Block Grid.** A package or site allows a block in one of the site's Block Grids from its registration, so no editor has to configure the grid:

```csharp
builder.AddAppBlocks(appBlocks => appBlocks.AllowInBlockGrid("Main content", BlockDefinitionKeys.FormsContainerAlias));
```

`AllowInBlockGrid(blockGridDataTypeName, elementTypeAlias, columnSpan, rowSpan, areaKey)` adds the element to the named Block Grid data type once both exist: at startup, after Umbraco finishes installation, and when the element type is saved. Without `areaKey` the block may sit at the grid's root and in any area. With one, named by key or alias, it may sit in that area only. An element the grid already lists keeps the settings the site gave it. A host that puts a Block Grid data type back at a point of its own, such as an import of its saved definitions, applies the registrations again with `BlockGridAllowances.ApplyAsync`.

For native block editor settings such as a label or a custom area layout, register a `BlockGridAllowance` in DI with a `GridConfiguration` JSON object. AppBlocks uses that configuration only when creating a new grid entry and resolves the element identity, group and placement from the allowance.

**Page-wide CSS and JavaScript.** A site whose document types carry page-wide CSS and JavaScript in properties hands them to the blocks' asset writer from its layout, with `AppPageAssets.RegisterPage(page, navigation, published, httpContext, cssAlias, scriptAlias)`. The code of the page and of each ancestor, root first, comes before the CSS and JavaScript blocks' own. The aliases default to `css` and `javascript`.

### Pages that change between releases

Applications hosted by UmbracoAppHost follow the host's release process for their own pages and definitions. Handle `DefinitionsReadyNotification` for application-owned items that need an installer, including data sources, lists, reports and access rules. Keep application database changes in their transition folders.

## Migrating C# namespaces

Import `AurorisNet.AppBlocks` for `AppBlocksBuilder` and the core, Interactive Reports and Documents composer extensions. Feature namespaces now begin with `AurorisNet.AppBlocks.`, including `Forms`, `DataSources`, `InteractiveReports`, `Documents` and `Testing`. Update Razor imports and any files in the site's C# code folder as well.

A composer can register its implementation with `services.AddFormResource<T>()`, `AddFormResourceProvider<T>()`, `AddDataSourceHandler<T>()` or `AddBindVariableProvider<T>()`. The concrete type and its AppBlocks interface resolve to the same instance in each request scope. Register a data source policy with `AddDataSourcePolicy<T>(scope)` from `AurorisNet.AppBlocks.DataSources` and specify which data sources or pages it governs.

| Previous public name | Current public name |
| --- | --- |
| `AppBlocks.Blocks.AppBlockSchema` | `AurorisNet.AppBlocks.Blocks.BlockDefinitionKeys` |
| `AppBlocks.Setup.AppBlocksSchema` | `AurorisNet.AppBlocks.Setup.PackageDefinitions` |
| `AppBlocks.InteractiveReports.InteractiveReportsComposer` | `AurorisNet.AppBlocks.InteractiveReportsComposer` |
| `AppBlocks.Documents.AppBlocksDocumentsComposer` | `AurorisNet.AppBlocks.AppBlocksDocumentsComposer` |
| `AppBlocks.Connections.AppBlocksBuilder` | `AurorisNet.AppBlocks.AppBlocksBuilder` |
| `AppBlocks.Samples.FormInventory`, `FormSampleGenerator` and their models | `AurorisNet.AppBlocks.Forms.Authoring` |
| `AppBlocks.Samples.CodeRecipes` and recipe types | `AurorisNet.AppBlocks.Code.Generation` |

The NuGet IDs, assembly names, Umbraco aliases, stored definition keys and configuration sections retain their existing values.

## Plugin and site entry points

Render a public website page with the `WebsiteBlocks` view component. For an application page, `AppBlocks` checks admission and returns HTTP 403 to a visitor who cannot use it. Both take the published page as their `page` argument.

For grid configuration, the grouped `AllowInBlockGrid` overload takes the grid data type, the element alias and the block group name. Use named arguments for `areaKey` or `restrictToGroupAreas` when restricting placement. Configure optional block settings with `settingsElementTypeAlias` and available widths with `columnSpanOptions`. For a Block List editor, use `AllowInBlockList`.

When composing a form in code, `Form(Guid, ...)` selects the published data source by key. The `formInterface` property holds its interface block. Use `ToBlockListJson()` for a list editor value.

With a return page selected, `returnWithKey` adds the newly created record's key to the return URL.

Inside a form the email-link block can use the current record and unsaved field values to build a mailto link.

The site's Umbraco build adds AppBlocks settings completion to its combined `appsettings-schema.json`. See [Versioned installers](versioned-installers.md) for the MSBuild setup.

### Cache validators in a site layout

Call `HttpContext.RegisterPageUpdateDate` with the page update time and `RegisterDependencyUpdateDate` for content rendered from another node. Apply the resulting validators with `ApplyCacheHeaders` while response headers can still change. Use `KeepAppBlockPageOutOfCaches` for pages that render visitor-specific or live data.

## Health check

**Settings → Health Check → AppBlocks** runs AppBlocks' own diagnostics. Besides the connections, published data sources and database setup, it reports:

- **Servers.** A warning when Umbraco's server role is Subscriber or SchedulingPublisher, because load-balanced sites are not supported. AppBlocks logs the same warning once at startup.
- **Definitions.** Which definitions are missing. When `Umbraco:CMS:PackageMigration:RunSchemaAndContentMigrations` is `false`, the line names that setting and the remedy: set it to `true` and restart, or use **Reinstall** under **Settings → AppBlocks → Definitions**.
- **Data folder.** An `AppBlocks:DataRoot` folder that does not exist, or a settings folder the site cannot write to.
- **Anonymous access.** What a visitor without an account can reach, as [Business rules](business-rules.md#what-an-anonymous-visitor-reaches) describes.
- **Removed attachments**, with Attachments installed. It counts removed files older than `Attachments:RetentionDays` and offers **Purge removed files**, which only an AppBlocks administrator can run. Umbraco's audit log records each purge that deleted something. On a site where the attachment tables do not exist yet, it offers nothing and creates nothing.
- **Documents**, with Documents installed. See [Documents](documents.md#pressroom-configurations).

## Logging

In an Umbraco site's `appsettings.json`, set a Serilog override for `AurorisNet.AppBlocks` to include all package categories. To trace only form operations, use the more specific category:

```json
{
  "Serilog": {
    "MinimumLevel": {
      "Override": {
        "AurorisNet.AppBlocks.ApplicationForms": "Debug"
      }
    }
  }
}
```

Under the same prefix, `ApplicationTabular` covers row operations, `ApplicationAttachments` covers attachments and `ReportPrinting` covers printing. `ReportActivity` says at the Information level who exported or printed a report and who changed a saved report's owner. Umbraco's Health Check dashboard shows connections, definitions, published data sources, anti-spam, C# compilation and database setup.

Umbraco's audit log (`umbracoLog` in its database) records what Users do on the AppBlocks screens, each with the User and the time: adding, changing and testing a connection, running the test of a data source or an API endpoint, saving the anti-spam keys, setting the time zone, and reinstalling or uninstalling the definitions. An entry names what was acted on. It never holds a connection string, a key, SQL or a value from a database. The entries record who did what and restrict nothing. A companion's own management endpoints can write the same way with `BackOfficeAudit.RecordAsync`.

A data source that cannot be prepared keeps showing its problem while AppBlocks retries it in the background, after 5, 10, 20 and 40 seconds and then every 60 seconds, so requests do not wait on the retry. The log records the outage when it starts, again every five minutes while it lasts, and when the data source is available again.
