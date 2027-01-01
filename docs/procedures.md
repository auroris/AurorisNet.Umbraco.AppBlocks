# Procedures

The [Code plugin](../plugins/Code/src/README.md) gives a database routine or a C# class a name that AppBlocks can call from an HTTP route, a [SQL data source](data-sources.md), or both. A procedure starts serving requests only after registration. Existing C# classes keep working as before.

## Before you deploy

Install matching versions of AppBlocks, Code and any Interactive Reports adapter. Check the [configuration settings](site-integration.md) and the site's administrator groups before the first start.

- **C# runs with the site's full privileges.** Umbraco Administrators, `appBlocksAdministrator` and groups in `AppBlocks:AdministratorGroups` can change code and database routines. The menu is under **Settings → AppBlocks → Procedures & C#**. The management API checks the shared administrator policy directly.
- A site with usable Roslyn assemblies can compile existing files in Production. Set `AppBlocks:Code:CSharp=false` to prevent execution. To supply the compiler directly, reference `Microsoft.CodeAnalysis.CSharp` in the site. AppBlocks checks both compiler assemblies for 5.0.0 or later and compiles a small class at startup. Database routines work without Roslyn.
- Set `AppBlocks:Code:ReadOnly=true` to block authoring and live tests. Existing routes, compiled classes and externally edited files remain active.
- Review [database permissions](database-setup.md). SQL Server, PostgreSQL and Oracle have native routines. Choose C# for SQLite.

## Add a read route

Choose **New procedure** and name it `OrderSummary`. New procedures start with an HTTP GET route and **Signed in** selected. Enter `orders/:id` as the route, choose **C#** and save the following class.

```csharp
using AurorisNet.AppBlocks.Procedures;

public sealed class OrderSummary
{
    public object Execute(int id, ProcedureContext context, string currency = "GBP")
        => new { id, currency, requestedBy = context.User.Name };
}
```

A signed-in Member can now request `GET /api/data/orders/42?currency=EUR`. The path supplies the integer ID and the query supplies the currency. The server resolves the caller and ignores any attempt to supply the context from the request. The saved parameter table shows how each input binds. **Test** runs the saved implementation against live data and can write even when the method is GET.

Keep GET repeatable. Choose POST for changes. Use a unique name of up to 63 ASCII letters, digits and underscores starting with a letter. Avoid C# keywords. Older Oracle databases, and those where compatibility cannot be established, use a 30-character limit.

### Access and POST

A routed procedure requires an explicit caller rule. A Member group rule requires membership in at least one selected group. Backoffice-only users can use signed-in routes when `AppBlocks:WebsiteIdentity:IncludeBackOfficeUsers` is enabled. Anonymous exposes a route publicly. A public POST also requires explicit confirmation.

Switching off **Expose an HTTP route** retains the caller rule for data source calls. Choose **Defer to data source** to remove that additional restriction. Data source access checks and procedure policies still apply. Database imports and registrations of existing C# classes start with no HTTP route.

When you register an existing class, Save includes edits made during registration. If another author changed the file, reopen it before trying again. After a compiler error, unchanged registrations can keep using the last successful build. A new route or changed caller rule stays unavailable until the current files compile successfully.

Every authenticated POST requires an antiforgery header, including a signed-in visitor posting to a public route. Use [memberRequest](api-endpoints.md) or obtain the token and header name from `/api/antiforgery/token` using the same Member session. An opted-in backoffice session uses `/api/procedures/antiforgery/token`. Both token paths follow `AppBlocks:ApiRoot`. The procedure route follows `AppBlocks:ApiBasePath`.

POST takes non-path inputs from a JSON object, a URL-encoded form or multipart fields. It ignores query parameters and rejects file parts. Repeated fields can supply a C# array. A single complex C# input can receive the entire JSON object. A reserved `ab_body` text parameter receives the original JSON object. A string parameter named `ab_member_groups` receives the resolved Member group names as a sorted CSV record. Case and underscores do not matter for these reserved names. Backoffice-only and anonymous callers receive an empty group string.

Both registered and folder-compiled `IProcedurePolicy` implementations must allow an invocation. A policy in the C# folder that is not compiled or cannot be constructed refuses every procedure with 503. The policy sees the resolved caller, operation, arguments and any data source alias. Data sources also enforce their own access and row rules. Use `ProcedureRefusal` for a visitor-safe validation message and optional field name.

