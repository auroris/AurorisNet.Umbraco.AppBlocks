# AppBlocks Code plugin redesign: unified procedures

## Summary

The Code plugin becomes a procedures plugin. Every piece of server code, whether a database stored procedure or a C# class, is one **procedure** with four parts entered in this order: a name, an API route and method, a location, and the code. Database procedures work on every site that installs the plugin. C# procedures appear whenever the Roslyn compiler is present in the site, from any package, Umbraco's included: `Microsoft.CodeAnalysis.CSharp`.

This is an implementation spec for AppBlocks at commit `81889d7` (Umbraco 18, .NET 10). The implementer should read `AGENTS.md`, `docs/developing.md` and `docs/api-endpoints.md` before starting.

## End goal

Today an AppBlocks page retrieves and submits only against tables, or a SELECT row source, through a data source. The end goal is that a page can also retrieve data from a procedure and submit data to one, whether the procedure lives in the database or in C#, as easily as it does with a table today, and that master and detail pages work across both.

This spec reaches that goal in three parts, and all are in scope:

- **Procedures as HTTP routes.** Every procedure answers at a route of its own (Editor layout through Endpoint dispatch). Pages call these with `data-api.js` or any client.
- **Procedures behind data sources.** A data source can read its rows from a procedure and send its inserts, updates and deletes to procedures. Forms, Interactive Reports, lists of values and API endpoint nodes already bind to data sources, so they use procedures without changes of their own.
- **Master and detail.** A master record from one source drives a detail set from another, with the master's key passed to the detail as a filter or a procedure input, and a master with its detail changes saves in one transaction. Tables and procedures mix freely on either side.

A procedure is written once and can serve every part: the same entry in `procedures.json` can have a route, be named by a data source, or both.

Goals:

- One definition model, one editor and one HTTP dispatcher for database and C# procedures.
- Every procedure is callable at a route its author chooses, by GET or by POST.
- One AppBlocks settings file, `procedures.json`, records every procedure made, where it lives and the API path wanted for it.
- Database procedures are created, changed and dropped from the backoffice on SQL Server, PostgreSQL and Oracle, with SQLite emulated because it has no procedures.
- C# runs wherever Roslyn is present, without today's Development-only gate.
- The four existing compiled extension points (form classes, backing classes, data source policies, bind variable providers) keep working unchanged.
- A data source can retrieve rows from a procedure and submit inserts, updates and deletes to procedures, so forms, reports, lists and master and detail pages work with procedures the way they work with tables.
- Umbraco's relations table records where AppBlocks content uses each procedure, so authors see usages before they rename or delete one.

Out of scope: a debugger, version history beyond source control, transactions that span two databases, and file uploads in POST bodies.

## Current state

Today C# is the only server code the plugin manages, it has no HTTP route of its own, and the API endpoints that do have routes are GET-only reads of SQL data sources.

| Area | Where | What it does now |
| --- | --- | --- |
| Package | `plugins/Code/src/AppBlocks.Code.csproj` | `AurorisNet.Umbraco.AppBlocks.Code` references `Microsoft.CodeAnalysis.CSharp` 5.12.0, so every site with the plugin carries Roslyn. AppHost's `src/UmbracoAppHost/UmbracoAppHost.csproj` references the plugin, so every AppHost site does too. |
| Folder | `CodeFolder.cs` | `AppBlocks/Code` under the content root (`AppBlocks:CodeDirectory` plus the `AppBlocksCodeDirectory` MSBuild property). Limits: 512 KB a file, 500 files, 8 levels, 100-character names. |
| Compiler | `CodeCompilation.cs`, `RoslynCompiler.cs` | A hosted service compiles the whole folder into one collectible `AssemblyLoadContext`, on startup, on save and on file-watcher changes after 400 ms. The last good generation keeps serving. Runs only in Development or with `AppBlocks:EnableRuntimeCompilation`. |
| Extension points | `CodeExtensionPoints.All`, `CompiledTypes.cs` | `IFormResource`, `IDataSourceHandler`, `IDataSourcePolicy`, `IBindVariableProvider`, reached by core registries through `ICompiledTypes` in Abstractions. |
| Management API | `CodeController.cs` | `appblocks/code` under Umbraco's management API. Administrators group plus Settings section. Every write audited as `AppBlocks C#`. The New file wizard writes form and backing classes. |
| Editor | `wwwroot/App_Plugins/AppBlocks/code.js` | A Lit workspace with a file tree and `umb-code-editor` (Monaco). |
| API endpoints | `src/AppBlocks/Api` | Published content nodes. `ApiRouteTemplate` parses literals and `:name` segments (8 at most) and orders matches by `Precedence`. Base path `/api/data`. GET only, 405 otherwise. Answers `{ items }` or one object; errors are `{ status, title }`. |
| Databases | `Connections/DatabaseKinds.cs` | SQLite, SQL Server, PostgreSQL, Oracle 11.2 and Oracle 12+. The PostgreSQL and Oracle drivers are optional packages recognised by type name. Default connection `AppBlocksDb`. |

Two facts shape the design. First, routing lives in AppBlocks core while the Code plugin is optional, so the plugin must contribute routes to core through an interface rather than core depending on the plugin. Second, removing Roslyn from the plugin's package dependencies affects only sites with no other source of Roslyn, so migration needs a warning for those sites.

## Definition model

A procedure is one record with a name, a route, a location and a body; its parameters are read from the code, never typed in twice.

```csharp
namespace AurorisNet.AppBlocks.Procedures;

public enum ProcedureLocation { Database, CSharp }
public enum ProcedureMethod { Get, Post }
public enum ProcedureResponse { Auto, Collection, Single, None }
public enum ProcedureCallers { Anonymous, SignedIn, MemberGroups }
public enum ParameterSource { Path, Query, Body, Context }

public sealed record ProcedureDefinition
{
    public required string Name { get; init; }             // OrderTotals: the file, class or database object name
    public required ProcedureMethod Method { get; init; }
    public required string Route { get; init; }            // orders/:customerId/totals, parsed by ApiRouteTemplate
    public ProcedureResponse Response { get; init; } = ProcedureResponse.Auto;
    public int MaximumRows { get; init; } = 1000;
    public ProcedureCallers Callers { get; init; } = ProcedureCallers.SignedIn;
    public IReadOnlyList<string> MemberGroups { get; init; } = [];  // MemberGroups only; at least one to save
    public bool AllowAnonymousPost { get; init; }          // Anonymous and Post only
    public required ProcedureLocation Location { get; init; }
    public string? Connection { get; init; }              // Database only; null means AppBlocksDb
    public string? Schema { get; init; }                  // Database only; null means the account's default schema
}

/// <summary>A parameter as read from the deployed procedure or the compiled method, and where a request supplies it.</summary>
public sealed record ProcedureParameter(string Name, ParameterSource Source, string Kind, bool Required, bool IsOutput);
```

### Storage: procedures.json

Every procedure has one entry in `procedures.json`, an AppBlocks settings file that records what was made and the API path wanted for it. The file is the registry: the catalogue, the editor tree, the route source and the drift check all start from it. The code lives where the procedure runs: a C# procedure's class in a `.cs` file in the C# folder, and a database procedure's object in its database.

The file is `App_Data/AppBlocks/procedures.json` under `AppBlocks:DataRoot`, or under the content root when that is not set, beside `connections.json`, `site.json`, `anti-spam.json` and `documents.json`. It is read and written through `SettingsFile<T>` in AppBlocks.Abstractions, as those files are: a write goes to a temporary file that then replaces the old one, and a hand edit is picked up on the next read without a restart. With no file there are no procedures, and the first save creates it. The existing `AppBlocksDataFolder` health probe already reports a folder the site cannot write.

The file holds one list, kept in name order so diffs stay small:

