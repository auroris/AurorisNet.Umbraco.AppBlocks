# AppBlocks Code plugin redesign: unified procedures

## Summary

The Code plugin adds database and C# procedures alongside the existing C# classes. Authors enter a name, an optional API route and method, a location, then the code. SQL Server, PostgreSQL and Oracle connections support database routines. SQLite uses C# procedures. C# needs compatible Roslyn assemblies supplied by the site, directly or through another package.

This proposal targets AppBlocks at `b12043b` (Umbraco 18.4.0, .NET 10). The [decisions](#decisions) record the agreed behaviour. The contracts and failure handling below describe how to implement and test it. See [Developing AppBlocks](../developing.md) and [API endpoints](../api-endpoints.md) for the current implementation.

## End goal

A page can retrieve rows and submit changes through a database routine or C# method. Existing table and SELECT sources remain supported. The design covers three ways to use procedures.

- **HTTP routes.** A procedure with a route answers under the configured base path, normally `/api/data`. Call it with `data-api.js` or any HTTP client. An internal procedure exposes no HTTP endpoint.
- **Data sources.** Forms can read and submit through procedures. Lists of values and published GET endpoints can read the same sources. Interactive Reports needs a function that SQL can query.
- **Master and detail.** Pass the verified master key to a detail filter or procedure input. Save the master and changed detail rows in one transaction on a shared connection. Tables and procedures can appear on either side.

A procedure has one entry in `procedures.json`, whether it serves HTTP requests, data sources or both. The existing compiled extension points remain available alongside `IProcedurePolicy`. Umbraco relations show which content references a procedure.

### Implementation choices to review

The [recorded decisions](#decisions) set the scope. The following choices resolve cases they leave open.

| Situation | Proposed behaviour |
| --- | --- |
| Internal procedure | Defer to the data source unless an explicit caller rule applies. Require that rule and any policies on every path. |
| Edited database object | Continue serving compatible changes. Return 503 for an incompatible signature until reconciled. |
| Write without a lockable target | Support `LastSaveWins`. Refuse `Checksum` at publish until a target can be locked. |
| Procedure Test | Run the saved code with a warning about real writes. Disable Test in read-only mode. |
| Interrupted rename | Keep the old name until requested content updates succeed. Preserve published and draft versions separately. |

The release excludes a debugger, version history beyond source control, distributed transactions, SQLite stored-procedure emulation and file uploads.

## Current state

Today the plugin manages C# files. Published API endpoints expose GET reads of data sources. Existing forms already support C# resources, handlers and master/detail saves.

| Area | Where | What it does now |
| --- | --- | --- |
| Package | `plugins/Code/src/AppBlocks.Code.csproj` | `AurorisNet.Umbraco.AppBlocks.Code` directly references `Microsoft.CodeAnalysis.CSharp` 5.12.0. The sibling `UmbracoAppHost` also references `Umbraco.Cms.DevelopmentMode.Backoffice`. Its 18.4.0 [package metadata](https://api.nuget.org/v3-flatcontainer/umbraco.cms.developmentmode.backoffice/18.4.0/umbraco.cms.developmentmode.backoffice.nuspec) requests Roslyn 5.9.0 or later. The site resolves one version across these dependencies. |
| Folder | `CodeFolder.cs` | `AppBlocks/Code` under the content root (`AppBlocks:CodeDirectory` plus the `AppBlocksCodeDirectory` MSBuild property). Limits: 512 KB a file, 500 files, 8 levels, 100-character names. |
| Compiler | `CodeCompilation.cs`, `RoslynCompiler.cs` | A hosted service compiles the whole folder into one collectible `AssemblyLoadContext`, on startup, on save and on file-watcher changes after 400 ms. The last good generation keeps serving. Runs only in Development or with `AppBlocks:EnableRuntimeCompilation`. |
| Extension points | `CodeExtensionPoints.All`, `CompiledTypes.cs` | `IFormResource`, `IDataSourceHandler`, `IDataSourcePolicy`, `IBindVariableProvider`, reached by core registries through `ICompiledTypes` in Abstractions. |
| Management API | `CodeController.cs` | `appblocks/code` under Umbraco's management API. Umbraco Administrators group only (`MayManageCodeAsync`), plus `[Authorize(Policy = AuthorizationPolicies.SectionAccessSettings)]`. Every write audited as `AppBlocks C#`. The New file wizard writes form and backing classes. |
| Editor | `wwwroot/App_Plugins/AppBlocks/code.js` | A Lit workspace (`<appblocks-code>`) with a file tree and `umb-code-editor` (Monaco). |
| API endpoints | `src/AppBlocks/Api` | Published content nodes. `ApiRouteTemplate` parses literals and `:name` segments (8 by default) and orders matches by `Precedence`. Base path `/api/data`. GET only, 405 with `Allow: GET` otherwise. Answers `{ items }` or one object; errors are `{ status, title }`. |
| Databases | `Connections/DatabaseKinds.cs` | Providers: `sqlite`, `sqlServer`, `postgres`, `oracle`, `oracle11g`. The PostgreSQL (`Npgsql`) and Oracle (`Oracle.ManagedDataAccess.Core`) drivers are optional site packages recognised by type name and reflection. Default connection `AppBlocksDb`. |

Two facts shape the design:

1. **Core cannot depend on the optional Code plugin.** Both HTTP routing (`src/AppBlocks/Api`) and data sources (`src/AppBlocks/DataSources`) live in `src/AppBlocks`, while `AppBlocks.Code` is optional. The plugin therefore contributes routes to core through `IApiRouteSource` and supplies procedure metadata through `IProcedureBridge` and scoped execution through `IProcedureInvoker` (all three interfaces in core), just as it already supplies compiled classes through `ICompiledTypes` in Abstractions.
2. **The site supplies Roslyn.** Compile the plugin against the minimum supported API (5.0.0). Check what the published host can load and compile before enabling C#. A package reference alone cannot establish runtime availability.

## Definition model

`ProcedureDefinition` holds the author’s choices in `AppBlocks.Code`. `ProcedureStore` adds the deployment metadata shown below. Core sees procedure names, parameter and result descriptions and execution outcomes through the bridge. The policy contract in Abstractions uses the procedure name and operation, so neither shared project references the plugin.

```csharp
namespace AurorisNet.AppBlocks.Procedures;

public enum ProcedureLocation { Database, CSharp }
public enum ProcedureMethod { Get, Post }
public enum ProcedureResponse { Auto, Collection, Single, None }
public enum ProcedureCallers { Anonymous, SignedIn, MemberGroups }
public enum ParameterSource { Path, Query, Body, Context, DataSource, Output }
public enum ProcedureDirection { In, Out, InOut }

public sealed record ProcedureDefinition
{
    public required string Name { get; init; }             // OrderTotals: the file, class or database object name
    public ProcedureMethod? Method { get; init; }          // Null when Route is null (data-source-only procedure)
    public string? Route { get; init; }                    // orders/:customerId/totals, parsed by ApiRouteTemplate; null means no HTTP route
    public ProcedureResponse Response { get; init; } = ProcedureResponse.Auto;
    [System.Text.Json.Serialization.JsonPropertyName("maxRows")]
    public int MaximumRows { get; init; } = 1000;
    public ProcedureCallers? Callers { get; init; }       // Null defers to the data source, legal only without a route
    public IReadOnlyList<string> MemberGroups { get; init; } = [];  // MemberGroups only; at least one to save
    public bool AllowAnonymousPost { get; init; }          // Required confirmation to save when Route is set with Post and Anonymous
    public required ProcedureLocation Location { get; init; }
    public string? Connection { get; init; }              // Database only; null means AppBlocksDb
    public string? Schema { get; init; }                  // Database only; null means the account's default schema
}

public sealed record ProcedureParameter(
    string Name, ParameterSource Source, string Kind, ProcedureDirection Direction,
    bool Required, bool HasDefault);
```

### Storage: procedures.json

Every procedure has one entry in `procedures.json`, an AppBlocks settings file that records what was made and any API path wanted for it. The file is the registry: the catalogue, the editor tree, the route source, the data-source bridge and the drift check all start from it. The code lives where the procedure runs: a C# procedure's class in a `.cs` file in the C# folder, and a database procedure's object in its database.

The file lives at `App_Data/AppBlocks/procedures.json` under `AppBlocks:DataRoot` or the content root, beside `connections.json`. Use `SettingsFile<T>` in `AppBlocks.Abstractions`. The first save creates the file. The existing `AppBlocksDataFolder` health probe reports a folder the site cannot write.

The stored list is sorted by name. Use camelCase keys and string enums, with `GET` and `POST` in upper case. Reject unknown enum values and duplicate names. The example abbreviates the SQL and hashes.

```json
{
  "procedures": [
    {
      "name": "OrderTotals",
      "location": "Database",
      "connection": "Business",
      "schema": "dbo",
      "objectName": "OrderTotals",
      "objectKind": "PROCEDURE",
      "dialect": "sqlServer",
      "codePath": null,
      "method": "GET",
      "route": "orders/:customerId/totals",
      "response": "Collection",
      "maxRows": 500,
      "callers": "MemberGroups",
      "memberGroups": ["Customers", "Staff"],
      "allowAnonymousPost": false,
      "parameters": [
        { "name": "customerId", "source": "Path", "kind": "int", "direction": "In", "required": true, "hasDefault": false },
        { "name": "status", "source": "Query", "kind": "nvarchar(20)", "direction": "In", "required": false, "hasDefault": true },
        { "name": "ab_member_groups", "source": "Context", "kind": "nvarchar(4000)", "direction": "In", "required": false, "hasDefault": false }
      ],
      "deployedSource": "CREATE OR ALTER PROCEDURE dbo.OrderTotals\n    @customerId int,\n    ...",
      "sourceSha256": "...",
      "catalogSha256": "...",
      "identityArguments": null,
      "pendingSource": null,
      "createdBy": "...",
      "createdAt": "2026-12-15T15:00:00Z",
      "updatedBy": "...",
      "updatedAt": "2026-12-15T15:00:00Z"
    }
  ]
}
```

- **Name.** Unique among entries ignoring case; it is the class name, the file stem and the database object name.
- **Database only.** `connection` (null means `AppBlocksDb`; must not resolve to a `sqlite` connection), `schema` as resolved from the database catalogue on deploy (null before first deploy means the account's default), `objectName` in the exact case the database catalogue stores it (upper case for unquoted Oracle names, lower case for unquoted PostgreSQL names), `objectKind` (`PROCEDURE` or `FUNCTION`), and `dialect` using `DatabaseKinds.ProviderName()` (`sqlServer`, `postgres`, `oracle` or `oracle11g`), read on deploy.
- **C# only.** `codePath`, relative to the C# folder: `Procedures/OrderTotals.cs`.
- **Caller rule.** A route requires both `method` and `route` and a non-null `callers`. The editor starts routed procedures at `SignedIn`. With no route, both fields are null and `callers: null` defers to the data source. An explicit rule still applies. Removing a route preserves its caller rule until the author changes it. Import starts with no route and no extra rule.
- **Source.** `deployedSource` is the last successfully deployed or imported, redeployable DDL. `sourceSha256` hashes its UTF-8 text or the C# source used by the serving generation. `catalogSha256` hashes the database’s own read-back after deployment. PostgreSQL also stores `identityArguments` for the exact signature. They are null where inapplicable. `pendingSource` preserves a failed SQL edit separately from the last successful deployment. It is never executed automatically.
- **Derived values.** `parameters` is a cache. Rebuild it from the routine or serving method, including after route changes. Ignore hand-edited cache values for binding and admission. Status and check times stay in memory. A first failed deployment with only `pendingSource` remains `NotDeployed` after restart.

How an entry relates to everything around it:

- **Database procedures.** The editor shows any failed edit separately from the last deployed code. Save deploys the SQL. The database object runs. There are no separate `.sql` files.
- **C# procedures.** The entry and the `.cs` file at `codePath` together make the procedure. The compiler still compiles every `.cs` file in the folder, `Procedures/` included, so procedure classes can share helper classes. Validate `codePath` through `CodeFolder`, including hand edits. Route file writes, moves and deletes of registered classes through the same checks as the procedure editor.
- **SQLite connections.** SQLite has no stored procedures and AppBlocks does not emulate them. A procedure that reads or writes a SQLite database is written as a C# procedure and opens that connection through `ProcedureContext`. A `Database` entry whose connection is `sqlite` fails validation and reports unavailable (`503`).
- **API endpoint registration.** Published endpoints stay in Umbraco content. The plugin supplies only registered routes. A valid route with an unavailable implementation stays reserved and returns 503.

`SettingsFile<T>` checks path, existence, write time and length on read. Its write lock protects one file replacement. `ProcedureStore` serialises the whole management operation, re-reads the current entry under that lock and rejects stale edits with 409 before changing code or DDL. Recheck before replacing the registry, including after an external edit. Use a revision from the editor’s read for all mutations. Never replace an unreadable registry with an empty one.

Parse the envelope, then validate entries separately. A malformed file keeps the last valid snapshot in memory and reports the parse location. On a cold start there is no fallback. A missing file means an empty registry. A bad entry in valid JSON disables that entry, including all duplicates of its name. Report validation errors in the editor and health check. No registry reload deploys SQL. A hand edit to the stored SQL that changes its hash needs reconciliation even if the database text has stayed the same.

Drift is any difference between an entry and what it describes. AppBlocks checks on startup, whenever the file changes, after every save, when the editor opens a procedure, and from the health check:

| Found | Shown as | Choices |
| --- | --- | --- |
| The database read-back differs from `catalogSha256` | Changed in the database | Import (store the database text in the entry and read the parameters again) or Overwrite (deploy `deployedSource` again) |
| The database object is gone | Missing from the database | Deploy again, or Remove the entry |
| The `.cs` file's hash differs from `sourceSha256` | External edit | Refresh the in-memory signature and hash on successful compile and audit the outside change. Persist them on the next editor save. |
| The `.cs` file is gone | Missing file | Restore it from source control, or Remove the entry |
| A procedure or function on a SQL Server, PostgreSQL or Oracle connection with no entry | Listed under Import from database | Import creates the entry (with `route: null` until the author exposes it) |
| A class in `Procedures/` whose name matches no entry | Listed under Classes | Register as procedure creates the entry |

A verified object is `Ready`. A `Drifted` routine may keep serving only when its identity and binding contract still match. Use the observed database hash in its effective revision. A changed signature, unreadable definition or unresolved identity is `Invalid`. An absent object is `Missing` after a successful deployment and `NotDeployed` before the first success. These three unavailable states return 503. Never substitute another overload. If only the stored SQL changed, show the pending edit and offer to import the live definition or explicitly apply the edit.

To move sites, copy `procedures.json` and the C# folder alongside the site’s usual connection configuration. **Deploy all** previews missing and changed objects by connection, schema and signature. Apply confirmed changes to registered objects only, rechecking each target and reporting success or failure per entry. Skip pending edits. A name collision with an unmanaged object needs explicit import or overwrite. There is no transaction across connections.

AppBlocks does not support load-balanced sites, and this file follows the same rule as `connections.json`: each server keeps its own `App_Data`, so a procedure saved on one server is not in the others' files. Add procedures to the files that `AppBlocksServers.Warning` names. Database objects are shared, so a save on one server changes the object for every server, and the others show it as Changed in the database.

### Name rules

- `^[A-Za-z][A-Za-z0-9_]*$`, not a C# keyword, unique among procedures ignoring case.
- Use up to 63 ASCII characters. Use 30 in `oracle11g` mode and when Oracle’s [`COMPATIBLE` setting](https://docs.oracle.com/en/database/oracle/oracle-database/19/sqlrf/Database-Object-Names-and-Qualifiers.html) is below 12.2 or cannot be established. The server version alone cannot establish this limit. Show the applicable limit in the editor.
- The name is the C# class name, the file stem, and the database object name. In DDL the author may write it quoted or unquoted as long as it matches `Name` ignoring case. On deploy AppBlocks reads the exact stored `schema` and `objectName` back from the database catalogue (upper case for unquoted Oracle identifiers, lower case for unquoted PostgreSQL identifiers) and always quotes `schema` and `objectName` with `SqlDialect.Quote` when calling or dropping the routine.
- Rename checks the destination for conflicts, including files and unmanaged objects. Rewrite the parsed declaration, then compile or create and verify the new target. Keep the old target available until the registry and any requested document rewrites succeed. See [usage tracking](#when-relations-change) for partial failures. A rename cannot rewrite arbitrary C#, SQL or external clients.

### Parameters

Read database parameters from the catalogue and definition after deployment, and C# parameters from the serving method. Show the parameters read-only. Direction and default availability belong to the signature. Source depends on the call. A routed procedure used by a data source binds from that source even when its HTTP view says Path. Output-only values are never client inputs.

## Editor layout

The editor keeps the four blocks in the agreed order. Each shows what it will produce before anything is saved.

1. **Name.** One text field. Under it, a live line naming the result: `File: Procedures/OrderTotals.cs`, or `Database object: dbo.OrderTotals on Business`. Validation messages appear as the name is typed.
2. **API.** **Expose at an API route** starts on for New → Procedure and off for imports. When on, show GET or POST, the configured base path and route, Response (Auto, Collection, Single, None) and **Allowed callers**. Start at Signed-in member. Anonymous POST also requires **Allow anonymous POST requests**. Member groups needs at least one current group from Umbraco. With the route off, offer **Defer to data source** as well. Keep the parameter table and Maximum rows available for internal reads. Show the binding source, type, direction and required flag after save.
3. **Location.** Database or C#.
   - **Database** reveals Connection (default `AppBlocksDb` when `AppBlocksDb` is not SQLite, otherwise the first non-SQLite connection) and Schema (blank means the account's default). SQLite connections are shown disabled in the picker with `(SQLite — use C#)`. When the site has only SQLite connections, Database is disabled with: *"SQLite has no stored procedures. Write a C# procedure to query SQLite connections, or add a SQL Server, PostgreSQL or Oracle connection."*
   - **C#** shows the actual reason when unavailable, distinguishing a missing compiler from a configuration switch. When `AppBlocksDb` is SQLite and Roslyn is usable, Location defaults to C#.
4. **Code.** Use `umb-code-editor` in `csharp` or `sql` mode. Generate a starter from the name, location, method or role and route parameters. Confirm before replacing existing text with a template. Treat a location change as a migration. Verify the new target before switching the entry and require explicit cleanup of the previous one.

**Save** validates and deploys or compiles the change. Show line diagnostics in the editor. **Rename** and **Delete** show usages first. **Deploy all** sits above the tree.

**Test** executes the saved version through `ProcedureRunner`, including for an internal procedure. Show the target, parameter inputs, status and result. Warn that it can commit real changes and require confirmation before executing. **Test as** supplies a consistent caller for the administrator, an anonymous visitor or a simulated Member in selected groups. Keep the administrator’s real identity for management authorisation and audit. Never substitute an administrator ticket for the simulated website identity or issue a login cookie. Keep simulation and detailed diagnostics exclusive to the management API. A direct test does not exercise a data source’s own rules.

The workspace keeps `/App_Plugins/AppBlocks/code.js` (`<appblocks-code>`) as its entry point, importing `procedures.js` for the procedure views, and updates the Settings → AppBlocks menu label and workspace headline from `C# code` to `Procedures & C#` so the screen makes sense on sites without Roslyn as well. The tree on the left lists **Procedures** first, grouped by location, then **Classes**: every other `.cs` file in the folder, edited as today. **New** offers a procedure, a blank class, or the existing wizard. **Import from database** lists procedures and functions on a chosen non-SQLite connection that have no entry in `procedures.json` yet.

## API path and shape

A procedure with a route answers below `AppBlocks:ApiBasePath`, which defaults to `/api/data`. Clients supply named inputs through the path, query or body. The server supplies context and collects outputs.

### Routes

- The route uses `ApiRouteTemplate` unchanged: literals and `:name` segments, up to `AppBlocks:ApiEndpoints:MaxRouteSegments` (8 by default), no query string.
- Check `ApiRouteTemplate.Overlaps` per method. Two GETs for `orders/:id` and `orders/:key` conflict even when parameter names differ. GET and POST may share a template. `orders/new` can coexist with `orders/:id` and wins for `new`. Published API endpoints count as GET. GET handlers and row sources must be safe to read repeatedly. Use POST for changes.
- Matching uses `ApiRouteTemplate.Precedence` across both kinds. A path that matches no route for any method answers 404. A path that matches at least one route, but none for the request's HTTP method, answers 405 with `Allow` listing the methods that do exist there (`GET`, `POST`, or `GET, POST`), preserving existing `Allow: GET` behaviour on GET-only routes.

### Binding with GET

Each parameter binds by name, ignoring case:

1. A route segment `:name` with the same name binds from the path. A route segment that matches no input parameter is a save error.
2. Every other non-context input parameter binds from the query string. Query names that match no parameter are ignored, as they are for endpoints today.
3. Context parameters bind from the caller, never from the request (see the C# section).
4. A string parameter named `ab_member_groups` receives the caller’s `DataSourceUser.MemberGroupNames`. Ignore case and underscores for this reserved name, including `AB_MEMBER_GROUPS` and `abMemberGroups`. Ignore client values for it. Use the groups returned by `UmbracoDataSourceUsers` with its existing `MaxGroups` bound, sort the resolved names ordinally and encode one RFC 4180 CSV record. Quote names containing commas, quotes or line breaks and double embedded quotes. Anonymous visitors and backoffice-only accounts get an empty string, which Oracle reads as NULL. Use `nvarchar(4000)`, `text` or `VARCHAR2(4000)` in starter templates.

Only the server binds context values. Reject a route or explicit call argument that tries to supply them. If the complete CSV will not fit the declared type, refuse the call before execution. Truncation can change group membership.

### Binding with POST

Path segments bind first, as with GET. Context parameters bind from the caller. Every other input parameter binds from the body:

| Content type | How fields are read |
| --- | --- |
| `application/json` | Match properties by name ignoring case. For C#, deserialise objects and arrays to declared types. A sole complex body parameter can take the whole object if its name is absent. For database text or JSON parameters, preserve nested values as JSON text. Reserved `ab_body` takes the whole JSON object as text, never the value of a field called `ab_body`. It is available only on JSON POST. Context and path values remain authoritative even if the raw payload repeats them. |
| `application/x-www-form-urlencoded` | Form fields by name (repeated names bind to array parameters in C#). |
| `multipart/form-data` | Form fields by name. Any file part (`IFormFile` / `Content-Disposition` with `filename`) is refused immediately with 400 in this version. |

Other media types return 415 when a body is present or required. A POST with no body inputs accepts an empty request without `Content-Type`. POST ignores the query string. Enforce the byte limit on the actual stream, including chunked requests. Check the size before any component can read a form. Stream multipart sections and reject file parts (`filename` or `filename*`) before buffering a file.

### Conversion and errors

Text values convert to the parameter's type with invariant culture, using the existing `FieldValues` rules for numbers, booleans, dates and times. JSON values convert from their JSON type. A value that does not convert, malformed JSON, or a required parameter with no value answers 400 with every problem at once:

```json
{ "status": 400, "title": "Bad Request", "errors": { "customerId": ["Enter a whole number."] } }
```

Distinguish omission from an explicit null. Omit a defaulted database argument using the dialect’s call syntax. Pass explicit SQL NULL as `DBNull.Value`. Output-only parameters require no input. In C#, apply a declared default first, then allow null for nullable types using nullable metadata. Reject a missing required input, duplicate JSON names ignoring case, and repeated scalar values. Only collection parameters accept repeated values.

### Responses

The envelope matches API endpoints, so `data-api.js` reads both the same way:

| Response | Body |
| --- | --- |
| Collection | `{ "items": [ ... ] }`, up to Maximum rows; more is 422 as for endpoints. |
| Single | The first row as one object; 404 when there is none. |
| None | 204 with no body. |
| Auto | Unwrap C# tasks and value tasks. No value means None, sequences mean Collection and other values mean Single. Treat strings and objects keyed by property name as single values. For databases use Collection for GET and set-returning functions. For POST procedures, no result means None, scalar outputs or one row mean Single, and multiple rows mean Collection. A declared but empty row set yields an empty Collection. |

Use the first row-bearing database result set. When there is none, scalar outputs form a single row after closing the reader. For Auto on POST, look ahead at most two rows to decide the shape, retaining both. Stop a collection at `MaximumRows + 1` and return 422 before starting the response. A row-limit error after a standalone call cannot undo an already committed write.

Extract the conversion in `ApiEndpointRunner.Item` into a shared core helper. Use field aliases (`ORDER_DATE` becomes `orderDate`). Emit native JSON columns as JSON values when the provider identifies them. Ordinary text, including SQL Server `FOR JSON` text, stays a string. Use C# for a typed nested response where provider metadata cannot identify JSON. C# serialisation uses the serving generation’s options. Set `Cache-Control: no-store` on all responses, including 204 and custom results. Standard JSON uses `application/json; charset=utf-8`.

## Database procedures by engine

SQL Server and Oracle support both stored procedures and table-returning functions, and PostgreSQL uses functions for returning rows and procedures for work without result sets. SQLite has no stored procedures and is not offered as a database procedure target.

| Engine | Objects AppBlocks creates | Parameters | How rows come back | Deploy statement | Parameters read from |
| --- | --- | --- | --- | --- | --- |
| SQL Server | `PROCEDURE`, or `FUNCTION` (inline / multi-statement table-valued) | `@name type [= default] [OUTPUT]` (`OUTPUT` on `PROCEDURE` only) | `PROCEDURE`: first result set from `SELECT`, or `OUTPUT` parameters. `FUNCTION`: `SELECT * FROM schema.name(...)` | `CREATE OR ALTER PROCEDURE` / `FUNCTION` (SQL Server 2016 SP1+) | `sys.parameters` joined to `sys.objects` (`P`, `IF`, `TF`), plus parsed module text for defaults |
| PostgreSQL | `FUNCTION ... RETURNS TABLE` or `SETOF`, or `PROCEDURE` | `[IN \| OUT \| INOUT] name type [DEFAULT ...]` | `FUNCTION`: `SELECT * FROM schema.name(...)`. `PROCEDURE`: `CALL schema.name(...)`, one row from `OUT`/`INOUT` parameters | `CREATE OR REPLACE FUNCTION` / `PROCEDURE` (dropping any changed old signature in the same transaction) | `pg_proc` with `prokind`, `proargnames`, `proargmodes`, `proargtypes`, `proallargtypes`, `pronargdefaults` |
| Oracle 12+ | `PROCEDURE`, or pipelined `FUNCTION` | `name [IN \| OUT \| IN OUT] type [DEFAULT ...]` | `PROCEDURE`: implicit results from `DBMS_SQL.RETURN_RESULT`, a `SYS_REFCURSOR` `OUT` parameter, or scalar `OUT` parameters. `FUNCTION`: `SELECT * FROM TABLE(schema.name(...))` | `CREATE OR REPLACE PROCEDURE` / `FUNCTION` | `ALL_ARGUMENTS` and `ALL_PROCEDURES` |
| Oracle 11.2 | `PROCEDURE`, or pipelined `FUNCTION` | As Oracle 12+ | `PROCEDURE`: a `SYS_REFCURSOR` `OUT` parameter or scalar `OUT` parameters (no implicit results). `FUNCTION`: `SELECT * FROM TABLE(schema.name(...))` | `CREATE OR REPLACE PROCEDURE` / `FUNCTION` | `ALL_ARGUMENTS` and `ALL_PROCEDURES` |

Read input and output metadata without executing a procedure. Test the oldest supported configurations, including SQL Server 2016 SP1, PostgreSQL 14 and Oracle 11.2.

- SQL Server [`sys.parameters`](https://learn.microsoft.com/en-us/sql/relational-databases/system-catalog-views/sys-parameters-transact-sql) does not expose T-SQL defaults. Parse the parameter declarations in `OBJECT_DEFINITION`, respecting strings, comments and commas inside types. An `OUTPUT` parameter supports an optional input and an output. Bind it as output when omitted and input/output when supplied.
- PostgreSQL [`pg_proc`](https://www.postgresql.org/docs/14/catalog-pg-proc.html) describes inputs in `proargtypes` and all positions in `proallargtypes` when present. Align names, modes and types by ordinal. Count defaults from the end of the input list. Return-table columns are results. Reject ambiguous overloads, unnamed inputs and unsupported modes at save or import.
- On Oracle, use [`ALL_ARGUMENTS`](https://docs.oracle.com/en/database/oracle/oracle-database/19/refrn/ALL_ARGUMENTS.html) for direction and default flags. Separate the function return and cursor outputs from inputs. Use the object catalogue to recognise routines with no arguments.

### What the code block holds

The code block holds the whole definition statement, as a DBA would write it, so existing procedures and functions can be pasted in. The starter for a SQL Server procedure:

```sql
CREATE OR ALTER PROCEDURE dbo.OrderTotals
    @customerId int,
    @status nvarchar(20) = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SELECT ORDER_ID, TOTAL FROM ORDERS
    WHERE CUSTOMER_ID = @customerId AND (@status IS NULL OR STATUS = @status);
END
```

And for a SQL Server table-valued function (offered as a retrieval starter so data sources and Interactive Reports get full SQL pushdown):

```sql
CREATE OR ALTER FUNCTION dbo.OrderTotals(
    @customerId int,
    @status nvarchar(20) = NULL
)
RETURNS TABLE
AS
RETURN
    SELECT ORDER_ID, TOTAL FROM ORDERS
    WHERE CUSTOMER_ID = @customerId AND (@status IS NULL OR STATUS = @status);
```

Parse one routine definition using the selected dialect’s quoting, comments and body delimiters. `SqlTemplate` handles bind variables and cannot validate routine DDL. Accept `CREATE` and the engine’s replacement form. Reject client batch commands and extra top-level statements, preserving semicolons inside the body. Strip a final standalone SQL*Plus slash. Validate the name and schema, then emit a schema-qualified header using the resolved schema. Preserve the exact database spelling and check that an edit still targets the registered object. A plain `CREATE` becomes a replacement only after ownership and collision checks. This validation catches mistakes. Authors still have the power to run arbitrary code.

### Deploying

1. Validate the proposed definition and expected revision. Resolve the actual database, owner, routine kind and signature. Refuse ambiguous targets. An existing unmanaged object or drift requires explicit **Import** or **Overwrite** against the identity shown in the preview. Never silently retarget an entry after a connection change.
2. Deploy using the engine’s rules.
   - **SQL Server** runs `CREATE OR ALTER` and catalogue checks in one transaction. Refuse a change of object kind that cannot be made with that statement.
   - **PostgreSQL** replaces a compatible definition in place. When a signature or return shape requires recreation, preview the change and use the stored [identity arguments](https://www.postgresql.org/docs/14/functions-info.html) to drop exactly the old routine and create the new one in one transaction. Never use `CASCADE`. Check dependencies and preserve ownership and [execute grants](https://www.postgresql.org/docs/14/sql-createfunction.html) before commit. If that cannot be done, refuse the change and roll back.
   - **Oracle** uses a dedicated connection because [DDL commits implicitly](https://docs.oracle.com/en/database/oracle/oracle-database/19/sqlrf/COMMIT.html). After `CREATE OR REPLACE` check `ALL_OBJECTS.STATUS` and `ALL_ERRORS`, including when the provider reports a compile error. Show line and column diagnostics. An invalid replacement disables the routine immediately, even when the last valid source is still in the registry.
3. Read back identity, text, parameters and any statically available result metadata. Validate the route against actual inputs and calculate both hashes. On SQL Server and PostgreSQL do this before commit. On failure roll back where possible, retain the failed edit separately and recheck the real object. Keep existing caller and route settings tied to the last working revision. Do not activate a failed edit.
4. After commit, write the registry and only then publish the new immutable snapshot, invalidate affected plans and audit the outcome. Clear `pendingSource` on success. Database DDL, C# files and `procedures.json` cannot commit atomically. If a file write fails after a change, invalidate affected entries, report what changed, and re-read the actual targets before retrying. A changed object can be reconciled through Import or Overwrite. A new unregistered object remains off HTTP.
5. Delete only the verified object or file and remove the registry entry after success. A failed drop leaves the entry intact. If removal succeeded but saving the registry failed, report `Missing` and offer **Remove entry**. Never drop a different object to complete a retry.

### Drift and import

Compare successive catalogue reads of the same object. Use `OBJECT_DEFINITION` on SQL Server, [`pg_get_functiondef`](https://www.postgresql.org/docs/14/functions-info.html) on PostgreSQL and [`ALL_SOURCE`](https://docs.oracle.com/en/database/oracle/oracle-database/19/refrn/ALL_SOURCE.html) in line order on Oracle. Normalise line endings consistently. PostgreSQL reconstructs DDL and Oracle supplies the stored source, so a comparison with the editor’s literal SQL would report false drift. For import reconstruct a deployable header where needed and validate the resulting statement. Distinguish missing objects from inaccessible definitions. Importing an unmanaged routine leaves the route off.

### Calling

- **SQL Server procedures** use `CommandType.StoredProcedure` and `dialect.Quote(new TableName(schema, objectName))`. Bind `@name` parameters using their catalogue types and lengths. Set `Output` or `InputOutput` as appropriate.
- **Oracle procedures** use the same qualified naming rule and `SqlDialect.ConfigureCommand` to enable `BindByName`. Read implicit results on 12+ and bind `SYS_REFCURSOR` outputs as `OracleDbType.RefCursor` by reflection on both versions. Keep the provider optional.
- **Table-returning functions** use `SELECT * FROM [schema].[objectName](@p0, DEFAULT)` on SQL Server, `SELECT * FROM "schema"."objectName"("param" => @p0)` on PostgreSQL and `SELECT * FROM TABLE("SCHEMA"."OBJECTNAME"("PARAM" => :p0))` on Oracle. Supply positional `DEFAULT` for SQL Server omission and omit defaulted named arguments on the other engines.
- **PostgreSQL procedure** uses [`CALL`](https://www.postgresql.org/docs/14/sql-call.html) with exact quoted argument names. Include `NULL` for required output-only positions, bind `INOUT` inputs, and read the returned output row. Use the known input types for nulls and ambiguous driver values.
- Command timeout `AppBlocks:Procedures:CommandTimeoutSeconds`, default 30 (`0` waits without limit, as data sources do; timeouts answer 503). Values never go into SQL text.

### Database permissions

Document separate deployment, metadata and execution privileges in `docs/database-setup.md`. SQL Server authoring needs CREATE rights for the object kind and ALTER on the schema. PostgreSQL needs schema USAGE and CREATE plus ownership for replacements. Oracle needs CREATE PROCEDURE and any required types already in place. Require visibility of the routine definition for managed objects. Report provider refusals through `DatabaseProviderError.Describe` in management only. Recheck state after any DDL failure.

## C# procedures and Roslyn detection

C# features use the compiler supplied by the running site. A database-only installation must load and serve without Roslyn.

### Package change

The sibling `UmbracoAppHost` requests `Umbraco.Cms.DevelopmentMode.Backoffice`, which requests `Microsoft.CodeAnalysis.CSharp` >= 5.9.0 at Umbraco 18.4.0. Other dependencies can raise the resolved version. An assembly compiled against 5.12 cannot rely on resolving that reference against 5.9 in the same [load context](https://learn.microsoft.com/en-us/dotnet/core/dependency-loading/understanding-assemblyloadcontext). Use a private compile-time reference in `plugins/Code/src/AppBlocks.Code.csproj` and verify the packed artifact.

```xml
<PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="5.0.0" PrivateAssets="all" ExcludeAssets="runtime" />
```

Check that the package advertises no Roslyn dependency and the published database-only fixture contains neither Roslyn assembly. Keep Roslyn types out of exported signatures, DI discovery, controller metadata, fields on startup types and static initialisers. Replace `CodeCompilation`’s direct `RoslynCompiler` dependency with a Roslyn-free interface. Create the implementation behind a non-inlined factory only after probing. Prove that Umbraco type scanning and MVC discovery succeed on a cold start without Roslyn. If scanning resolves compiler references, isolate the implementation in a separately loaded assembly.

Add explicit `Microsoft.CodeAnalysis.CSharp` 5.12.0 references to the demo and plugin tests that compile C#. Test the AppHost dependency path separately without those references. Verify the deployed assemblies, including `Microsoft.CodeAnalysis`, from a clean publish.

### Detection at startup

Register `RoslynAvailability(bool Available, Version? Version, string? Reason)` once via a singleton factory in `AddCode`. Resolve the validated options through DI at startup.

1. **Not switched off.** If `AppBlocks:Code:CSharp` is `false` (or the obsolete `AppBlocks:EnableRuntimeCompilation` is explicitly set to `false` while `AppBlocks:Code:CSharp` is unset), return unavailable with reason `"C# compilation is turned off in configuration (AppBlocks:Code:CSharp)."` before probing assemblies.
2. **Present.** Call `Assembly.Load(new AssemblyName("Microsoft.CodeAnalysis.CSharp"))` inside a `try`/`catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or BadImageFormatException)`. How the assembly got there does not matter: a direct package reference, `Umbraco.Cms.DevelopmentMode.Backoffice`, or any other package.
3. **Usable.** Check both `Microsoft.CodeAnalysis` and `Microsoft.CodeAnalysis.CSharp` at version 5.0.0 or later. Initialise the isolated compiler and compile a minimal in-memory class. Handle incompatible dependencies or missing APIs at this boundary and report the actual failure. Do not swallow cancellation. A syntax error in a site file is a compilation diagnostic, separate from compiler availability.

The result is registered as a singleton `RoslynAvailability`, shown on the workspace's status bar, checked in `CodeHealthContributor`, and logged in one startup `Information` line naming the Roslyn version found (or a `Warning` when `.cs` files exist in `AppBlocks/Code` without usable Roslyn).

### Loosened restrictions

| Today | Proposed |
| --- | --- |
| Compiles only in Development or with `AppBlocks:EnableRuntimeCompilation` | Compiles and is editable in every environment when Roslyn is present (and `AppBlocks:Code:CSharp` is not `false`). `AppBlocks:Code:ReadOnly` is an optional, off-by-default switch for a site owner who wants a read-only editor for both database and C# procedures. |
| Only Umbraco Administrators may use the section | `[Authorize(Policy = AppBlocksAuthorization.AdministratorPolicy)]`, extended to include the `appBlocksAdministrator` User Group alias alongside Umbraco Administrators and `AppBlocks:AdministratorGroups` (see Security). |
| Code actions also require Settings section access | The Code and Procedures management controllers require backoffice authentication and `AppBlocksAuthorization.AdministratorPolicy`. The Settings section is still needed to reach the menu. |
| Only four extension points are read from the folder | `IProcedurePolicy` joins `CodeExtensionPoints.All` as a fifth extension point, and C# procedure classes registered in `procedures.json` are discovered by name. The four existing extension points remain unchanged. |
| 512 KB a file, 500 files | 1 MB a file (`AppBlocks:Code:MaxFileBytes`), 2,000 files (`AppBlocks:Code:MaxFiles`), both configurable. Path safety rules stay. |
| Roslyn always shipped with the plugin | Roslyn whenever the site has `Microsoft.CodeAnalysis.CSharp` >= 5.0.0, from any package. |

The shared administrator rule, compiler checks and read-only setting are independent. See [Authoring](#authoring) for their effect on management operations.

### Writing a C# procedure

`Procedures/OrderTotals.cs` declares one public, concrete, non-generic class named exactly like the procedure. It can use any namespace. Give it exactly one public instance method called `ExecuteAsync` or `Execute`. This example streams SQL Server rows from the calling data source’s connection, or `AppBlocksDb` when used directly. The executor can stop enumeration at the row limit.

```csharp
using System.Runtime.CompilerServices;
using AurorisNet.AppBlocks.Procedures;

namespace SiteCode.Procedures;

public sealed class OrderTotals
{
    public async IAsyncEnumerable<OrderTotal> ExecuteAsync(
        int customerId, string? status, ProcedureContext context,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await using var db = await context.OpenConnectionAsync(ct: ct);
        await using var cmd = db.CreateCommand("""
            SELECT ORDER_ID, TOTAL FROM ORDERS
            WHERE CUSTOMER_ID = @customerId AND (@status IS NULL OR STATUS = @status)
            """);
        db.AddParameter(cmd, "@customerId", customerId);
        db.AddParameter(cmd, "@status", status);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            yield return new OrderTotal(reader.GetInt32(0), reader.GetDecimal(1));
    }
}

public sealed record OrderTotal(int OrderId, decimal Total);
```

- **Construction.** Use `ActivatorUtilities` in the caller’s DI scope. Dispose the instance after the result is consumed. Keep the generation alive through enumeration, serialisation or `IResult.ExecuteAsync`, including cancellation and failure.
- **Bound by name:** every parameter of a simple type (`string`, integers, `decimal`, `double`, `float`, `bool`, `Guid`, `DateOnly`, `TimeOnly`, `DateTime`, `DateTimeOffset`, enums, their nullable forms, and arrays/`IReadOnlyList<T>` of these) or, for POST JSON (and data-source record binding), a record or class deserialised using the generation's `JsonSerializerOptions`.
- **Bound by type (Context):** `ProcedureContext`, `CancellationToken`, `HttpContext` (null when called outside an HTTP request, or the current request's `HttpContext`), `ClaimsPrincipal`, and `DataSourceUser` (resolved via `DataSourceQueries.ResolveReaderAsync`, `DataSourceUser.Anonymous` for an anonymous visitor). **Bound by name (Context):** a `string` parameter named `abMemberGroups` (ignoring case and underscores) gets the same RFC 4180 CSV string a database procedure gets.
- **Return values.** Unwrap `Task` and `ValueTask`, including their generic forms. Apply the [response rules](#responses) on HTTP calls. A null Single returns 404. Materialise sequences under the row cap before disposing the scope. A custom `IResult` is HTTP-only and owns its status and body. Reject incompatible result types during data source planning. A data source receives typed rows, outputs or a write outcome, independent of HTTP response settings.
- **Refusals.** Throw `ProcedureRefusal` with a public message and an optional field alias. A direct route returns 422 with the standard errors object. A form uses its existing field or form-level validation response.

`ProcedureContext` and `ProcedureRefusal` live in `AppBlocks.Abstractions` under `AurorisNet.AppBlocks.Procedures`, so classes compiled directly into the host project can use them too:

- `Principal` (`ClaimsPrincipal`), `User` (`DataSourceUser`), `Method` (`string?`, `"GET"`/`"POST"` on HTTP routes or `"DATASOURCE"` behind a data source), `RouteValues` (`IReadOnlyDictionary<string, string>`), `ProcedureName` (`string`), `MemberGroups` (`IReadOnlyList<string>`), and `MemberGroupsCsv` (`string`).
- `OpenConnectionAsync(string? name = null, CancellationToken ct = default)` returns a `ProcedureConnection` lease exposing `Connection`, `Transaction`, `CreateCommand` and `AddParameter`. Default to the calling data source’s connection or, on standalone calls, `AppBlocksDb`. Use the data source's existing connection for all reads and writes in a save. The borrowed lease never closes or commits it. Attach the transaction and timeout to each command. Refuse a different connection inside a save. Outside a save, a fresh connection from `IApplicationConnectionFactory` belongs to the lease and is disposed with it or its context. Arbitrary C# can open its own connections or perform external work. The transaction guarantee covers only enlisted commands.

### Discovery and unload safety

The folder still compiles into one `CodeGeneration` in a collectible `AssemblyLoadContext`:

- Each generation owns its own `JsonSerializerOptions` and `DefaultJsonTypeInfoResolver`. Avoid process-wide type caches and returning collectible DTOs to the default HTTP serialiser. Serialise with the generation’s options while it is alive. Store only plain metadata in long-lived plans, receipts and catalogues. Verify unload with a weak reference after requests complete.
- After each compilation, `CodeGeneration` maps each C# entry in `procedures.json` to its class and method, and reports diagnostics for any entry it cannot bind:

| Code | Meaning |
| --- | --- |
| AB0201 | No public non-abstract class with the procedure's name. |
| AB0202 | More than one public class with the procedure's name (across namespaces in the folder). |
| AB0203 | No public instance `Execute` or `ExecuteAsync` method, or more than one overload. |
| AB0204 | A route segment `:name` matches no input parameter of the method. |
| AB0205 | A parameter has a type that cannot bind from a request or context. |

A successful build can have individual discovery errors. Entries with `AB0201` to `AB0205` return 503 and other valid entries run. Match the declaration to its registered file and repeat discovery when registry metadata changes. A compiler error in the shared folder has different semantics. `CodeCompilation` keeps its previous successful generation. Keep the corresponding last working definitions, policies and hashes together. Never attach new route or caller settings to stale code. New entries with no working generation are unavailable. A removed route, missing file or disabled compiler must take effect even if a new build failed.

## Endpoint dispatch

AppBlocks core keeps the one wildcard endpoint below the base path and asks route sources for matches; the Code plugin registers routed procedures as a second route source beside published API endpoints.

### Core changes (`src/AppBlocks/Api`)

```csharp
public interface IApiRouteSource
{
    /// <summary>Routes this source answers, loaded for the current request.</summary>
    ValueTask<IReadOnlyList<ApiRoute>> RoutesAsync(CancellationToken ct);
}

public sealed record ApiRoute(string Method, ApiRouteTemplate Template, string SourceKind, string Alias, Func<ApiCall, Task<IResult>> Handle);
public sealed record ApiCall(HttpContext Http, ClaimsPrincipal Principal, IReadOnlyDictionary<string, string> RouteValues);
```

- Register a scoped endpoint adapter over `ApiEndpointCatalog` and a scoped procedure adapter over the singleton catalogue. Resolve handlers and policies in the request scope. Neither the catalogue nor a cached plan may hold the scoped adapter, controller, principal or an execution delegate that captures a request.
- `ApiEndpointRoutes.HandleAsync` sets `Cache-Control: no-store`, loads routes from every `IApiRouteSource`, finds all routes whose `Template.Match(segments)` succeeds, and:
  1. If no route matches the path for any method: answers `404` (`{ status: 404, title: "Not Found" }`).
  2. Filter by method using an ordinal, case-insensitive comparison. If none match, return 405 with `Allow` listing the distinct methods in GET, POST order. This changes an unknown non-GET path from today’s unconditional 405 to 404.
  3. Orders matching routes for that method by `ApiRouteTemplate.Precedence`, resolves the caller once through `ApplicationAccessPolicy.WebsitePrincipalAsync`, and invokes the winning route's `Handle`.
- Both validators check the same route sources per method. Preserve `ApiEndpointValidator`’s same-batch and alias checks, excluding the record being replaced. A conflicting external edit must never displace a published endpoint. Disable the conflicting procedure and report it. If two stored procedures collide, disable both. A failure or denial on a matched route never falls through to a less specific route.
- `MapApiEndpoints` already sits inside `MapAppBlocks`'s `visitor` group, which applies `VisitorText.ForRequest` and `AppBlocks:RateLimitPolicy` when configured, so procedure routes inherit rate limiting automatically without a second rate-limit check in `ProcedureRunner`.

### A procedure HTTP call, step by step

1. **Availability.** Reserve the recognised route and return 503 for an unavailable implementation or an incompatible revision. This includes a missing compiler, a discovery failure, invalid SQL or a database entry pointing at SQLite.
2. **Caller resolution.** Call `DataSourceQueries.ResolveReaderAsync(users, principal, ct)`. Refuse a null result with 403 even on Anonymous routes. Only an unauthenticated principal resolves to `DataSourceUser.Anonymous`. Follow `UmbracoDataSourceUsers` for dual sessions. It combines two active accounts and retains the active account when only one resolves. Use only resolved identities in the execution context and for token selection.
3. **Allowed callers.**
   - `Anonymous`: admits any resolved caller (`DataSourceUser.Anonymous` or an active account).
   - `SignedIn` requires an active Member or, when `AppBlocks:WebsiteIdentity:IncludeBackOfficeUsers` is enabled, an active backoffice website account. Backoffice **Test** may also simulate the administrator. Return 401 for an anonymous caller and 403 for an authenticated caller who fails the rule.
   - `MemberGroups`: requires `user.IsMember` and membership in at least one of `ProcedureDefinition.MemberGroups` (`user.IsInMemberGroup`). Refuses `DataSourceUser.Anonymous` with `401`, and anyone else with `403`.
4. **POST limits.** Check `Content-Length` and install a bounded body reader before antiforgery, form parsing or buffering. Enforce the same cap without `Content-Length`. Map overflow to 413 and unsupported content to 415.
5. **Antiforgery on POST only.** For every authenticated website principal, including one on an Anonymous POST, require the configured [antiforgery header](https://learn.microsoft.com/en-us/aspnet/core/security/anti-request-forgery?view=aspnetcore-10.0) before calling `IAntiforgery.ValidateRequestAsync`. Missing or invalid tokens return 400. Use the same identity in `HttpContext.User` for token issuance and validation. An unauthenticated Anonymous POST requires the saved opt-in but no token.
   - Active Members, including dual sessions, use the Member identity and `data-api.js`’s `memberRequest`. Use `AppBlocksAuthorization.AntiforgeryTokenPath` and the returned `headerName`. The existing endpoint requires `MemberPolicy`.
   - When `IncludeBackOfficeUsers` is enabled, provide a companion GET at `procedures/antiforgery/token` under `AppBlocks:ApiRoot` for an active backoffice-only website caller. Reuse `GetAndStoreTokens`, the same `{ token, headerName }` response and `no-store`. Send that header through `request`. Keep the existing Member policy intact. Do not register this extra route on sites without the plugin.
6. **Parameter binding.** Bind only the allowed inputs. Refuse missing or invalid values and multipart file parts with 400.
7. **Policies.** All DI and compiled `IProcedurePolicy` instances must allow the call. A refusal returns 401 for anonymous callers or 403 otherwise. In Abstractions define `ProcedurePolicyContext` with procedure name, operation (route method or data source action), optional data source alias, `DataSourceUser`, `ClaimsPrincipal`, read-only bound arguments and optional `HttpContext`. Keep `ProcedureDefinition` and deployment text private to the plugin. Apply the same policy to data source operations, including SQL functions.
8. **Execution.** Run through `DatabaseProcedureExecutor` (using the connection's `ISqlProcedureDialect`) or `CSharpProcedureExecutor` (using the serving `CodeGeneration`).
   - `ProcedureRefusal` or a database error in the engine's application error range answers `422` (`{ status: 422, title, errors }`).
   - A database command timeout (`SqlDialect.IsTimeout`) answers `503`.
   - Exceeding `MaximumRows` on a `Collection` response logs at most once per procedure per minute (as `ApiEndpointRunner` does) and answers `422`.
9. **Shaping.** Write `200` JSON (`{ items }` or single object), `204` empty body, `404` when `Single` finds no row, or pass through a C# `IResult`, always with `Cache-Control: no-store`.

### Catalogue

`ProcedureCatalog` is the singleton source of immutable definitions, runtime status and revisions. Ask `SettingsFile<T>.Read()` for the current version on access. Reconcile on a new file version or compilation and swap a complete snapshot. Resolve scoped services separately for validation and execution. A request must use one compatible set of route, caller rules, parameter metadata and executable code. Reject a stale plan before invocation.

Standalone HTTP calls have no AppBlocks transaction. Procedures own those writes. A later serialisation failure or client retry cannot guarantee rollback or exactly-once execution.

## Data sources backed by procedures

Forms, lists, reports and API endpoint nodes continue to select a data source. Support `PROCEDURE` in the `sqlDataSource` row source and its insert, update and delete sections. Keep inline SQL on other document types unchanged. A page can use one registered procedure through several data sources, each with its own access rules and field mapping.

### Core / plugin bridge (`src/AppBlocks/DataSources`)

Keep the optional plugin behind a core contract. The singleton `DataSourceRuntime` needs metadata. The actual call needs the caller’s scope and, for a save, the open transaction.

- **Parse.** `DataSourceDefinition.Read` recognises a whole `PROCEDURE Name(parameter => value, ...)` call after splitting the write sections. Parse into `ProcedureCallSpec` and typed `ProcedureArgument` values. Reuse this parser for programmatically constructed definitions, planning, usage tracking and rename. Recognise quoted literals, reject duplicate arguments, trailing SQL or malformed calls, and never fall back to raw SQL for a malformed procedure reference. Keep existing tables, SELECTs, handlers and custom statements working without the plugin.
- **Plan.** A singleton `IProcedureBridge` describes a name, its effective revision and supported operations, and renders parameterised SQL for functions. The optional bridge feeds `DataSourceRuntime`’s validation, inspection and request planning paths. Use the same provider type metadata for probe parameters and actual calls. Store no scoped services or collectible C# types on `DataSourcePlan`.
- **Execute.** A scoped `IProcedureInvoker` resolves policies, binds values and calls the routine or authorises a rendered function. Supply the resolved account, form context, operation, verified key and scope, values, connection and transaction where applicable. Return rows, outputs, a refusal or an unavailable outcome. Never convert a missing procedure to a generated statement.
- **Invalidate.** Share one revision calculation across `DataSourceRuntime.PlanKey`, `DataSourcePlan.ContractVersion`, `PublishedDataCatalog.PlanOf` / `SourceVersion` and `PublishedReportCatalog.QueryOf`. Include the existing definition and connection revisions and every referenced procedure’s identity, availability, caller rules, signature and observed code revision. Hash the source set of the serving C# generation so shared helper and policy changes survive process restarts. Use a process-local generation number only for in-memory invalidation. Invalidate failed plans too. A version change forces an open form through the existing `definitionVersion` check.
- **Unavailable.** Missing plugin, missing entry or incompatible signature fails publishing with an actionable message. At runtime preserve the published route and source identity so callers receive 503. Distinguish this from a path that was never registered and from an ordinary query error. `ApiEndpointCatalog` currently drops invalid definitions and `ApiEndpointRunner` maps generic query failures to 500. Both need this distinction.

A data source names a procedure by its `procedures.json` name, with named arguments only (or empty/omitted parentheses when no explicit arguments are passed):

```text
PROCEDURE OrderList(customerId => :PARAM.customer, status => :PARAM.status)
```

Accept quoted strings, numbers, `NULL` and the existing bind variables `:PARAM.name`, `:APP.name`, `:USER_SID`, `:USER_NAME`, `:USER_KEY`, `:USER_EMAIL`, `:NOW` and `:NOW_UTC`. Allow `:FIELD.alias` only in writes and `:REPORT.name` only in a row source. Reject `:ARG.` and `:USER_GROUPS`. Include parsed arguments in `ApplicationNames()`, `ReportNames()`, `BindsUser` and `WritesBindUser`. A user-dependent argument still requires sign-in. The server-supplied `ab_member_groups` alone permits an anonymous caller and gives an empty value.

Validate each name, operation, argument and connection. A database procedure must use the data source’s connection. Reject output-only, context, raw HTTP body and unknown arguments. Explicit inputs may override ordinary field binding. Refuse ambiguous field/column matches and attempts to override verified keys, link values or server-managed audit values.

### Planning operations

`DataSourcePlan.Writable` currently requires a target table and mapped keys. Introduce separate capabilities for query, load by key, create, update and delete. Use them in `SqlDataSource`, tabular and detail operations, previews, field validation and form permissions. Keep the existing target checks for generated and custom SQL. A procedure write can use a logical field without a `TableColumn`. Check that each enabled operation has a valid implementation and bindable fields.

| Source | Reads | Writes |
| --- | --- | --- |
| Table or SELECT | Existing SQL path | Existing rules for SQL, or a procedure per operation |
| Table-returning function | SQL, including reports | Use procedure writes where no physical target can be verified |
| In-memory procedure | Bounded rows for forms, lists and API endpoints | Procedure writes by mapped key |
| Empty source | Create form initialisation only | Insert procedure only, no key required |

For a create-only source, change the existing `source` property in [sqldatasource.xml](../../src/AppBlocks/Schema/ContentTypes/sqldatasource.xml) from mandatory to optional, preserving its key and alias. Update the editor help and the installed definition through [SchemaInstaller.UpdateAsync](../developing.md#definitions-a-new-version-changes), respecting site-owned definitions. Move the non-empty check in `DataSourceDefinition.Read` after parsing the operations. Permit an empty value only with `AllowInsert`, a procedure insert and no update or delete. Reject row restrictions, key-dependent actions, detail batches and read consumers for this shape. Verify both new and upgraded sites.

### Retrieval

The row source may be a table name, a SELECT, or a `PROCEDURE` call. How AppBlocks reads it depends on what the underlying routine is:

| Routine kind | How AppBlocks reads it | Schema discovery | Filters, sorting, paging, key lookup |
| --- | --- | --- | --- |
| **Pushed down:** SQL Server table-valued `FUNCTION`, PostgreSQL `FUNCTION` returning `TABLE` or `SETOF`, Oracle pipelined `FUNCTION` (11.2 and 12+) | Rendered as a `FROM` query (`SELECT * FROM [dbo].[OrderList](@p0, @p1)`, `SELECT * FROM "public"."order_list"(customer_id => @p0)`, or `TABLE("SCHEMA"."ORDERLIST"(...))` on Oracle) | `SqlDialect.Probe` (`WHERE 1 = 0` with `CommandBehavior.SchemaOnly`), identical to a SELECT row source | Pushed down to the database like any SELECT row source. `DataSourceReadQuery` produces standard SQL, so Interactive Reports, `RowRestriction`, `Order by` and limits all work unchanged. |
| **In-memory** SQL Server, Oracle and PostgreSQL procedures and C# methods | Materialise at most `maxRows`, detecting overflow with one extra row before returning anything. | Use public properties of the C# row type, PostgreSQL output columns or SQL Server’s `sys.dm_exec_describe_first_result_set_for_object`. For Oracle cursors and other indeterminate results, require complete column and kind declarations in Mapping. Never run a write-capable procedure to discover its schema. | Validate the actual columns, apply key and parent scope, then order and apply the consumer’s limits. Share `DataSourceQueries`’ supplied-row comparer. Reject duplicate matches on a key. |

The starter template for a database procedure meant for retrieval writes a table-valued function (or pipelined function on Oracle) so pushdown keeps large results fast and works with Interactive Reports.

At publish, verify that every required argument has a source for each supported operation. Use a declared default for omission and bind null only where permitted. Context always comes from the caller. For a keyed in-memory load, supply each matching key by column or field alias. A detail read may consume the verified link value. An input available only during a keyed or scoped read cannot satisfy a general list request. Validate the returned keys and links even when they were supplied to the procedure.

Run the caller and policy checks for both retrieval paths, including loads during save and read-back. Reuse `DataSourceQueries.AuthorizeAsync` for external engines. `DataSourceReportAccess` and `DataSourceReportBindings` must authorise and bind the same user, arguments and plan revision for reports, saved views, exports and previews. Keep `:REPORT.` markers for the report engine. Identify deferred arguments explicitly to policies and deny execution when a required policy decision depends on a value that is unavailable. Never substitute an anonymous caller for a failed account resolution.

**Row restriction and Interactive Reports on in-memory procedures:**
- A `RowRestriction` is SQL, so it is allowed only on pushed-down function sources. Publishing a data source with a non-empty `RowRestriction` over an in-memory procedure refuses with a clear message telling the author to enforce the restriction inside the procedure or use a table-valued function.
- `DataSourceRuntime.PrepareQuery` returns no SQL projection for an in-memory or create-only source. Filter the Interactive Reports picker and refuse the same selection in the server-side published and block report validators. Explain that a table-valued function or view is required. Recheck at execution in case the source changed after publication.

### Submission

Insert, Update and Delete in `CustomStatements` (`-- insert`, `-- update`, `-- delete`) may each be a `PROCEDURE` call in place of generated or custom SQL.

- **Bind the validated row.** Apply field validation, defaults, audit values and the backing class as for existing saves. On insert use the completed new row. On update overlay submitted changes on the current visible row so omitted fields retain their values. On delete use the verified key and current row. Match remaining inputs by field alias or column, ignoring case and underscores only when unambiguous. A handler that already completed a write must not trigger a second write.
- **Create only.** Derive fields from unbound, non-context input parameters. Exclude outputs and server-supplied inputs. Apply Mapping and validate the result at publish. `CreateAsync` returns the submitted form values without a reload. Preserve submission-key protection. Today `DataSourceReceipt` requires a record key and retries call `LoadAsync`. Extend the receipt to represent a completed create with no read-back. A retry with the same hash and current permission returns the same success without invoking the procedure. A changed payload is refused. Keep the existing receipt lifetime and capacity.
- **New key.** For a readable source require every key component from named output parameters, one result row or validated natural key inputs. A scalar C# result can supply one key. Reject missing, ambiguous or unconvertible keys. Reload using the same transaction and verify scope before committing. A failed reload rolls back the insert.
- **Concurrency.** `SqlDataSource.LockAsync` needs a physical target and mapped keys. Keep its lock, reload and checksum comparison for a verified target. Refuse `Checksum` at publish when no such target exists. A comparison before calling a procedure without a lock would still lose concurrent edits. Never silently downgrade. `LastSaveWins` still loads the visible row and verifies scope. The procedure must change exactly the intended row or report a conflict or refusal. Do not infer success or conflict from a provider’s affected-row count for a routine.
- **Transactions.** Reuse the data source’s open `DbConnection` and `DbTransaction` for database calls and C# leases. Document that a participating routine cannot commit, roll back, issue implicitly committing DDL or move writes to an independent transaction. Such work would break rollback of the master and detail rows.
- **Refusals.** Map these intentional errors to 422 with a public validation message.
  - SQL Server uses the application error number (`>= 50000`) and the matching error’s message from the provider’s error collection.
  - PostgreSQL uses `SqlState == "P0001"` and only `MessageText`.
  - Oracle uses `RAISE_APPLICATION_ERROR` in the range `-20000` to `-20999`. Check the positive provider number and strip the ORA prefix and stack lines.
  - C# uses `ProcedureRefusal(message, field)`. Use a matching field alias or the form-level key `""`.

  Extract only the intended application message. Exclude provider detail, SQL, hints and stack frames. Use the existing generic `databaseRefusal` (422) or `databaseTimeout` (503) for other database failures in forms. Unexpected C# faults remain server errors. Never commit a failed batch.
- **Who may call.** Preserve data source access, read/write groups, anonymous-write opt-in, backing classes and `IDataSourcePolicy` at their existing stages. Enforce the procedure’s caller rule and every `IProcedurePolicy` before invocation. Both sets must allow the operation, including a read needed by a write. A deferred caller rule skips only the extra caller restriction. It never skips a policy. The route’s HTTP verb, request binding and response envelope do not apply to data source calls.

### Master and detail

AppBlocks already has master and detail infrastructure, and procedures plug into it rather than adding a second one:

- **Detail forms.** A form block with Parent form, Parent page and Link field shows the records of one master. The master's key comes from the page's key parameter. `FormRelationship` loads the master through its own published form, which proves the caller may see it, and then scopes the detail data source to Link field equals master key (`DataSourceScope`). Chains of parent forms work, each level checked.
- **Detail rows saved with the master.** A Tabular form block owned by its form sends its row changes with the master's save. `ITransactionalFormResource.SaveWithDetailsAsync` writes the master, then every `DataSourceDetailBatch`, in one transaction, and rolls all of it back if any part refuses. A detail source must share the master's connection (`SqlDataSource.SharesConnectionWith`).
- **Interactive Reports.** A report's Open and Create links lead to master and detail forms and carry the keys they need (`ReportFormTarget`).

What procedures add to it:

- **Scope.** Apply the verified link as a SQL predicate for a function or as a postcondition on every in-memory row. Pass it as input where declared. Reject mismatched submitted links and force the verified value on writes. Recheck on read-back. This protects the rows AppBlocks returns. Trusted procedure code must enforce its own key and parent conditions when changing rows.
- **Any mix.** A master may be a table and its detail a procedure, or the reverse, or both procedures, or a C# procedure on either side. (For a C# procedure-backed `SqlDataSource`, the data source node's `Connection` names the database connection whose transaction the C# procedure shares via `ProcedureContext.OpenConnectionAsync()`.)
- **A new master with new details.** On a create, the master's new key comes back from its insert — whether a generated `INSERT`, a database procedure's output parameter or result row, or a C# procedure's return value — and fills the link field of every detail row before their procedures run, as the generated path does today.
- **One transaction.** Reject a different connection at publish and recheck before the first write. `FormSubmissionService.SaveWithDetailsAsync` currently falls back to sequential saves when `SharesConnectionWith` fails. Do not use that fallback for a procedure-backed batch requiring atomicity. Refuse it before saving the master, including where the master cannot supply the required transaction. Keep existing behaviour for unrelated forms.
- **One call per changed row.** Each created, updated or deleted detail row calls the detail source's insert, update or delete procedure once, in the batch's order, inside the master's transaction. Any refusal reports the batch's block and row index and rolls back the entire master and detail transaction.
- **Nested HTTP payloads.** A direct C# route can return a record with detail collections and accept a nested JSON object. A database route can return native JSON where supported and parse nested input or `ab_body` using `OPENJSON`, `jsonb_to_recordset` or `JSON_TABLE` on Oracle 12.2+. SQL Server `FOR JSON` text follows the [response conversion](#responses). Sending nested JSON alone never invokes `SaveWithDetailsAsync`.

### What does not change

Forms and blocks still select their data source as before. Reuse the existing data source and master/detail APIs. Core planning, validation, execution and the Interactive Reports adapter need the changes above. No upstream `AurorisNet.InteractiveReports` API change is planned.

## Usage tracking with Umbraco relations

Store direct references in Umbraco relations. For this release the direct owners are `sqlDataSource` documents. A procedure can be named by `source` and by any of the three operations in `customStatements`. Count both published and saved draft values. External calls, SQL inside other routines and arbitrary C# references are outside this inventory.

**What AppBlocks does today.** AppBlocks registers `DocumentReferenceTracking` (in `DocumentReferenceEditor.cs`), an `IDataValueReferenceFactory`, so Umbraco's built-in reference tracking records when a block's document picker or a report's source points at a data source document node. Blocks are identified by their `ContentKey`, a `Guid`, which form relationships already store (`parentForm`). Procedures are not Umbraco entities: they have no row in `umbracoNode` and no UDI, so `IDataValueReferenceFactory` cannot point at them, and a custom relation type managed through `IRelationService` is used.

### The relation type

Use `IRelationService.GetRelationTypeByAlias` and `Save` to ensure one relation type on `UmbracoApplicationStartedNotification`, once Umbraco is running. Recheck lazily before the first write. Reuse an existing matching type and report incompatible settings instead of changing another owner’s type. The operation must be idempotent with schema and content migrations disabled.

| Setting | Value |
| --- | --- |
| Alias | `appBlocksProcedureUsage` |
| Name | AppBlocks procedure usage |
| Parent object type | Document (`Constants.ObjectTypes.Document`) |
| Child object type | Document (`Constants.ObjectTypes.Document`) |
| Bidirectional | No (`IsBidirectional = false`) |
| Dependency | **No (`IsDependency = false`)** |

Two Umbraco schema constraints shape how relations are stored:

1. **`IX_umbracoRelation_parentChildType` is a unique index on `(parentId, childId, relType)`.** Because procedures have no `umbracoNode` row, both `parentId` and `childId` are the `Id` of the document holding the usage — which means Umbraco allows **at most one `appBlocksProcedureUsage` relation row per document** (not one row per usage).
2. **Self-relations must have `IsDependency = false`.** Setting `IsDependency = true` when `parentId == childId` would cause Umbraco's reference tracking (`DisableDeleteWhenReferenced` / `DisableUnpublishWhenReferenced`) to treat the document as depended upon by itself, blocking authors from deleting or unpublishing their own data source, while doing nothing for procedure deletion (which runs in `ProceduresController`, not Umbraco's node service).

Keep one self-relation per document with any direct usage. Use `IRelationService.GetByParentAndChildId` with the specific type, then `Save` or `Delete`. The relation is an index. The document remains authoritative. Store compact JSON in `Comment`.

```json
{"u":[{"p":"OrderList","k":"Retrieval"},{"p":"OrderInsert","k":"Insert"}]}
```

Store distinct pairs of procedure name (`p`) and operation (`k`, one of Retrieval, Insert, Update or Delete). The operation identifies the property. Include both versions when a published document and its draft reference different procedures. If the serialised comment exceeds 1,000 characters, store `{"more":true}` and rescan that document on lookup. Never truncate a name or JSON value. Remove the relation when neither version uses a procedure.

### Master and detail usage

For **Used by**, page through the procedure relations with `IRelationService.GetPagedByRelationTypeKeyAsync`. For each matching data source use Umbraco’s `ITrackedReferencesService.GetPagedRelationsForItemAsync` with `filterMustBeIsDependency: false` and inspect the actual values, including alias-based references through `FormInventory`. Exclude the self-relation. Distinguish forms, parent and detail forms, tabular rows, reports, lists and API endpoints. Deduplicate by document, block and culture. Store no indirect relations. Restrict visible names and links to documents the administrator can access. Report additional restricted usages without revealing their content.

### When relations change

- **Saved, published or unpublished.** Handle `ContentSavedNotification`, `ContentPublishedNotification` and `ContentUnpublishedNotification`. Re-read affected documents through `IContentService`. Inspect both `EditedValue` and `PublishedValue` where published, as [SchemaUsage](../../src/AppBlocks/Migrations/Setup/SchemaUsage.cs) does. A draft that removes a call must not hide the live usage. Reconcile from current content on restore too. Keep the relation in the recycle bin and label it. Permanent removal follows Umbraco’s relation cleanup.
- **Rebuild.** Page through documents including trashed items. Reconcile through the same service and remove stale relations of this type only. Record the `AppBlocks.Code.ProcedureUsagesSeeded` marker through Umbraco’s key-value service only after a complete pass. Retry interrupted passes. An incomplete index is never evidence of zero usage. Recheck direct references from content before destructive actions.
- **Rename.** Offer **Update referencing documents to the new name** checked by default. Preview the affected versions. Check the acting user’s document permissions, including start nodes and publish rights, and detect edits since preview before changing anything. Rewrite only the parsed procedure name in direct calls. Leave indirect pages, SQL comments, quoted strings and other identifiers alone.
- **Preserve drafts.** Reuse the [ContentPatcher](../../src/AppBlocks/Migrations/Setup/ContentPatcher.cs) pattern, extending it to patch both properties together under the current user. Patch the published version and republish only affected, already-published cultures. Restore any newer draft with its own changes applied and save it without publishing. A draft-only change requires no publish. Respect cancelled saves, failed publishes, trashed documents and scheduled content.
- **Partial failure.** Keep both names available to data sources during a requested rewrite. Stage the new name without a route, preserving the old caller rule, and switch the route once when the rewrite succeeds. Never register two copies of the route. If a rewrite fails, retain the old registration and report outstanding usages. A retry skips completed work. If the author deliberately skips rewriting, explain that the old references will become unavailable. An Umbraco scope cannot undo external DDL or file changes.
- **Delete.** List usages and require the exact procedure name when in use. Keep references on the owning documents so health reports the broken calls. Affected sources return 503 until repaired.

### Where authors see it

- The procedure editor gains a **Used by** panel listing direct data-source usages and indirect page/form/master-detail/report/endpoint usages, each with a backoffice deep link built from `backofficePath` in `App_Plugins/AppBlocks/api.js`.
- Rename and Delete show the same list before they act.
- The tree marks procedures with zero known content usages only after a complete scan. A public route can have external callers even when this count is zero.
- `CodeHealthContributor` warns when any non-recycled document's `appBlocksProcedureUsage` relation names a procedure missing from `procedures.json`.

## Security, validation and errors

Treat authors and anyone who can replace the registry or C# files as trusted server administrators. C# runs with the site’s rights. Database code can exercise the connection’s rights and any privileges granted by the routine’s execution context. Restrict file access and keep code and configuration outside static file serving.

### Authoring

- Authoring requires an active, unlocked backoffice User who passes `AppBlocksAuthorization.AdministratorPolicy` — plus usable Roslyn (`RoslynAvailability.Available`) for C# files and C# procedures.
- Extend `ApplicationAccessPolicy.IsBackOfficeAdministrator` to recognise the User Group alias `appBlocksAdministrator` alongside Umbraco’s Administrators and `AppBlocks:AdministratorGroups`. Check current membership through the shared policy. Do not create groups, grant sections or alter document permissions implicitly. Review existing memberships before rollout because the shared rule grants code authoring wherever the policy is used.
- Keep `ManagementApiControllerBase` and the versioned management API routes. Apply `AppBlocksAuthorization.AdministratorPolicy` to both controllers. Remove the extra Settings requirement and replace `CodeController.MayManageCodeAsync`’s hard-coded admin check. Reuse `isAdministrator()` in `code-condition.js` and keep the access probe consistent. The menu stays under **Settings → AppBlocks**, so opening it still needs that section. Other controllers retain any additional Umbraco permissions they already require.
- Audit each create, save, rename, delete, import, deploy, overwrite, rebuild and **Test** with Umbraco’s `IAuditService`. Include actual actor, operation, name, location, connection and outcome, including partial failure. Use `AppBlocks procedure` or `AppBlocks C#`. Exclude source, arguments and returned data.
- `AppBlocks:Code:ReadOnly` defaults to false. When enabled, reject all editor mutations and procedure **Test** with 409, including direct requests to either controller. A test can write even when its HTTP method is GET. Existing runtime calls and ordinary content reference tracking continue. File watchers must not persist refreshed caches in this mode.
- No sandbox exists for C#. The docs say so plainly, as the plugin README does now.

### Calling

- For routed procedures, **Allowed callers** defaults to `SignedIn`. Existing data sources retain their own Access setting. `Anonymous` means public to the internet, as `Public` does for API endpoints; combining `Anonymous` with `POST` requires `AllowAnonymousPost = true` at save time. Backoffice User Groups are not offered as procedure caller groups. A database routine cannot read Umbraco member cookies itself, so AppBlocks enforces **Allowed callers** before dispatch, and `ab_member_groups` is solely for finer per-row or per-branch logic inside the routine, never a replacement for that gate.
- A disabled or locked-out account grants no access. Return 403 when the principal is authenticated and no active account resolves, even on Anonymous routes.
- Require antiforgery for admitted authenticated website sessions. With backoffice website identity off, a backoffice cookie alone supplies no website identity or privileges.
- Database values are always bound as `DbParameter`s; schema and object names come from validated identifiers quoted through `SqlDialect.Quote`, never concatenated from a request.
- Request bodies are capped by `AppBlocks:Procedures:MaxBodyBytes`; only the three supported POST content types are parsed, and multipart file parts are rejected (`400`).
- Log the procedure name, route template and failure category. Omit personal values, request bodies, credentials and raw database diagnostics from routine logging. Author-written refusals are public messages. Do not put sensitive information in them.

### Save-time validation

Validate names and provider limits, location, driver or compiler, route/method pairing, per-method conflicts, positive `MaximumRows`, caller rule and the anonymous POST confirmation. Validate the chosen Umbraco Member groups on save and refuse missing groups on use. Validate the SQL header, schema and statement boundaries before executing DDL. Validate actual signature, directions, required values, context bindings, route parameters and response compatibility after discovery. Report all independent problems available at each stage, with one-based line and column where possible.

### Status codes (HTTP routes)

| Status | When |
| --- | --- |
| 200 | Collection or Single with a row |
| 204 | Response None |
| 400 | Malformed JSON, missing or unconvertible parameter, missing/invalid antiforgery token on an authenticated POST, or a file part in `multipart/form-data` |
| 401 / 403 | No identity when one is required, or a denied anonymous request, gives 401. An authenticated request without an eligible account or permission gives 403. |
| 404 | No route matches the path, or Single response found no row |
| 405 | Path matches one or more routes, but none for this HTTP method; `Allow` lists the available methods (`GET`, `POST`, or `GET, POST`) |
| 413 | POST body exceeds `AppBlocks:Procedures:MaxBodyBytes` |
| 415 | POST with an unsupported `Content-Type` |
| 422 | Collection exceeds `MaximumRows`, or the procedure raised an intentional refusal (`ProcedureRefusal` in C#, SQL Server `>= 50000`, PostgreSQL `P0001`, Oracle `-20000`..`-20999`) |
| 500 | Unhandled exception in C# or non-application database error; details only in the server log, and in backoffice **Test** for administrators |
| 503 | Location unavailable (no Roslyn, `AB0201`–`AB0205`, `NotDeployed`, `Invalid`, `Missing`, SQLite database target), or database command timeout |

Standard errors have `{ status, title }` plus `errors` on 400 and 422. Only an administrator’s **Test** can return diagnostic `detail`, with secrets removed. Never forward a provider exception or stack trace to a website caller.

### Configuration settings

Follow the [application settings checklist](../developing.md#add-an-application-setting). Bind the new nested settings separately from `CodeOptions.Section`, which is currently `AppBlocks`. Validate positive file, count and body limits and a non-negative timeout at startup. Document defaults, update `src/AppBlocks/SettingsSchema/appsettings-schema.AppBlocks.json` and register the options in `SettingsSchemaTests`. Check configuration key presence for the obsolete switch, since its existing Boolean default cannot distinguish absent from explicit false.

| Setting | Default | What it does |
| --- | --- | --- |
| `AppBlocks:Code:CSharp` | `true` | Enables runtime C# compilation and C# procedure execution when Roslyn (`Microsoft.CodeAnalysis.CSharp` >= 5.0.0) is present. Set to `false` to disable C# while keeping database procedures active. |
| `AppBlocks:Code:ReadOnly` | `false` | Refuses editor mutations and procedure Test with 409. Existing procedures and compiled classes still run. |
| `AppBlocks:Code:MaxFileBytes` | `1048576` (1 MB) | Largest `.cs` file `CodeFolder` writes or `CodeCompilation` compiles. |
| `AppBlocks:Code:MaxFiles` | `2000` | Most `.cs` files `CodeFolder` accepts. |
| `AppBlocks:Procedures:MaxBodyBytes` | `1048576` (1 MB) | Largest POST body a routed procedure accepts before answering `413`. |
| `AppBlocks:Procedures:CommandTimeoutSeconds` | `30` | Command timeout for database procedure calls (`0` waits without limit; timeouts answer `503`). |

### Health

`CodeHealthContributor` (renamed label `"Procedures & C#"`) reports:
- `.cs` files present in `AppBlocks/Code` (or C# entries in `procedures.json`) while Roslyn is unavailable;
- `procedures.json` failing to parse, or entries failing validation (including any Database entry pointing at a SQLite connection);
- database procedures in `NotDeployed`, `Invalid`, `Drifted` or `Missing` state;
- C# procedures missing their `.cs` file or failing discovery (`AB0201`–`AB0205`);
- non-recycled documents carrying an `appBlocksProcedureUsage` relation for a procedure name absent from `procedures.json`.

## Migration from the current plugin

The plugin drops its transitive compiler dependency and changes the default outside Development. Before upgrading, check the published site for compatible Roslyn assemblies, review the C# folder and verify who belongs to every AppBlocks administrator group. Previously dormant code may now execute in Production. Set `AppBlocks:Code:CSharp=false` before deployment if compilation must remain disabled. `ReadOnly` alone does not disable execution.

- **Existing classes.** Every `.cs` file still compiles into the same generation and still supplies the four existing extension points. Nothing moves.
- **A folder already named `Procedures`.** Its `.cs` files with no entry in `procedures.json` stay plain classes. Only an entry in `procedures.json` makes a procedure, and the editor offers **Register as procedure** for such a class.
- **Roslyn.** Sites with a working compiler need no additional reference. If C# files or registrations exist without a usable compiler, show the same actionable warning at startup, in health and in the workspace. Distinguish explicit disablement from missing, old or incompatible assemblies.
- **Access.** Backoffice users in `appBlocksAdministrator` or `AppBlocks:AdministratorGroups` gain access to the Code/Procedures endpoints alongside Umbraco Administrators, and management API actions drop the `[Authorize(Policy = AuthorizationPolicies.SectionAccessSettings)]` attribute. Note both in `CHANGELOG.md`.
- **`AppBlocks:EnableRuntimeCompilation`.** Obsolete. If `AppBlocks:EnableRuntimeCompilation` is explicitly configured as `false` and `AppBlocks:Code:CSharp` is not set, treat it as `AppBlocks:Code:CSharp = false` and log a startup deprecation notice. Remove the shim in 1.0.0.
- **Wizard.** The form class and backing class recipes stay. **New → Procedure** generates a dialect-specific SQL template (stored procedure or table-valued/pipelined function) or a C# procedure template.
- **Schema.** No new application tables or `Migrations/1.0.0-*` SQL scripts are required. The native `sqlDataSource` definition does change for create-only forms. Preserve its existing keys and aliases. Ensure the relation type through `IRelationService`.
- **Testing package.** Add `ProceduresClient` to `src/AppBlocks.Testing` for calling routed procedures over HTTP (GET, POST JSON, POST form, Member and opt-in backoffice antiforgery), update `src/AppBlocks.Testing/README.md`, and record public types in `PublicAPI.Unshipped.txt`.
- **Docs.** New `docs/procedures.md`; updates to `docs/api-endpoints.md` (shared routes with procedures, POST, 405 `Allow`), `docs/database-setup.md` (procedure authoring grants), `docs/site-integration.md` (new settings, `appBlocksAdministrator`, and `procedures.json` beside `connections.json`), `plugins/Code/src/README.md`, `AppBlocksServers.Warning` (mentioning `procedures.json` among per-server files), and `CHANGELOG.md`.
- **Release order.** Ship the core, Code and Interactive Reports adapter changes together. Confirm the packaged AppHost resolves a usable compiler through `Umbraco.Cms.DevelopmentMode.Backoffice` before relying on transitive compilation.
- **Authorship.** Commits and pull requests carry Aleena as the sole author, with no `Co-Authored-By` or AI attribution lines.

## Testing approach

Run the new cases alongside the existing API, form, data source, Code and report suites. Use SQLite and LocalDB in CI and the [explicit live database tests](../developing.md#live-database-tests) for PostgreSQL and Oracle. Running `oracle11g` mode on a newer server checks SQL generation only. Verify 11.2 behaviour against that server version.

| Layer | Project | What it proves |
| --- | --- | --- |
| Binding | `plugins/Code/tests` | Name limits, quoted headers, extra statements, route conflicts and precedence. Omitted versus null inputs, reserved parameters, duplicate names, nested JSON and `ab_body`, repeated form fields, invalid values, CSV quoting and overflow. Auto shapes for zero, one, two and excessive rows. |
| Packaging | Published hosts launched from `plugins/Code/tests` | Inspect the packed dependencies and run cold hosts with absent, too-old, mismatched, minimum, transitive 5.9 and direct 5.12 compilers. Boot real Umbraco and discover controllers. Without usable Roslyn, database routes still work, C# routes return 503 and health gives the reason. Check explicit false versus absent legacy configuration. |
| Compilation | `CodeCompilationTests` | Exercise `AB0201`–`AB0205` separately from a failed shared build. Preserve the last working generation. Remove a route during a failed build. Recompile while executing a policy, DTO response and custom result. Verify the old assembly unloads. |
| Registry | `plugins/Code/tests` | Round-trip JSON, reload edits, isolate duplicate or invalid entries, recover after malformed JSON and restart. Race two saves, reject stale revisions and inject failures after DDL commit. Check drift after a fresh deployment, an external edit and a signature change. Retry partial Deploy all. |
| SQL Server | LocalDB, `[LocalDbFact]` | Exercise deploy, import, rename, delete, table-valued functions, defaults in T-SQL, positional DEFAULT, scalar outputs after reader disposal and `THROW 50001`. Preserve unmanaged objects and verify rollback before commit. |
| PostgreSQL | Explicit live tests | Named calls, omitted defaults, required OUT placeholders, INOUT rows, case folding, table results, canonical source round-trip, overload rejection, preservation of grants, rollback on failed signature change and `P0001`. |
| Oracle | Explicit live tests | 11.2 cursors, 12+ implicit results, pipelined functions, actual compatibility limits, import of stored source, invalid replacement, recovery after implicit commit and a sanitised `-20001` refusal. |
| HTTP | `ProceduresClient`, `ApiEndpointHttpTests` | Route-less 404, unknown POST 404, 405 and Allow, GET precedence and no fallback on denial. Test Member, backoffice-only, dual, anonymous, disabled and locked-out callers. Exercise configured paths and header, anonymous POST opt-in, missing tokens, chunked 413, file rejection, 415, 422, 503 and no-store. |
| Management | Backoffice HTTP tests | Exercise the three administrator paths with and without Settings access. Revoke membership mid-session. Check real and simulated identities, unauthorised requests, read-only writes and Test, and audit attribution. Cover all six settings in `SettingsSchemaTests`. |
| Data sources | SQLite, LocalDB and live fixtures | Each operation independently and in mixed plans, field mapping, partial updates, composite keys, outputs and failed read-back. Repeated create without a key must execute once within the receipt window. Exercise competing checksum updates and refusal without a lock target. Check missing plugin and changes to code, caller rules or availability invalidate plans and forms. |
| Reports and lists | Core and Interactive Reports suites | Exercise pushed-down functions with restricted callers, policies, report parameters, previews and exports. Refuse incompatible sources in the picker, at publish and on use. Check ordering and bounds of in-memory results. |
| Master and detail | SQLite and LocalDB | Mix tables and procedures in both directions. Assert generated keys, verified links, rejected mismatches, one call per changed row and rollback on a later refusal. Recheck a changed connection before any write. Include nested HTTP payloads. |
| Usages | Umbraco on SQLite | One non-dependency self-relation for multiple operations. Change only the draft, publish, unpublish, recycle, restore, rebuild and delete. Test restricted documents, failed republish and resumable rename. Verify neither draft content nor unpublished cultures go live. Require typed delete and verify 503 and health. |
| Browser and site | `plugins/Code/tests/ui/csharp-editor.browser.test.mjs` and `samples/AppBlocks.Demo` | Exercise the four blocks, availability, saved parameters, Test and Used by. Verify native create-only publishing on clean and upgraded sites. Run a routed C# procedure and a procedure-backed form against seeded SQLite tasks. |

Use `tests/test-changed.ps1 -List` to pick suites, and `../AurorisNet.Build/scripts/Invoke-SharedDotnet.ps1` when checkouts share outputs, as `AGENTS.md` describes.

## Implementation plan

Implement in nine phases. Test each phase as it lands. Release the authoring changes together with their access checks, usage tracking, upgrade notes and clean-install tests.

1. **Compiler and access.** Add the private reference, isolated probe, site fixtures and options. Update the shared administrator check, menu condition and both management guards. Launch the packaging fixtures from the normal Code tests so `tests/test-changed.ps1` discovers them.
2. **Core routing.** Add scoped route sources, path-first dispatch, shared overlap validation and response conversion. Preserve existing endpoint tests and add coverage for the 404 change.
3. **Registry.** Add definitions, storage, revisions, validation, immutable snapshots and recovery states. Test concurrent and external edits.
4. **C# and execution.** Add the shared context, connection lease, refusal and policy contracts. Implement discovery, generation ownership, binding, caller checks, antiforgery, response shaping and the test client.
5. **Database routines.** Add dialects, typed calls, deployment, catalogue verification, import, drift recovery and Deploy all.
6. **Management.** Connect the four-block editor to the management API. Include availability, failed edits, test identity, read-only guards, audit and conflict handling.
7. **Data sources.** Update the native document definition, parser, bridge, operation planning, cache dependencies, report integration and all read/write paths. Verify create receipts, checksums, scope and master/detail rollback.
8. **Usage tracking.** Ensure and rebuild the relation index. Resolve indirect references and finish the draft-preserving rename and typed delete workflows.
9. **Release.** Complete the documentation, public API baselines, settings, health messages, changelog and demo listed under [migration](#migration-from-the-current-plugin). Verify packaged upgrades and clean installation.

New files:

| Path | Holds |
| --- | --- |
| `src/AppBlocks.Abstractions/Procedures/ProcedureContext.cs` | `ProcedureContext`, `ProcedureConnection` lease |
| `src/AppBlocks.Abstractions/Procedures/ProcedureRefusal.cs` | `ProcedureRefusal` exception |
| `src/AppBlocks.Abstractions/Procedures/IProcedurePolicy.cs` | `IProcedurePolicy`, `ProcedurePolicyContext` |
| `src/AppBlocks/Api/ApiRouteSource.cs` | `IApiRouteSource`, `ApiRoute`, `ApiCall` |
| `src/AppBlocks/DataSources/ProcedureBridge.cs` | `IProcedureBridge`, `IProcedureInvoker`, `ProcedureCallSpec`, `ProcedureArgument` |
| `src/AppBlocks.Testing/ProceduresClient.cs` | HTTP testing client for routed procedures |
| `plugins/Code/src/RoslynProbe.cs` | `RoslynProbe`, `RoslynAvailability`, `NoInlining` host boundary |
| `plugins/Code/src/Procedures/ProcedureDefinition.cs` | `ProcedureDefinition`, `ProcedureParameter` and enums |
| `plugins/Code/src/Procedures/ProcedureStore.cs` | `procedures.json` via `SettingsFile<T>`, atomic updates and drift checks |
| `plugins/Code/src/Procedures/ProcedureCatalog.cs` | In-memory catalogue, immutable snapshots and revisions |
| `plugins/Code/src/Procedures/ProcedureValidator.cs` | Save-time validation |
| `plugins/Code/src/Procedures/ParameterBinder.cs` | Path, query, JSON/form body, data-source record and context binding |
| `plugins/Code/src/Procedures/ProcedureRouteSource.cs` | Scoped `IApiRouteSource` over the catalogue |
| `plugins/Code/src/Procedures/ProcedureBridge.cs` | Singleton metadata bridge and scoped invoker for data sources |
| `plugins/Code/src/Procedures/ProcedureRunner.cs` | Shared caller checks, binding, policy evaluation and execution with separate HTTP and Test responses |
| `plugins/Code/src/Procedures/ProcedureUsageService.cs` | `appBlocksProcedureUsage` relation sync, rebuild, indirect lookup and rename rewrite |
| `plugins/Code/src/Procedures/CSharp/CSharpProcedureExecutor.cs` | C# procedure discovery and execution |
| `plugins/Code/src/Procedures/Database/*.cs` | `DatabaseProcedureExecutor`, `ISqlProcedureDialect` and SQL Server, PostgreSQL and Oracle dialects |
| `plugins/Code/src/ProceduresController.cs` | Backoffice management API for procedures |
| `plugins/Code/src/wwwroot/App_Plugins/AppBlocks/procedures.js` | Four-block procedure editor, import dialog, Test and Used by panels |

Follow `docs/developing.md#common-changes` for definitions, settings and endpoints, and check both the rendered block and the backoffice where presentation changes.

## Decisions

Aleena recorded the following twenty decisions on 15 December 2026. For decision 9, 5.9.0 is the transitive minimum requested by the Umbraco package. The published host may resolve a later version.

| # | Question | Decision |
| --- | --- | --- |
| 1 | SQLite has no stored procedures. What happens there? | Offer only C# on SQLite connections (no SQLite stored-procedure emulation). |
| 2 | Should the `appBlocksAdministrator` group also open AppBlocks' other screens? | Yes, one rule (`ApplicationAccessPolicy.IsBackOfficeAdministrator`) for every AppBlocks screen. |
| 3 | Keep the optional `AppBlocks:Code:ReadOnly` and `AppBlocks:Code:CSharp` switches? | Keep both, off/on by default respectively, as opt-outs for site owners. |
| 4 | Where does the editor sit for an AppBlocks group member without Settings section access? | Keep it under Settings → AppBlocks and document that the group needs the Settings section. |
| 5 | What does the SQL code block hold? | The whole `CREATE` statement, header checked against the name. |
| 6 | Which base path? | Shared with API endpoints, `/api/data` (`AppBlocks:ApiBasePath`). |
| 7 | PostgreSQL procedures that return rows | Starter writes a `FUNCTION ... RETURNS TABLE` for GET / retrieval. |
| 8 | Which connections may hold procedures? | Any listed non-SQLite connection for Database (`AppBlocksDb` by default when not SQLite); any connection from C#. |
| 9 | If AppHost's Umbraco packages do not bring Roslyn, should AppHost reference it? | Yes (verified: `UmbracoAppHost` already gets `Microsoft.CodeAnalysis.CSharp` `5.9.0` transitively via `Umbraco.Cms.DevelopmentMode.Backoffice`; `AppBlocks.Code` compiles against `5.0.0` so `5.9.0` binds cleanly). |
| 10 | File uploads in POST bodies | Not in this version (file parts in `multipart/form-data` are refused with `400`). |
| 11 | Do API endpoint nodes stay? | Yes, as the no-code path for reading a data source. |
| 12 | Must every procedure have a route, or may one used only by data sources have none? | A route is optional; a procedure without one (`route: null`) has no HTTP endpoint and is reached only through data sources. |
| 13 | Interactive Reports over a procedure that cannot be wrapped in a SELECT | Not offered; reports use table-valued/pipelined functions, and in-memory procedures serve forms and lists. Recommend a table-valued function or a database view. |
| 14 | Which procedure errors reach the user? | Only errors raised on purpose in each database's application range (`>= 50000`, `P0001`, `-20000`..`-20999`), and `ProcedureRefusal` in C#, all surfaced as `422`. |
| 15 | May an insert-only data source have no row source? | Yes, when Insert is a procedure; its fields come from the procedure's input parameters and the form offers Create only. |
| 16 | How do detail rows reach a detail procedure? | One call per changed row, inside the master's transaction. |
| 17 | How does a database procedure receive a master with nested details over HTTP? | Nested JSON properties bind as raw JSON text to matching text/JSON parameters (or the whole POST body via `ab_body`), parsed with `OPENJSON`, `jsonb`, or `JSON_TABLE` on Oracle 12.2+. |
| 18 | Store relations for indirect use, such as a page whose form reaches a procedure through a data source? | No; **Used by** computes indirect usages live when it opens, so they never go stale when a data source changes. |
| 19 | Renaming a procedure that is in use | Offer to rewrite the referencing documents, saving each and republishing only those (and only the cultures) already published. |
| 20 | Deleting a procedure that is in use | Allowed after typing the procedure's name to confirm; referencing data sources fail closed as unavailable (`503`). |

Additional decisions recorded on 15 December 2026:

- Roslyn present in any way (`>= 5.0.0`), transitive through Umbraco included, turns C# on; the authoring boundary is Roslyn present (for C#), backoffice access, and membership in Administrators, `appBlocksAdministrator`, or `AppBlocks:AdministratorGroups`.
- Each routed procedure says who may call it, in one of three classes (anonymous, any signed-in member, or a member of one or more named groups), and AppBlocks passes the caller's member groups as an RFC 4180 CSV value to any procedure that declares `ab_member_groups` / `abMemberGroups`.
- Each procedure made, where it lives and any API path wanted for it are recorded in `App_Data/AppBlocks/procedures.json`, beside `connections.json`, rather than in a database table or in the C# folder.
- The end goal is retrieval and submission against procedures as well as tables, master and detail across both, and Umbraco relations recording where AppBlocks content uses procedures directly.