### Responses

**Auto** returns a C# object as a single value, a sequence as `{ "items": [...] }`, and no result as 204. Database GETs and table functions use collections. A database POST can return a row, multiple rows, scalar outputs or no result. Choose **Single** for the first row with 404 when absent, **Collection** for an array under `items`, or **None** for 204. A C# HTTP procedure can also return an ASP.NET Core `IResult`.

| Status | Meaning |
| --- | --- |
| 400 | Invalid input, file part or missing or invalid antiforgery header |
| 401 or 403 | Sign-in required or caller refused |
| 404 or 405 | Unknown path or empty Single result, or unsupported method on a known path |
| 413 or 415 | Body too large or media type unsupported |
| 422 | A deliberate refusal or the row limit was exceeded |
| 503 | Missing or incompatible implementation, stale plan or timeout |

An unexpected failure is answered with 500. The log holds the kind of error, the database's error number or state and the stack trace at the Error level. The error's own message can quote data, so it is logged at the Debug level only, under `AurorisNet.AppBlocks.Procedures.ProcedureRunner`.

Responses use `Cache-Control: no-store`. A failure while shaping a result cannot undo an already committed standalone write. Design retryable writes accordingly.

## Work with database routines

Select the connection, choose a routine template, check the schema and save its complete declaration. The editor reads the deployed identity and parameters back from the database. Use **Import** to register an existing routine without giving it a public route. Avoid overloaded names. **Overwrite** replaces a database definition, so check the connection, schema, name, signature and source first.

SQL Server and PostgreSQL validate deployment within a transaction. If PostgreSQL needs to drop and recreate a routine, review both signatures and choose **Confirm recreation**. Changing the SQL or the target requires a fresh preview. **Deploy all** leaves these replacements for individual confirmation. Oracle DDL commits implicitly. After an Oracle error, check the actual object before retrying. A failed edit can leave pending source beside the last deployed source. The registry, C# files and database cannot commit together.

If a first deployment finds an existing routine, check its identity before importing it or overwriting it with the pending source. Refresh if the database changed since preview. Reconcile drift and pending edits before renaming.

| State | What to check |
| --- | --- |
| Ready | The implementation and its binding contract were verified. |
| Drifted | A compatible implementation changed. Compare the two sources before importing or overwriting. |
| NotDeployed | Correct the failed first deployment or remove the entry. |
| Invalid | Inspect compiler diagnostics, connection, signature and database errors. |
| Missing | Restore the file, redeploy the routine or remove the registration. |

## Use a data source

Enter `PROCEDURE OrderSummary(id => :PARAM.orderId)` as a row source and map the returned columns. A procedure can also supply insert, update or delete statements. For a procedure used only from data sources, switch off its route. C# methods returning `IResult`, including asynchronous ones, require a direct HTTP call and cannot be published as data source operations. See [reading, writing and transactions](data-sources.md) for keys, checksums, create-only submissions and report restrictions.

In C# use `await using var db = await context.OpenConnectionAsync(ct: ct);` and build commands through `db.CreateCommand()`. During a save this borrows the data source's connection and transaction, including for master and detail operations. Leave commit and rollback to AppBlocks. External side effects and connections opened independently cannot be rolled back by AppBlocks.

## Move or maintain a site

Keep `App_Data/AppBlocks/procedures.json` beside `connections.json` under the configured data root. Move the registry and C# folder with the site. Protect the registry as source code. It contains database declarations. Check connections and review missing or changed routines before **Deploy all**. It skips pending edits and reports each outcome separately. Each server has its own files, while changes to a shared database affect every server.

Check **Used by** before renaming or deleting. Umbraco relations index published and draft calls. Rebuild the index after a partial import. Rename can update directly referencing data sources while preserving drafts. Review external clients and references inside arbitrary code separately. A typed confirmation permits deletion of a procedure still in use. Check Umbraco Health Check after changing registrations or moving a site.

See the [demo](../samples/AppBlocks.Demo/README.md) for SQLite tasks and the [Testing client](../src/AppBlocks.Testing/README.md) for HTTP assertions.
