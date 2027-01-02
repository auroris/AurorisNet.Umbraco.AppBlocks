# AppBlocks Testing

HTTP test clients, Umbraco in-process test helpers, and database schema/content snapshot checks for [AppBlocks](https://github.com/auroris/AurorisNet.Umbraco.AppBlocks) sites. Framework-agnostic (throws `TestSiteException`, `SchemaCheckException`, or `ContentCheckException`).

**Companion package:** Depends on `AurorisNet.Umbraco.AppBlocks`; match its version in your test project.

## Install

```powershell
dotnet add package AurorisNet.Umbraco.AppBlocks.Testing --version 0.1.0-alpha.11
```

## What's included

`ProceduresClient` sends GET, JSON POST and form POST requests to [routed procedures](../../docs/procedures.md) and returns the HTTP response for assertions. Supply `pathBase`, `apiBasePath` and `apiRoot` when the site moves these paths. Anonymous POSTs require an opted-in procedure. For signed-in POSTs use a client with the site's cookies and pass `ProcedureIdentity.Member` or `ProcedureIdentity.BackOffice`. The latter requires backoffice website identity. The client fetches a token for that identity and sends the returned header.

```csharp
var procedures = new ProceduresClient(client);
using var read = await procedures.GetAsync("orders/17");
using var write = await procedures.PostJsonAsync("orders/17", new { title = "New title" }, ProcedureIdentity.Member);
```

- **Endpoint clients** take an `HttpClient` with cookies and a `pathBase` string. Pass `""` for a site at the root. Call load/list before writes to acquire the antiforgery token and definition version:
  - `FormsClient` (`/api/forms/{page}/{form}`) — `LoadAsync`, `CreateAsync`, `UpdateAsync`, `DeleteAsync`. Writes accept `formData` for Anti-spam fields.
  - `AttachmentsClient` (`/api/attachments/{page}/{block}`) — `ListAsync`, `UploadAsync`, `RenameAsync`, `DownloadAsync`, `RemoveAsync`, the five corresponding pending-file methods, and `AdoptAsync`
  - `TabularClient` (`/api/tabular/{page}/{block}`) — `ListAsync`, `ListNewAsync`, `SaveAsync`
  - `ReportsClient` (`/api/reports`, `/api/download`) — `SchemaAsync`, `RowsAsync`, `DownloadAsync`. `PreviewAsync(dataSource)` creates a preview through the backoffice Management API using an authenticated client.
  - `PaperReportsClient` (`/api/paper-reports/{node}`) — `DownloadAsync`
- `FormResponse`, `AttachmentsResponse` and `TabularResponse` expose `Problem` for the server's problem detail or title. Call `EnsureSuccess()` to throw `TestSiteException` with the HTTP status and response body on failure.
- **`UmbracoTestSupport`**: `UseSingleServer(services)`, `WaitForInstallAsync(services)`, `ResetBackOfficePath()`, and `ResetPublishedContentServices()` for running Umbraco inside a test process. For an unattended SQLite install, set `ConnectionStrings:umbracoDbDSN` to `UmbracoTestSupport.SqliteConnectionString(databasePath)` and `ConnectionStrings:umbracoDbDSN_ProviderName` to `Microsoft.Data.Sqlite` before booting Umbraco. It creates a missing file, with write-ahead logging as on a real site, and preserves an existing database across restarts. Call `SqliteConnection.ClearAllPools()` before deleting the file. Exclude your test runner assemblies via `Umbraco:CMS:TypeFinder:AdditionalAssemblyExclusionEntries` (e.g. `xunit.`).

- `using var database = new TemporarySqlServerDatabase(serverConnectionString)` creates a uniquely named database on a test SQL Server. Connect with `database.ConnectionString`. Disposal drops it. The test account needs permission to create and drop databases.

### Schema checks

`ReleaseCheck.FindMigrations()` finds the nearest `Migrations` directory above the calling source file. Pass a source file or directory explicitly to search from another location.

`SchemaCheck` (`Sqlite`, `SqlServer`, `Shipped`, `SameScriptsInEveryDialect`) validates application database scripts against committed snapshot/hash files (`APPBLOCKS_SCHEMA_LISTING=write`, `APPBLOCKS_SCHEMA_SHIPPED=write`).

### Content checks

`ContentListing` and `ContentCheck` compare rendered Umbraco document/block trees against a committed text file (`APPBLOCKS_CONTENT_LISTING=write`).

```csharp
using AurorisNet.AppBlocks.Testing;

var forms = new FormsClient(client, pathBase: "", pageKey, formKey);
(await forms.LoadAsync()).EnsureSuccess();
var created = await forms.CreateAsync(new { customer = "Ada", quantity = 2 });
created.EnsureSuccess();
var updated = await forms.UpdateAsync(created.RecordKey!, created.RecordChecksum, new { quantity = 3 });
```

See [Connections (application databases)](https://github.com/auroris/AurorisNet.Umbraco.AppBlocks/blob/main/docs/connections.md#application-databases), [Site integration](https://github.com/auroris/AurorisNet.Umbraco.AppBlocks/blob/main/docs/site-integration.md), and [MIT License](https://github.com/auroris/AurorisNet.Umbraco.AppBlocks/blob/main/LICENSE).