```json
{
  "procedures": [
    {
      "name": "OrderTotals",
      "location": "Database",
      "connection": null,
      "schema": "dbo",
      "objectName": "OrderTotals",
      "objectKind": "PROCEDURE",
      "dialect": "sqlserver",
      "codePath": null,
      "method": "GET",
      "route": "orders/:customerId/totals",
      "response": "Collection",
      "maxRows": 500,
      "callers": "MemberGroups",
      "memberGroups": ["Customers", "Staff"],
      "allowAnonymousPost": false,
      "parameters": [
        { "name": "customerId", "source": "Path", "kind": "int", "required": true, "isOutput": false },
        { "name": "status", "source": "Query", "kind": "nvarchar(20)", "required": false, "isOutput": false },
        { "name": "ab_member_groups", "source": "Context", "kind": "nvarchar(4000)", "required": false, "isOutput": false }
      ],
      "deployedSource": "CREATE OR ALTER PROCEDURE dbo.OrderTotals\n    @customerId int,\n    ...",
      "sourceSha256": "...",
      "createdBy": "...",
      "createdAt": "2026-12-15T15:00:00Z",
      "updatedBy": "...",
      "updatedAt": "2026-12-15T15:00:00Z"
    }
  ]
}
```

- **Name.** Unique among entries ignoring case; it is the class name, the file stem and the object name.
- **Database only.** `connection` (null means `AppBlocksDb`), `schema` (null means the account's default), `objectName` as created (upper case on Oracle), `objectKind` (PROCEDURE, FUNCTION, or EMULATED on SQLite) and `dialect`, read on deploy.
- **C# only.** `codePath`, relative to the C# folder: `Procedures/OrderTotals.cs`.
- **Kept for checks.** `parameters` is a cache refreshed from the code and never typed in. `deployedSource` is the exact statement last deployed, and `sourceSha256` hashes it, or the `.cs` file at its last compile.
- **Not in the file.** Each entry's state (Ready, NotDeployed, Invalid, Drifted or Missing) and the time of its last check are held in memory by `ProcedureCatalog`, so routine checks never rewrite the file.

How an entry relates to everything around it:

- **Database procedures.** The entry and the database object together make the procedure. The code block shows `deployedSource`, and Save deploys it, so there are no `.sql` files. The object is what runs.
- **C# procedures.** The entry and the `.cs` file at `codePath` together make the procedure. The compiler still compiles every `.cs` file in the folder, `Procedures/` included, so procedure classes can share helper classes. `CodeFolder` needs no new extensions.
- **SQLite.** SQLite has no stored procedures, so the emulated object is a row in `APP_SQLITE_ROUTINE` inside the target SQLite database (see the database section). The entry describes that row as it describes any other object, with `objectKind` EMULATED.
- **API endpoint registration.** Published API endpoint nodes stay in Umbraco content and are never written to this file. `ProcedureCatalog` reads `procedures.json` and is the plugin's `IApiRouteSource`; `ApiEndpointValidator` checks route overlap across both sources. `method` and `route` are the one record of the API path wanted for each procedure.

A hand edit is checked as a save would be. An entry that fails the check is reported in the editor and the health check and does not answer, while the others serve. A file that is not valid JSON leaves the last good list serving and raises a health problem naming the line, so one typo never takes every procedure offline. A hand edit deploys nothing: an entry whose `deployedSource` no longer matches its object shows as Changed in the database.

Drift is any difference between an entry and what it describes. AppBlocks checks on startup, whenever the file changes, after every save, when the editor opens a procedure, and from the health check:

| Found | Shown as | Choices |
| --- | --- | --- |
| The database object's text differs from `deployedSource` | Changed in the database | Import (store the database text in the entry and read the parameters again) or Overwrite (deploy `deployedSource` again) |
| The database object is gone | Missing from the database | Deploy again, or Remove the entry |
| The `.cs` file's hash differs from `sourceSha256` | Not drift: files are the code for C#, and source control changes them | After the next compile the entry's `parameters` and `sourceSha256` refresh, and the audit log records a change made outside the editor |
| The `.cs` file is gone | Missing file | Restore it from source control, or Remove the entry |
| A procedure or function on a connection with no entry | Listed under Import from database | Import creates the entry |
| A class in `Procedures/` whose name matches no entry | Listed under Classes | Register as procedure creates the entry |

A procedure Changed in the database keeps answering, because the database object is what runs. A Missing procedure answers 503.

Moving procedures to another site means copying `procedures.json` with the `.cs` files, so there is no separate Export and Import. On the new site, **Deploy all** on the procedures screen creates every database object that is missing or differs from its entry. The file stays in `App_Data/AppBlocks` as one more AppBlocks configuration file, so a site that keeps `App_Data` out of source control copies it as it copies `connections.json`.

AppBlocks does not support load-balanced sites, and this file follows the same rule as `connections.json`: each server keeps its own `App_Data`, so a procedure saved on one server is not in the others' files. Add procedures to the files that `AppBlocksServers.Warning` names. Database objects are shared, so a save on one server changes the object for every server, and the others show it as Changed in the database.

### Name rules

- `^[A-Za-z][A-Za-z0-9_]*$`, not a C# keyword, unique among procedures ignoring case.
- Length: 63 characters (PostgreSQL's limit), or 30 on Oracle before 12.2, which includes Oracle 11.2 mode and 12.1. Read the server version on deploy, as the wizard already does for Oracle. The editor states the limit for the chosen connection.
- The name is the C# class name, the file stem, and the database object name. SQL Server and PostgreSQL quote it as written; Oracle creates it unquoted, so it is stored in upper case and called without quotes.
- A rename updates the entry, moves the C# file, rewrites the name in the SQL header or class declaration, creates the new database object and drops the old one. If the create fails, nothing is dropped and the entry and file are put back.

### Parameters

Parameters come from the code. For a database procedure they are read from the catalogue after each deploy. For a C# procedure they are read from the compiled method by reflection. The editor shows them read-only, with the source each one binds from. The entry's `parameters` list is a cache refreshed from the code and never typed in, so the code and the definition cannot disagree.

## Editor layout

The procedure editor is one form with four blocks in Aleena's order: name, API, location, code. Each block shows what it will produce before anything is saved.

1. **Name.** One text field. Under it, a live line naming the result: `File: Procedures/OrderTotals.cs`, or `Database object: dbo.OrderTotals on AppBlocksDb`. Validation messages appear as the name is typed.
2. **API.** Method (GET or POST), then Route with the base path shown in front of it (`/api/data/` + `orders/:customerId/totals`). Under the route, a read-only parameter table filled after the code is saved: name, source (path, query, body, caller), kind, required. Then Response (Auto, Collection, Single, None) and Maximum rows (Collection only). Then **Allowed callers**, one of three: Anonymous, Signed-in member (any member account), or Member of a group, which shows a picker of the site's member groups and needs at least one to save. Signed-in member is the starting choice. **Allow anonymous calls** appears only for Anonymous with POST.
3. **Location.** Database or C#. Database reveals Connection (default `AppBlocksDb`) and Schema (blank means the account's default). C# is disabled when Roslyn is not present, with the line "Add the Microsoft.CodeAnalysis.CSharp package to the site to write C# procedures."
4. **Code.** `umb-code-editor` in `csharp` or `sql` mode. A new procedure starts from a template built from the name, method and route parameters, so the first save already compiles or deploys. Changing location on a procedure with code asks before replacing the code with the other template.

Actions along the bottom: **Save** (writes the entry in `procedures.json` and, for C#, the file, then compiles or deploys), **Test**, and **Delete**. **Test** calls the procedure through the real dispatcher as the signed-in administrator, with a field for each parameter, and shows the status and JSON, as the API endpoint Test does today. Compiler messages and database errors are listed under the code and marked in the editor, as the C# section does now. **Deploy all** sits above the tree and deploys every database entry whose object is missing or differs.

The tree on the left lists **Procedures** first, grouped by location, then **Classes**: every other `.cs` file in the folder, edited as today. **New** offers a procedure, a blank class, or the existing wizard. **Import from database** lists procedures and functions on a chosen connection that have no entry in `procedures.json` yet.

## API path and shape

Procedures answer below the same base path as API endpoints, `/api/data` unless `AppBlocks:ApiBasePath` says otherwise, and every argument binds by name from the path, the query string or the body.

### Routes

- The route uses `ApiRouteTemplate` unchanged: literals and `:name` segments, eight segments by default, no query string.
- Routes are unique per method. A GET procedure and a POST procedure may share `orders/:id`; two GETs may not. Overlap is checked across procedures and published API endpoints, which count as GET.
- Matching uses `ApiRouteTemplate.Precedence` across both kinds. A path that matches a route but not its method answers 405 with `Allow` listing the methods that do exist there.

### Binding with GET

Each parameter binds by name, ignoring case:

1. A route segment `:name` with the same name binds from the path. A route segment that matches no parameter is a save error.
2. Every other parameter binds from the query string. Query names that match no parameter are ignored, as they are for endpoints today.
3. Context parameters bind from the caller, never from the request (see the C# section).
4. A parameter named `ab_member_groups` receives the caller's member groups as one CSV string, and only when the procedure declares it. The name is matched case-insensitively with underscores ignored, so `@ab_member_groups`, `AB_MEMBER_GROUPS` and a C# `abMemberGroups` all match. It is a Context parameter: a request value with that name is ignored. The value is every member group the caller belongs to, names sorted ordinally and joined with commas, with a name that holds a comma or a double quote quoted as RFC 4180 does. An anonymous caller gets an empty string, which Oracle reads as NULL. The starter templates declare it as a string of 4000 characters (`nvarchar(4000)`, `text`, `VARCHAR2(4000)`).

This is the auto-detection: the author never marks a parameter as path or query; the route decides.

### Binding with POST

Path segments bind first, as with GET. Every other parameter binds from the body:

| Content type | How fields are read |
| --- | --- |
| `application/json` | One object; property names match parameters ignoring case. Nested objects bind only to a C# parameter of a matching type. |
| `application/x-www-form-urlencoded` | Form fields by name. |
| `multipart/form-data` | Form fields by name. A file part is refused with 400 in this version. |

Any other content type is 415. A body over `AppBlocks:Procedures:MaxBodyBytes` (default 1 MB) is 413. The query string is not read on POST, so a value has one place to come from.

### Conversion and errors

Text values convert to the parameter's type with invariant culture, using the existing `FieldValues` rules for dates and times. JSON values convert from their JSON type. A value that does not convert, or a required parameter with no value, answers 400 with every problem at once:

```json
{ "status": 400, "title": "Bad Request", "errors": { "customerId": ["Enter a whole number."] } }
```

A parameter is optional when the database declares a default, or the C# parameter has a default value or a nullable type.

### Responses

The envelope matches API endpoints, so `data-api.js` reads both the same way:

| Response | Body |
| --- | --- |
| Collection | `{ "items": [ ... ] }`, up to Maximum rows; more is 422 as for endpoints. |
| Single | The first row as one object; 404 when there is none. |
| None | 204 with no body. |
| Auto | C#: from the return type. Database: Collection for GET, None for POST with no result set, Single for POST with one. |

Database rows use the endpoint conversion in `ApiEndpointRunner.Item`, so column `ORDER_DATE` becomes `orderDate`. When a database procedure returns no result set but has output parameters, the output parameters form one row. C# results serialise with `System.Text.Json` web defaults (camelCase). Every answer is `application/json; charset=utf-8` with `Cache-Control: no-store`.

## Database procedures by engine

SQL Server and Oracle have true stored procedures that return rows, PostgreSQL returns rows from functions rather than procedures, and SQLite has no stored procedures at all, so AppBlocks emulates them there.

| Engine | Object AppBlocks creates | Parameters | How rows come back | Deploy statement | Parameters read from |
| --- | --- | --- | --- | --- | --- |
| SQL Server | `PROCEDURE` | `@name type [= default] [OUTPUT]` | Result sets from `SELECT`; AppBlocks reads the first | `CREATE OR ALTER PROCEDURE` (SQL Server 2016 SP1 and later) | `sys.parameters` joined to `sys.procedures` |
| PostgreSQL | `FUNCTION ... RETURNS TABLE` or `SETOF`, or `PROCEDURE` for work with no rows | `name type [DEFAULT ...]`, `OUT`/`INOUT` | Function rows through `SELECT * FROM schema.name(...)`; a procedure through `CALL`, rows only from `INOUT` columns | `CREATE OR REPLACE FUNCTION` / `PROCEDURE` | `pg_proc` with `proargnames`, `proargmodes`, `pronargdefaults` |
| Oracle 12+ | `PROCEDURE` | \`name \[IN | OUT | IN OUT\] type \[DEFAULT ...\]\` | Implicit results from `DBMS_SQL.RETURN_RESULT`, or a `SYS_REFCURSOR` `OUT` parameter |
| Oracle 11.2 | `PROCEDURE` | As Oracle 12+ | Only a `SYS_REFCURSOR` `OUT` parameter; no implicit results | `CREATE OR REPLACE PROCEDURE` | `ALL_ARGUMENTS` |
| SQLite | A row in `APP_SQLITE_ROUTINE` inside the target database | Declared in the statement header | The last statement that returns rows | Upsert of that row | The stored header |

These engine facts come from each engine's documentation as I know it, not from pages opened for this document. Confirm each against the oldest version AppBlocks supports while building the dialect classes.

### What the code block holds

The code block holds the whole definition statement, as a DBA would write it, so existing procedures can be pasted in. The starter for SQL Server:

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

On save, AppBlocks reads the header with a per-dialect pattern (`CREATE [OR ALTER | OR REPLACE] PROCEDURE | FUNCTION [schema.]name`). The header must name this procedure; a mismatch is a save error with a **Use this name** action. Plain `CREATE` is rewritten to the dialect's create-or-replace form, so saving twice works. Only one statement is allowed; anything after the procedure's end is refused.

SQLite uses the same header shape, which AppBlocks parses itself:

```sql
CREATE PROCEDURE OrderTotals(customerId INTEGER, status TEXT = NULL) AS
SELECT ORDER_ID, TOTAL FROM ORDERS
WHERE CUSTOMER_ID = :customerId AND (:status IS NULL OR STATUS = :status);
```

The body runs as one command inside one transaction, with `:name` placeholders bound as `SqliteParameter`s. `APP_SQLITE_ROUTINE` has the columns `NAME` (primary key), `PARAMETERS` (JSON), `BODY`, `SHA256` and `DEPLOYED_AT`, and is created with `CREATE TABLE IF NOT EXISTS` on the first deploy to a connection. It is the emulated object itself, not the registry: `procedures.json` records the procedure and its API path, and this table holds the routine that runs. Its script goes in `Migrations/1.0.0-Current/AppBlocks.Code/Tables/sqlite`, mirrored in `1.0.0-Base`, as `AGENTS.md` requires before 1.0.0.

### Deploying

1. Validate the name, header and route.
2. Run the statement on the procedure's connection. SQL Server and PostgreSQL run it in a transaction with the catalogue read that follows; Oracle commits DDL on its own.
3. On Oracle, read `ALL_ERRORS` for the object. `CREATE OR REPLACE` succeeds even when the body does not compile and leaves the object `INVALID`; report each error as a diagnostic at its line, and mark the procedure as not callable.
4. Read the parameters back from the catalogue and cache them in the procedure catalogue.
5. Write the procedure's entry in `procedures.json`: `deployedSource`, `sourceSha256`, `parameters` and `dialect`. A new procedure's entry is created here. If the deploy fails, a new entry is still saved and shows as NotDeployed, and an existing entry keeps its last good source.
6. Write an audit entry.

Delete runs `DROP PROCEDURE` or `DROP FUNCTION` with the parameter signature PostgreSQL needs, then removes the entry.

### Drift and import

After each deploy, and when the editor opens a procedure, AppBlocks reads the deployed text back (`OBJECT_DEFINITION` on SQL Server, `pg_get_functiondef` on PostgreSQL, `ALL_SOURCE` on Oracle, the `APP_SQLITE_ROUTINE` row on SQLite) and compares it with the entry's `deployedSource`, ignoring whitespace and the create-or-replace keywords. The outcomes and the **Import** and **Overwrite** choices are in the drift table under Storage. **Import from database** uses the same read to create an entry for an unmanaged procedure, with a GET route of its lower-case name.

### Calling

- SQL Server and Oracle: `CommandType.StoredProcedure`, one `DbParameter` per bound parameter, output parameters added with their direction. Oracle 12+ reads implicit results with the driver's reader; Oracle 11.2 binds `SYS_REFCURSOR` output parameters as the row source.
- PostgreSQL: `SELECT * FROM schema.name(customer_id => @p0, status => @p1)` for a function, using named notation so optional parameters can be left out; `CALL` for a procedure.
- SQLite: the stored body with named parameters.
- Command timeout `AppBlocks:Procedures:CommandTimeoutSeconds`, default 30. Values never go into SQL text.

### Database permissions

`docs/database-setup.md` gains the grants: SQL Server `CREATE PROCEDURE` and `ALTER` on the schema; PostgreSQL `CREATE` on the schema, with the account owning what it creates; Oracle `CREATE PROCEDURE`. Without them, Save reports the database's refusal and changes nothing.

## C# procedures and Roslyn detection

C# services turn on when the Roslyn compiler is present in the site in any way and its assembly loads; the Code plugin stops shipping Roslyn itself.

### Package change

```xml
<PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="5.12.0" PrivateAssets="all" ExcludeAssets="runtime" />
```

The plugin still compiles against Roslyn, but the package no longer lists it as a dependency and copies none of its assemblies. Every type that touches Roslyn stays inside `RoslynCompiler` and a new `RoslynHost`, reached only after detection succeeds, with `[MethodImpl(MethodImplOptions.NoInlining)]` on the entry methods so the JIT never resolves Roslyn on a site without it.

### Detection at startup

`RoslynProbe.Detect()` runs once in `AddCode` and returns a `RoslynAvailability` record (`Available`, `Version`, `Reason`):

1. **Present.** `Assembly.Load("Microsoft.CodeAnalysis.CSharp")` succeeds. How it got there does not matter: a direct reference, the Umbraco package that includes Roslyn, or any other package.
2. **Usable.** The plugin's compile-time reference is pinned to the oldest Roslyn version that Umbraco 18's own packages bring, so any Roslyn a site has works. If an even older assembly loads, report it with the version needed rather than failing at the first compile.
3. **Not switched off.** `AppBlocks:Code:CSharp` is not `false`. This is an opt-out for the site owner; the default is on.

The result appears on the C# section's status bar, in the health check, and in one startup log line naming the Roslyn version found.

Before building, run `dotnet list package --include-transitive` on the demo site to learn which Umbraco package brings Roslyn and at what version. That version sets the plugin's compile-time reference.

### Loosened restrictions

| Today | Proposed |
| --- | --- |
| Compiles only in Development or with `AppBlocks:EnableRuntimeCompilation` | Compiles and is editable in every environment when Roslyn is present. `AppBlocks:Code:ReadOnly` is an optional, off-by-default switch for a site owner who wants a read-only editor. |
| Only Umbraco Administrators may use the section | Administrators, or an AppBlocks group (see Security). |
| Every endpoint also requires Settings section access | Backoffice access is enough. |
| Only four extension points are read from the folder | Procedures are a fifth. The four remain. |
| 512 KB a file, 500 files | 1 MB a file, 2,000 files, both configurable under `AppBlocks:Code`. Path safety rules stay. |
| Roslyn always shipped with the plugin | Roslyn whenever the site has it, from any package. |

The security boundary is three conditions together: Roslyn present, a signed-in backoffice User, and membership in the Administrators group or an AppBlocks group. Nothing else is required.

### Writing a C# procedure

`Procedures/OrderTotals.cs` holds one public, non-abstract class named exactly like the procedure, in any namespace, with exactly one public method named `ExecuteAsync` or `Execute`:

```csharp
namespace SiteCode.Procedures;

public sealed class OrderTotals(IApplicationConnectionFactory connections)
{
    public async Task<IEnumerable<OrderTotal>> ExecuteAsync(int customerId, string? status, ProcedureContext context, CancellationToken ct)
    {
        await using var db = connections.CreateConnection("AppBlocksDb");
        // ...
    }
}

public sealed record OrderTotal(int OrderId, decimal Total);
```

- **Constructor:** services by dependency injection, through `ActivatorUtilities` on the request scope, as `CompiledTypes` does now. One instance per call.
- **Bound by name:** every parameter of a simple type (string, numbers, bool, Guid, dates and times, enums, their nullable forms, arrays of these) or, for POST JSON, a record or class.
- **Bound by type (Context):** `ProcedureContext`, `CancellationToken`, `HttpContext`, `ClaimsPrincipal`, and `DataSourceUser?` (the caller as `IDataSourceUserResolver` resolves them). **Bound by name (Context):** a `string` parameter named `abMemberGroups` gets the same CSV a database procedure gets.
- **Return:** `Task` or `void` answers 204; `IEnumerable<T>` or `IAsyncEnumerable<T>` a Collection; any other type a Single, with `null` as 404; `IResult` passes through untouched, as the escape hatch for files and redirects.

`ProcedureContext` goes in `AppBlocks.Abstractions` under `AurorisNet.AppBlocks.Procedures`, so site code compiled into the project can use it too: `Principal`, `User`, `Method`, `RouteValues`, `Procedure` (the definition), `MemberGroups` (the caller's member groups as a list, empty for an anonymous caller), `MemberGroupsCsv` (the string a database procedure gets), and `Connection(name)` returning an opened `DbConnection` from `IApplicationConnectionFactory`.

### Discovery

The folder still compiles into one generation. After each compilation, `CodeGeneration` maps each C# definition to its class and method, and new diagnostics report what it cannot use:

| Code | Meaning |
| --- | --- |
| AB0201 | No public class with the procedure's name. |
| AB0202 | More than one class with the procedure's name. |
| AB0203 | No public `Execute` or `ExecuteAsync`, or more than one. |
| AB0204 | A route segment names no parameter of the method. |
| AB0205 | A parameter type that cannot bind from a request. |

A procedure with any of these errors answers 503 until fixed, while the rest of the generation serves.

## Endpoint dispatch

AppBlocks core keeps the one route below the base path and asks route sources for matches; the Code plugin registers procedures as a second route source beside published API endpoints.

### Core changes (`src/AppBlocks/Api`)

```csharp
public interface IApiRouteSource
{
    /// <summary>Routes this source answers, loaded for the current request.</summary>
    ValueTask<IReadOnlyList<ApiRoute>> RoutesAsync(CancellationToken ct);
}

public sealed record ApiRoute(string Method, ApiRouteTemplate Template, string Alias, Func<ApiCall, Task<ApiEndpointResult>> Handle);
public sealed record ApiCall(HttpContext Http, ClaimsPrincipal Principal, IReadOnlyDictionary<string, string> RouteValues);
```

- `ApiEndpointCatalog` becomes one `IApiRouteSource` whose routes are all GET.
- `ApiEndpointRoutes.HandleAsync` accepts GET, HEAD and POST, merges every source's routes, orders them with `ApiRouteTemplate.Precedence`, and keeps today's 404 and 405 behaviour, now with `Allow` built from the methods present.
- `ApiEndpointValidator` checks overlap against every source, so publishing an endpoint whose route a GET procedure already has is refused, and saving such a procedure is refused too.

### A call, step by step

1. Match the path and method. No path: 404. Path but not method: 405.
2. Resolve the caller with `ApplicationAccessPolicy.WebsitePrincipalAsync`, as endpoints do.
3. Check **Allowed callers**. Anonymous admits anyone. Signed-in member admits any caller with a member session. Member of a group admits a signed-in member who belongs to at least one of the listed groups. Refused: 401 without a member session, 403 with one.
4. POST only: validate antiforgery for a caller with a cookie session, using the existing token endpoint and `RequestVerificationToken` header. An Anonymous procedure with **Allow anonymous calls** skips this for callers without a session.
5. Apply `AppBlocks:RateLimitPolicy` when set.
6. Bind parameters as the API section describes, including `ab_member_groups` from the caller when declared. Any failure: 400.
7. Ask every `IProcedurePolicy`, registered and compiled. Each must allow. `IProcedurePolicy` lives in Abstractions and receives the definition, the caller and the bound values.
8. Run the procedure through `IProcedureExecutor` for its location: `DatabaseProcedureExecutor` with an `ISqlProcedureDialect` per engine, or `CSharpProcedureExecutor` with the serving generation.
9. Shape the result and write the JSON.

A procedure whose location is unavailable answers 503: C# with Roslyn not detected, a C# procedure with AB0201 to AB0205 errors, an Oracle object left `INVALID`, or an entry whose database object or C# file is missing.

### Catalogue

`ProcedureCatalog` (Code plugin, singleton) reads `procedures.json` through `SettingsFile<T>` on startup and whenever the file changes, whether by a save, rename, delete, import or hand edit, and checks C# entries against the serving generation after each compilation. It holds in memory the definitions, their parameters, their state (ready, not deployed, invalid, drifted, missing), and the last good list for when the file fails to parse. It is the plugin's `IApiRouteSource`. Database parameter lists come from the entry's `parameters` and refresh on deploy; C# parameter lists come from the serving generation.

No transaction wraps a database procedure; it manages its own. The SQLite emulation is the exception and runs inside one.

## Data sources backed by procedures

Pages never bind to a table directly. A form's Form Interface names a data source alias (or a registered C# form class), and Interactive Reports, lists of values and API endpoint nodes read data sources too. So the end goal is met inside the data source: its row source and its write operations may each be a procedure, and every block above keeps working unchanged. Today an editor can already reach a procedure by writing `EXEC` or `CALL` in a custom statement or a backing class; this section makes procedures first-class, with binding, keys, concurrency and errors handled by AppBlocks.

A data source names a procedure by its `procedures.json` name, in a call written with the bind variables data sources already use:

```text
PROCEDURE OrderList(customerId => :PARAM.customer, status => :PARAM.status)
```

Named arguments only. `DataSourceDefinition.Read` recognises the form, checks the name against the `ProcedureCatalog`, and checks each argument name against the entry's `parameters`. A procedure that is missing, not deployed or failing to compile makes the data source unavailable, as an unregistered backing class does today, never unguarded. The data source's fingerprint takes the procedure's `sourceSha256`, so changing a procedure invalidates open forms the way changing a data source does.

### Retrieval

The row source may be a table name, a SELECT, or now a `PROCEDURE` call. How AppBlocks reads it depends on what the object is:

| Object | How AppBlocks reads it | Filters, sorting, paging, key lookup |
| --- | --- | --- |
| SQL Server table-valued function, PostgreSQL function returning `TABLE` or `SETOF`, Oracle pipelined function (11.2 and 12+) | Wrapped as a SELECT: `SELECT * FROM dbo.OrderList(@p0, @p1)`, or `TABLE(OrderList(:p0, :p1))` on Oracle | Pushed down to the database like any SELECT row source. Interactive Reports gets the SQL as it does today. |
| SQL Server procedure, Oracle or PostgreSQL procedure returning a ref cursor, SQLite emulated routine, C# procedure | Executed, with its first result set read into memory, capped at the entry's `maxRows` | Run in memory by AppBlocks. A load by key passes the key to a parameter named like the key column when the procedure declares one, so it can return one row; otherwise AppBlocks filters the full result. |

The starter template for a procedure meant for retrieval writes a table-valued function wherever the database has one, because pushdown keeps large results fast.

Columns come from the database's own description of the result: `sys.dm_exec_describe_first_result_set` on SQL Server, `pg_get_function_result` on PostgreSQL, and the pipelined row type in `ALL_TYPE_ATTRS` on Oracle. A C# procedure's columns are the public properties of its return type. An Oracle or PostgreSQL ref cursor cannot be described without running it, so those data sources must list every column in Mapping, and publishing says so.

Arguments bind only as written in the call; a parameter left out binds null. Three exceptions bind on their own: `ab_member_groups` from the caller; on a load by key, the parameter named like the key column; and on a detail source, the parameter named like the link field's column (Master and detail, below). A row restriction is allowed only on pushed-down kinds, because AppBlocks cannot add a predicate inside a procedure; an in-memory procedure must restrict its own rows, and publishing refuses a row restriction there.

### Submission

Insert, Update and Delete may each be a `PROCEDURE` call in place of the generated statement or a custom statement. For these calls, a parameter left out of the call binds by name from the record: a parameter named like a field alias or its column gets that field's value, a parameter named like a key column gets the key, and `ab_member_groups` gets the caller's groups. Arguments written in the call override that.

- **New key.** An insert procedure returns the new key through an output parameter named like the key column, or as a one-row result holding it. Without either, the form cannot open the saved record, and publishing refuses Return with key for that form.
- **Concurrency.** Checksum mode reads the row through the row source and compares it before calling the update or delete procedure, as it does for tables. Last save wins needs nothing more.
- **Transactions.** The call runs on the data source's connection, inside the transaction the form opens. A C# procedure reaches that transaction through `ProcedureContext.Connection(name)`, which returns the form's open connection and transaction when the name is the data source's connection.
- **Refusals.** An error the procedure raises on purpose reaches the user as the form's error message: SQL Server `THROW` with a number from 50000, PostgreSQL `RAISE EXCEPTION` (SQLSTATE `P0001`), Oracle `RAISE_APPLICATION_ERROR` from -20000 to -20999, SQLite `RAISE(ABORT, ...)`, and a C# `ProcedureRefusal`, which can also name the field it is about. Any other error is logged and shown as the usual save failure.
- **Who may call.** The data source's Access and write groups decide, as they do for tables. When the procedure also has Allowed callers set, both must admit the caller.

A data source whose only operation is Insert, such as a contact or request form, may leave the row source empty when Insert is a procedure. The form then offers Create only.

### Master and detail

AppBlocks already has master and detail infrastructure, and procedures plug into it rather than adding a second one:

- **Detail forms.** A form block with Parent form, Parent page and Link field shows the records of one master. The master's key comes from the page's key parameter. `FormRelationship` loads the master through its own published form, which proves the caller may see it, and then scopes the detail data source to Link field equals master key (`DataSourceScope`). Chains of parent forms work, each level checked.
- **Detail rows saved with the master.** A Tabular form block owned by its form sends its row changes with the master's save. `ITransactionalFormResource.SaveWithDetailsAsync` writes the master, then every `DataSourceDetailBatch`, in one transaction, and rolls all of it back if any part refuses. A detail source must share the master's connection.
- **Interactive Reports.** A report's Open and Create links lead to master and detail forms and carry the keys they need (`ReportFormTarget`).

What procedures add to it:

- **The master key as a procedure input.** On a pushed-down detail source, the scope stays a WHERE clause on the link field. On an in-memory detail source, AppBlocks passes the master key to the parameter named like the link field's column when the procedure declares one, and otherwise filters the result. Detail writes bind the link field like any other field, so a detail insert procedure receives the master key with nothing written in the call.
- **Any mix.** A master may be a table and its detail a procedure, or the reverse, or both procedures, or a C# procedure on either side.
- **A new master with new details.** On a create, the master's new key comes back from its insert, whether a generated statement or a procedure's output parameter or result row, and fills the link field of every detail row before their procedures run, as the generated path does today.
- **One transaction.** A procedure-backed source is a `SqlDataSource`, so it joins the master's transaction when it uses the same connection, and a C# procedure joins through `ProcedureContext.Connection(name)`. A detail on another connection is refused at publish, as today, because transactions across two databases are out of scope.
- **One call per row.** Each changed detail row calls the detail source's insert, update or delete procedure once, in the batch's order. Open question 16 offers one call for the whole batch instead.
- **Master and detail over HTTP.** For the route half, a GET procedure can return a master with nested detail rows: a C# return type with a list property, or a database procedure's second result set nested under the first row by link field. A POST procedure can receive the same shape: C# binds a record with a list property, and a database procedure takes the body as one JSON text parameter. Open question 17 covers the database side.

### What does not change

Forms, detail forms, Tabular blocks, Interactive Reports, lists of values, API endpoint nodes, backing classes, `IDataSourcePolicy` and bind variable providers all see a data source as they do today. Interactive Reports can use only the pushed-down kinds, because it needs SQL it can wrap; publishing a report over an in-memory procedure source names that limit.

## Usage tracking with Umbraco relations

AppBlocks records in Umbraco's relations table every place a procedure is used directly by AppBlocks content, so authors can see where a procedure is used before they change, rename or delete it. Unlike `procedures.json`, relations live in the Umbraco database, so every server sees the same usages.

**What AppBlocks does today.** AppBlocks does not create relations of its own. It registers `DocumentReferenceTracking`, an `IDataValueReferenceFactory`, so Umbraco's built-in reference tracking records when a block's document picker or a report's source points at a data source node. Blocks are identified by their `ContentKey`, a Guid, which form relationships already store (`parentForm`). Procedures are not Umbraco entities: they have no node and no UDI, so the built-in tracking cannot point at them, and a custom relation type is needed.

### The relation type

A package migration step creates one relation type, as AppBlocks' other migration steps create their tables:

| Setting | Value |
| --- | --- |
| Alias | `appBlocksProcedureUsage` |
| Name | AppBlocks procedure usage |
| Parent object type | Document |
| Child object type | Document |
| Bidirectional | No |
| Dependency | Yes, so Umbraco's own delete protection for referenced items counts it |

`umbracoRelation` requires both ends to be Umbraco nodes, and a procedure has none. So each relation's parent and child are both the document that holds the usage, and the relation's comment names the procedure and how it is used, as compact JSON:

```json
{ "procedure": "OrderList", "usage": "Retrieval", "block": null, "property": "source" }
```

- **procedure:** the `procedures.json` name.
- **usage:** `Retrieval` (a row source), `Insert`, `Update` or `Delete` (submission), or `Route` (a block that calls the procedure's route directly, such as a future procedure picker).
- **block:** the block's `ContentKey` when the usage sits inside a block grid, or null for a property of the document itself, such as a data source node's row source.
- **property:** the property alias that holds the reference.

One relation per document, procedure, usage and block. The comment stays well under the column's 1000 characters.

### Master and detail usage

A form block reaches a procedure through its data source, not directly, so no relation is stored on the page. The procedure's **Used by** panel works it out when it opens: it takes the data source documents from the relations above, then the pages that use those data sources from Umbraco's existing reference tracking, and marks each form block as master, detail form (it has a Parent form) or detail rows (a Tabular block owned by its form). Open question 18 covers storing these indirect usages as relations too.

### When relations change

- **Document saved.** A `ContentSavedNotification` handler scans the saved document's AppBlocks properties, including nested block grid content, for `PROCEDURE` calls and procedure pickers, works out the set of usages, and adds and removes `appBlocksProcedureUsage` relations for that document to match. Drafts count, so a rename warning includes unpublished work.
- **Document deleted.** Umbraco removes a deleted node's relations itself. A document in the recycle bin keeps its relations and shows as "in the recycle bin".
- **Procedure renamed.** The rename dialog lists the usages. Open question 19 decides whether AppBlocks offers to rewrite the referencing documents or refuses until they are changed by hand. Either way, relations follow the next save of each document.
- **Procedure deleted.** The delete dialog lists the usages first. Open question 20 decides whether a procedure in use can be deleted. A data source whose procedure is gone becomes unavailable, never unguarded.
- **Rebuild.** A **Rebuild usages** action on the procedures screen, and the first startup after the migration, scan all content and rewrite every relation of this type, for sites upgrading and for `procedures.json` edited by hand.

### Where authors see it

- The procedure editor gains a **Used by** panel: each document with a link to it in the backoffice, the usage, the block, and the indirect master and detail usages described above.
- Rename and Delete show the same list before they act.
- The procedures tree marks a procedure that nothing uses.
- `CodeHealth` warns about a relation that names a procedure missing from `procedures.json`.

## Security, validation and errors

Writing a procedure in either location is equivalent to having the server: C# runs with the site's full rights, and database procedures run with the connection account's rights, so authoring sits behind one boundary while calling is governed per procedure.

### Authoring

- Authoring needs exactly three things: Roslyn present (for C# only), an active backoffice User, and membership in Umbraco's Administrators group or an AppBlocks group. Database procedures need the last two.
- An AppBlocks group is a User Group with the alias `appBlocksAdministrator` when the site creates one, as Interactive Reports does with `interactiveReportsAdministrator`, or any group named in the existing `AppBlocks:AdministratorGroups`. Extend `ApplicationAccessPolicy.IsBackOfficeAdministrator` with the new alias and use it in `CodeController` and `ProceduresController`, so every AppBlocks screen shares one rule.
- The management API no longer checks Settings section access. The C# menu item still sits under Settings → AppBlocks; open question 4 covers members without Settings access.
- Every save, rename, delete, deploy, import and overwrite goes to Umbraco's audit log as entity type `AppBlocks procedure`, naming the procedure, location and connection.
- `AppBlocks:Code:ReadOnly` is optional and off by default; when set, every write answers 409.
- No sandbox exists for C#. The docs say so plainly, as the plugin README does now.

### Calling

- Allowed callers starts at Signed-in member, as data sources start at Not public. Anonymous means public to the internet, as Public does for endpoints. Backoffice User groups are not offered. A database procedure cannot see Umbraco members, so AppBlocks enforces Allowed callers before dispatch, and `ab_member_groups` is for the procedure's own finer checks, never a replacement for that gate.
- POST from a cookie session always needs the antiforgery token.
- Database values are always parameters; names are validated and quoted through the dialect, never concatenated from a request.
- Bodies are capped by `MaxBodyBytes`; only the three content types are read.
- Parameter values are never logged above Debug, since they may be personal data. Errors log the procedure name, route and exception.

### Save-time validation

Name rules, route syntax, route overlap per method across procedures and endpoints, every route segment matching a parameter, location available (Roslyn for C#, a known connection and dialect for database), the SQL header naming this procedure, a single statement, and Oracle compile errors. Every failure is reported at once, with a line number where there is one.

### Status codes

| Status | When |
| --- | --- |
| 200 | Collection or Single with a row |
| 204 | Response None |
| 400 | A parameter missing or not convertible, or a file part in multipart |
| 401 / 403 | Access or a policy refused: without an account / with one |
| 404 | No route, or Single with no row |
| 405 | Route exists for other methods; `Allow` lists them |
| 413 | Body over the limit |
| 415 | POST with another content type |
| 422 | Collection over Maximum rows |
| 500 | The procedure threw or the database failed; details only in the log, and in **Test** for administrators |
| 503 | The procedure's location is unavailable |

Error bodies keep the endpoint form `{ status, title }`, plus `errors` for 400. No SQL, column names, stack traces or connection details reach the caller.

### Health

`CodeHealthContributor` adds: `.cs` files in the folder while Roslyn is not present; procedures not deployed, invalid, drifted, or missing their object or file; a `procedures.json` that does not parse, or entries that fail validation; C# procedures with AB0201 to AB0205.

## Migration from the current plugin

Existing C# files keep working unchanged, provided Roslyn is present on the site from any package, Umbraco's included. The one breaking change is that the plugin no longer brings Roslyn with it, which matters only for a site with no other source of Roslyn.

- **Existing classes.** Every `.cs` file still compiles into the same generation and still supplies the four extension points. Nothing moves.
- **A folder already named `Procedures`.** Its `.cs` files with no entry in `procedures.json` stay plain classes. Only an entry makes a procedure, and the editor offers Register as procedure for such a class.
- **Roslyn.** A site that has Roslyn from any other package, including the Umbraco package that includes it, keeps compiling with no change. Only a site whose sole source of Roslyn was the plugin stops. For that site, when the folder has `.cs` files and Roslyn is not present, log one warning on startup and raise a health problem: "The C# folder has files, but the site has no Roslyn compiler. Add the Microsoft.CodeAnalysis.CSharp package to the site to compile them." The C# section shows the same text.
- **Access.** Sites gain access for `appBlocksAdministrator` and `AppBlocks:AdministratorGroups` members, and lose the Settings section check. Note both in the CHANGELOG.
- **`AppBlocks:EnableRuntimeCompilation`.** No longer needed. If it is set to `false` explicitly, treat it as `AppBlocks:Code:CSharp = false` and log that the setting is obsolete. Remove it in 1.0.0.
- **Wizard.** The form class and backing class recipes stay. New starters: database procedure per dialect, and C# procedure.
- **Schema.** Only `APP_SQLITE_ROUTINE`, for SQLite targets, goes in `Migrations/1.0.0-Current/AppBlocks.Code/Tables/sqlite`, mirrored in `1.0.0-Base`, per `AGENTS.md`. `procedures.json` needs no migration: a site without it has no procedures yet.
- **Testing package.** Add `ProceduresClient` to `src/AppBlocks.Testing` for calling procedures, and extend the management client, since `AGENTS.md` asks that every changed endpoint has its client updated.
- **Docs.** New `docs/procedures.md`; updates to `docs/api-endpoints.md` (shared routes, POST), `docs/database-setup.md` (grants), `docs/site-integration.md` (settings table, and `procedures.json` beside the other settings files), the plugin README, and `CHANGELOG.md`. The load-balancing warning in `AppBlocksServers` names procedures among the per-server files.
- **Release order.** InteractiveReports needs no change. Release AppBlocks with the Code plugin first. Then check AppHost: if its Umbraco packages already bring Roslyn, AppHost sites keep C# with no change; if not, decide whether `src/UmbracoAppHost` references `Microsoft.CodeAnalysis.CSharp`.
- **Authorship.** Commits and pull requests carry Aleena as the sole author, with no Co-Authored-By or AI attribution lines.

## Testing approach

Unit tests cover binding and validation, SQLite and SQL Server LocalDB cover deploy and calls in CI, and PostgreSQL and Oracle run as explicit live tests, following `docs/developing.md#live-database-tests`.

| Layer | Project | What it proves |
| --- | --- | --- |
| Unit | `plugins/Code/tests` | Name rules per dialect; header parsing and rewriting per dialect; route and parameter mapping (path, query, JSON, form); type conversion and 400 bodies; response shaping from return types; overlap and precedence across procedures and endpoints. |
| Roslyn absent | New `plugins/Code/tests.NoRoslyn` project that references the plugin with Roslyn's runtime assets excluded | The plugin loads; C# reports unavailable; database procedures still deploy and answer; no `FileNotFoundException` for Roslyn anywhere. |
| Roslyn transitive only | A fixture whose host project gets Roslyn only through another package | Detection says available, and C# procedures compile and answer. |
| Compilation | `CodeCompilationTests` | AB0201 to AB0205; a broken procedure answers 503 while others serve; recompiling swaps procedure classes. |
| SQLite | CI | Emulation table creation; deploy, call, drift, import, rename rollback, delete. |
| Registry | SQLite and SQL Server in CI | `procedures.json` written atomically on save, rename, delete and import; a hand edit picked up without a restart; an invalid entry held back while the others serve; a file that does not parse keeps the last good list; each drift case in the Storage table; Deploy all on a copied file. |
| SQL Server | CI on LocalDB | The same list, plus output parameters and multiple result sets. |
| PostgreSQL, Oracle 12+, Oracle 11.2 | Explicit live tests | Function and procedure calls, named notation, implicit results, ref cursors, `ALL_ERRORS` reporting, 30-character names. |
| HTTP | Through the `AppBlocks.Testing` clients | GET path, GET query, POST JSON, POST form, missing antiforgery, 401, 403, 405 with `Allow`, 413, 415, 422. Allowed callers: Anonymous admits a caller with no session; Signed-in member admits any member and refuses no session with 401; Member of a group admits a member in a listed group, refuses a member in no listed group with 403, and cannot be saved with no group picked. `ab_member_groups`: empty for anonymous, sorted CSV for a member, a group name with a comma quoted, a request value with that name ignored. Management endpoints: create, save, deploy, rename, delete, read-only mode refusing with 409, an `appBlocksAdministrator` or `AppBlocks:AdministratorGroups` member admitted without Settings access, any other User refused. |
| Data sources | SQLite and SQL Server in CI, then the live tests | A form loads, creates, updates and deletes through procedures; a new key from an output parameter and from a result row; checksum conflict; a raised refusal shown as the form's error; an Interactive Report over a table-valued function; an in-memory source filtered, sorted and paged; publishing refuses a row restriction on an in-memory source and a missing procedure. |
| Master and detail | SQLite and SQL Server in CI | Table master with procedure details, procedure master with table details, both procedures; a new master's key reaching detail insert procedures; a refused detail row rolling back the master; a detail form scoped through the link-field parameter; a detail on another connection refused at publish; a GET returning nested rows and a POST with a JSON body. |
| Usage tracking | SQLite and SQL Server in CI | Relation type created once; saving a data source adds and removes relations for each usage; nested block usages carry the block key; deleting a document removes its relations; recycle bin keeps them; Rebuild usages matches a fresh scan; Used by lists direct and indirect master and detail usage; rename and delete show the list; the health warning for a missing procedure. |
| Browser | Extend `tests/ui/csharp-editor.browser.test.mjs` | Field order; live name preview; C# disabled without Roslyn; parameter table after save; Test button. |
| Site | `samples/AppBlocks.Demo` | One database and one C# procedure, called from a page with `data-api.js`. |

Use `tests/test-changed.ps1 -List` to pick suites, and the shared dotnet wrapper when builds share outputs, as `AGENTS.md` describes.

## Implementation plan

Build in seven phases, each one releasable on its own branch with its tests passing, starting with the Roslyn decoupling because every later phase depends on detection.

1. **Roslyn decoupling.** Compile-only package reference, `RoslynProbe`, `AppBlocks:Code:CSharp`, the obsolete-setting shim, health and startup warnings, the no-Roslyn test project.
2. **Core routing.** `IApiRouteSource`, `ApiRoute`, GET/HEAD/POST handling with 405 `Allow`, overlap checks across sources, `ApiEndpointCatalog` as a source. No behaviour change for endpoints.
3. **Model and registry.** `ProcedureDefinition`, `procedures.json` through `SettingsFile<T>`, `ProcedureStore`, `ProcedureCatalog`, drift checks, Deploy all, save-time validation.
4. **C# procedures.** Discovery in `CodeGeneration`, AB0201 to AB0205, `ProcedureContext` and `IProcedurePolicy` in Abstractions, parameter binder, `CSharpProcedureExecutor`.
5. **Database procedures.** `ISqlProcedureDialect` with SQL Server and SQLite first, then PostgreSQL, Oracle 12+, Oracle 11.2; deploy, read-back, drift, import, delete.
6. **Management API and editor.** `ProceduresController` beside `CodeController`, the four-block form in a new `procedures.js`, tree changes, Test.
7. **Data sources backed by procedures, and master and detail.** The `PROCEDURE` call form in `DataSourceDefinition.Read` and `DataSourcePlan`; pushed-down reads per dialect; the in-memory reader with key and link-field lookup, filters, sorting and paging; insert, update and delete calls with name binding, new keys, checksum checks and refusals; procedure-backed sources in `SaveWithDetailsAsync` and detail forms; the C# executor joining the form's transaction; nested results and JSON bodies on routes; publish-time checks.
8. **Usage tracking.** The `appBlocksProcedureUsage` relation type migration step, the save handler and scanner, Rebuild usages, the Used by panel with indirect master and detail usage, rename and delete dialogs, the health warning.
9. **Docs and release.** The docs listed under migration, `PublicAPI.Unshipped.txt` entries, CHANGELOG, then the AppHost follow-up.

New files:

| Path | Holds |
| --- | --- |
| `src/AppBlocks/Api/ApiRouteSource.cs` | `IApiRouteSource`, `ApiRoute`, `ApiCall` |
| `src/AppBlocks.Abstractions/Procedures/ProcedureContext.cs` | `ProcedureContext` |
| `src/AppBlocks.Abstractions/Procedures/IProcedurePolicy.cs` | `IProcedurePolicy` |
| `plugins/Code/src/RoslynProbe.cs` | Detection |
| `plugins/Code/src/Procedures/ProcedureDefinition.cs` | The model and enums |
| `plugins/Code/src/Procedures/ProcedureStore.cs` | Reading and writing `procedures.json` entries through `SettingsFile<T>`, and drift checks |
| `plugins/Code/src/Procedures/ProcedureCatalog.cs` | Catalogue and route source |
| `plugins/Code/src/Procedures/ProcedureValidator.cs` | Save-time checks |
| `plugins/Code/src/Procedures/ParameterBinder.cs` | Path, query and body binding |
| `plugins/Code/src/Procedures/ProcedureRunner.cs` | Steps 3 to 9 of a call |
| `plugins/Code/src/Procedures/CSharp/CSharpProcedureExecutor.cs` | C# calls |
| `plugins/Code/src/Procedures/Database/*.cs` | `DatabaseProcedureExecutor`, `ISqlProcedureDialect` and one class per engine |
| `plugins/Code/src/ProceduresController.cs` | Management API |
| `plugins/Code/src/wwwroot/App_Plugins/AppBlocks/procedures.js` | The editor |

Follow `docs/developing.md#common-changes` for definitions, settings and endpoints, and check both the rendered block and the backoffice where presentation changes.

## Open questions for Aleena

Twenty choices are Aleena's to make; the spec above is written to the recommended default for each, so Fable can start without waiting on any of them.

| # | Question | Recommended default | Main alternative |
| --- | --- | --- | --- |
| 1 | SQLite has no stored procedures. What happens there? | Emulate with a stored body in `APP_SQLITE_ROUTINE` inside the target database, described by its `procedures.json` entry like any other object | Offer only C# on SQLite connections |
| 2 | Should the `appBlocksAdministrator` group also open AppBlocks' other screens? | Yes, one rule for every AppBlocks screen | Only the Code and procedures screens |
| 3 | Keep the optional `AppBlocks:Code:ReadOnly` and `AppBlocks:Code:CSharp` switches? | Keep both, off by default, as opt-outs for site owners | Drop them, so presence of Roslyn is the only control |
| 4 | Where does the editor sit for an AppBlocks group member without Settings section access? | Keep it under Settings → AppBlocks and document that the group needs the Settings section | Give AppBlocks a section of its own |
| 5 | What does the SQL code block hold? | The whole `CREATE` statement, header checked against the name | The body only, with AppBlocks writing the header from declared parameters |
| 6 | Which base path? | Shared with API endpoints, `/api/data` | A separate `/api/procedures` |
| 7 | PostgreSQL procedures that return rows | Starter writes a `FUNCTION ... RETURNS TABLE` for GET | Real `PROCEDURE` with a `refcursor` |
| 8 | Which connections may hold procedures? | Any listed connection, `AppBlocksDb` by default | `AppBlocksDb` only |
| 9 | If AppHost's Umbraco packages do not bring Roslyn, should AppHost reference it? | Yes, so AppHost sites keep C# as they have it today | No; each site opts in |
| 10 | File uploads in POST bodies | Not in this version | Bind `IFormFile` parameters for C# |
| 11 | Do API endpoint nodes stay? | Yes, as the no-code path for reading a data source | Fold them into procedures later |
| 12 | Must every procedure have a route, or may one used only by data sources have none? | A route is optional; a procedure without one has no HTTP endpoint and is reached only through data sources | A route is always required |
| 13 | Interactive Reports over a procedure that cannot be wrapped in a SELECT | Not offered; reports use table-valued functions, and in-memory procedures serve forms and lists | Interactive Reports reads rows that AppBlocks has fetched into memory |
| 14 | Which procedure errors reach the user? | Only errors raised on purpose in each database's application range, and ProcedureRefusal in C# | Every error shows only the generic save failure |
| 15 | May an insert-only data source have no row source? | Yes, when Insert is a procedure; the form offers Create only | A row source is always required |
| 16 | How do detail rows reach a detail procedure? | One call per changed row, inside the master's transaction | One call for the whole batch, with every change as JSON, so the procedure can validate the set as a whole |
| 17 | How does a database procedure receive a master with nested details over HTTP? | The POST body as one JSON text parameter, which the procedure parses (OPENJSON, jsonb, JSON\_TABLE on Oracle 12+) | Nested bodies only for C# procedures; database procedures take flat inputs |
| 18 | Store relations for indirect use, such as a page whose form reaches a procedure through a data source? | No; Used by works them out when it opens, so they never go stale when a data source changes | Store them too, refreshed when either the page or the data source is saved |
| 19 | Renaming a procedure that is in use | Offer to rewrite the referencing documents, saving each and republishing only those already published | Refuse the rename until the references are changed by hand |
| 20 | Deleting a procedure that is in use | Refused while any usage remains | Allowed after typing the name to confirm; the data sources that used it become unavailable |

Decided by Aleena on 15 December 2026: Roslyn present in any way, transitive through Umbraco included, turns C# on; the authoring boundary is Roslyn present, backoffice access, and membership in Administrators or an AppBlocks group.

Decided by Aleena on 15 December 2026: each procedure says who may call it, in one of three classes (anonymous, any signed-in member, or a member of one or more named groups), and AppBlocks passes the caller's member groups as a CSV value to any procedure that declares a parameter for it.

Decided by Aleena on 15 December 2026: each procedure made, where it lives and the API path wanted for it are recorded in an AppBlocks settings file, `App_Data/AppBlocks/procedures.json`, beside `connections.json`, rather than in a database table.

Decided by Aleena on 15 December 2026: `procedures.json` stays in `App_Data/AppBlocks` as one more AppBlocks configuration file, not in the C# folder.

Decided by Aleena on 15 December 2026: the end goal is retrieval and submission against procedures as well as tables, master and detail across both, and Umbraco relations recording where AppBlocks blocks use procedures directly.
