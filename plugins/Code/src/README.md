# Procedures & C#

**Settings → AppBlocks → Procedures & C#** manages [database and C# procedures](../../../docs/procedures.md) and a folder of C# that the site compiles while it runs. This page covers the folder, access and the wizard that writes a class for a table.

A class in the folder that implements one of AppBlocks' extension points is used beside the classes compiled into the site, with no build and no restart:

| Extension point | What it is for |
| --- | --- |
| `IFormResource`, or `FormResource<TCreate, TUpdate>` | A form class, picked in a form's **Form Interface** beside the published data sources |
| `IDataSourceHandler` | A backing class, picked in a SQL data source's **Backing class** |
| `IDataSourcePolicy` | A rule every data source operation must pass |
| `IProcedurePolicy` | A rule every procedure invocation must pass |
| `IBindVariableProvider` | Values for `:APP.name` |

The [business rules guide](../../../docs/business-rules.md) describes each of them. A class in the folder can do what a class compiled into the site can. Only the place it is compiled differs.

When upgrading a site that compiles this folder, update its `using` directives and fully qualified names before the first start. See the [namespace migration table](../../../docs/site-integration.md#migrating-c-namespaces). Check compilation in **Settings → AppBlocks → Procedures & C#** before admitting traffic. If compilation fails on startup, none of the folder's classes are available. A folder that holds an access policy then refuses every operation the policy would govern, as [Access policies that cannot run](#access-policies-that-cannot-run) describes.

## Access policies that cannot run

An `IDataSourcePolicy` in the folder that cannot run refuses every data source operation, and an `IProcedurePolicy` refuses every procedure. This happens when:

- its constructor throws, or takes a service the site does not register;
- the folder has not compiled since the site started, for any reason, including an error in another file or a compiler that is missing or turned off. The site then has no types to look at, so it reads the source text: a file that names one of the policy interfaces, or declares a class whose base type's name ends in `Policy`, counts as holding a policy;
- the file is left out of the compilation because of its size or the file limit.

A scoped policy refuses everything too, since its scope cannot be asked. Visitors see a refusal. The log names the policy or its file at the Error level, the section lists it as `AB0002` or `AB0006`, and the **AppBlocks** health check reports it. Correct the policy, or remove its file, to lift the refusal. Where no compiler is available, run the health check or restart the site after removing the file.

A failed edit on a running site changes nothing until the next restart, because the last successful build and its policies stay in use. Keep a policy the site depends on in the site's own project, where a build error stops the deployment.

## Runtime compilation

The site supplies Roslyn. At startup the plugin checks both compiler assemblies for version 5.0.0 or later and compiles a small class in memory. To provide the compiler directly, reference `Microsoft.CodeAnalysis.CSharp` in the site project. The demo uses 5.13.0. Verify the published site as well as the development build.

Compilation defaults to enabled in every environment. Set `AppBlocks:Code:CSharp=false` to disable it. Without compilation the workspace explains why C# is unavailable. Database procedures still work. Set `AppBlocks:Code:ReadOnly=true` to block changes and procedure tests while continuing to run existing implementations.

## The folder

The folder is `AppBlocks/Code` under the site's content root. It may contain subfolders. To move it, set both of these:

```json
{ "AppBlocks": { "CodeDirectory": "App_Code/AppBlocks" } }
```

```xml
<PropertyGroup><AppBlocksCodeDirectory>App_Code/AppBlocks</AppBlocksCodeDirectory></PropertyGroup>
```

The MSBuild property is read by a build file in the AppBlocks package, which removes the folder from the site project's `Compile` items. The files are therefore never compiled into the site as well, and each class is only one type. A site that references AppBlocks as a project, as the demo does, imports `src/AppBlocks/buildTransitive/AurorisNet.Umbraco.AppBlocks.targets` itself.

The first file or folder saved in the section creates the folder. The section accepts paths inside the folder only:

- A name is any the file system takes, in any language and with spaces inside it, such as `Réservations.cs` or `Order rules.cs`, up to 100 characters. It holds no control characters and none of `\ / : * ? " < > |`, does not start with a dot, does not start or end with a space or end with a dot, and is not a device name such as `CON`. The same rules hold on every server, so a folder copied between Windows and Linux keeps every file.
- Files end in `.cs`. Other files in the folder are neither listed nor compiled.
- `..`, rooted and drive paths are refused, and so is any path through a symbolic link or junction below the folder. Links are not listed.
- Folders nest at most 8 deep. The defaults are 1 MiB per file and 2,000 files. Set `AppBlocks:Code:MaxFileBytes` and `AppBlocks:Code:MaxFiles` to change them. The compiler skips oversized files with warning `AB0100` and invalid paths with `AB0101`. Anything copied onto the disk deeper than that is not read, and the log names its folder once.

Keep the folder in source control with the rest of the site.

## Compiling

The whole folder compiles into one assembly, loaded into a collectible `AssemblyLoadContext`. It references the .NET framework and the assemblies the site has loaded, which include AppBlocks, Umbraco and the site's own project, so a file can use any type they have. The Web SDK's implicit usings are in place, nullable reference types are enabled, and the code is optimized.

The folder compiles on startup, when a file is saved, created, renamed or deleted in the section, and when a file watcher sees a change made outside the backoffice, such as by an IDE, after a short pause. The first request waits for the startup compilation, so a data source that names a compiled backing class works from the first request.

After a failed edit, the running site keeps the last generation that compiled successfully. A restart compiles the folder from disk and needs a successful build before its classes are available. The editor lists compiler errors and warnings and marks them in the open file. Each compiler error also gets its own server log entry, for example `Orders.cs(12,8): error CS1002: ; expected`.

### Which classes are used

Each public, non-abstract class implementing one of the extension points is made for each request through dependency injection, so its constructor takes services as a registered class's would. The registries ask for compiled classes after the ones compiled into the site:

- A form class or backing class whose alias a class compiled into the site already has is not used, and the section reports it. The site's class keeps the alias.
- Of two compiled classes with the same alias, the first by full type name is used.
- Compiled policies are asked as one more registered policy: each must allow the operation, and one that [cannot run](#access-policies-that-cannot-run) refuses it.
- Compiled bind variable providers are asked before the site's own, so a registered provider wins a name they share.

The section also reports a class that is not public, a class that cannot be constructed, and a backing class alias that is not one. These are marked `AB0001` to `AB0005`, an access policy with no working build `AB0006`, and the files left out of a compilation `AB0100` and `AB0101`. A class compiled from the folder is not itself registered with dependency injection, so other services cannot ask for it.

Pickers fetch their choices again after the section compiles, so a new form class or backing class is offered at once.

### Unloading

When a compilation succeeds, the previous assembly's load context is unloaded. The runtime completes that only once nothing references its types. A request still running keeps the old class until it finishes, and anything that holds an old type for longer, such as a static cache or a background task the class started, keeps the old assembly in memory. Unloading is therefore not guaranteed. A site whose memory grows after many compilations can be restarted.

## Who can use it

The AppBlocks administrator policy admits active Umbraco Administrators, members of `appBlocksAdministrator` and groups listed in `AppBlocks:AdministratorGroups`.

The management API checks this policy directly. It writes C# file changes and procedure operations to Umbraco's audit log. Edit a registered procedure through its procedure entry.

## Security

Code saved in the section runs inside the site, with the site's full rights: its database connections, its file system and its configuration. Giving someone the section is giving them the server. Keep the groups small, and treat the folder like the rest of the site's code: review changes, and keep them in source control.

Review the folder before enabling a compiler in Production. To ship a form class in the site assembly, move its file into the site's project and register it with dependency injection, such as `services.AddScoped<IFormResource, OrdersForm>()`. Remove it from the folder at the same time, or the build file leaves it out of the project.

A form class owns its own authorization. On a page with no Public Access, an anonymous visitor reaches it, and a class with no check is public. Classes the wizard writes check the caller in every operation; keep those checks when you change them. A class for signed-in Members only can also set `RequireMember` to `true`, and AppBlocks then answers 401 to a caller with no account and 403 to a backoffice User alone before any operation runs. The [business rules guide](../../../docs/business-rules.md#the-authenticated-caller) describes it.

## The New file wizard

**New file** offers a blank file, or the wizard, which writes a class for one table:

1. **Connection and table.** A configured connection and one of its tables or views.
2. **Recipe.**
   - A **form class** derives from `FormResource<TCreate, TUpdate>` and owns create, read, update and delete for the table through `IApplicationConnectionFactory`. Pick it in a form's Form Interface.
   - A **backing class** implements `IDataSourceHandler` for a SQL data source on the table. Choose the data source to list its field aliases in the class. Pick the class in the data source's **Backing class**.
3. **Access**, in the data source vocabulary:

   | Choice | Who may read | Who may write |
   | --- | --- | --- |
   | Public | Anyone the page admits, with or without an account | Any signed-in reader, or anyone with **Allow anonymous writes** |
   | Not public | Any signed-in Member or backoffice User | Any signed-in reader |
   | Specific groups | Members in a read or write Member group, and Users in a read or write User group | Any reader |

   Write groups narrow writes in every mode: with any, only readers in a write Member group or write User group may write. Anonymous writes need Public and no write groups. The choice becomes explicit checks in the class, using `IDataSourceUserResolver`, `IsInMemberGroup` and `IsInUserGroup` as the business rules guide does. Member groups are matched by name and User groups by alias; neither account type ever satisfies the other's groups.
4. **Names.** The class name, the alias and the folder. Both names are suggested from the table.
5. **Preview.** Read the class, then **Create file**. It compiles at once.

### What a form class does

- Every operation resolves the caller first, and refuses one that may not read or write. An account that no longer resolves is refused, never treated as anonymous.
- The SQL is written for the connection's database (SQLite, SQL Server, PostgreSQL or Oracle), with quoted names and every value a bound parameter.
- `RequireMember` is `true` when the access is Specific groups with Member groups only, so AppBlocks refuses everyone without a Member session before the class runs; the class's own checks still decide between Members. Every other choice admits backoffice Users or visitors, so it is `false`.
- Last save wins by default. Set `UseChecksum = true` in a generated form class to detect conflicting edits without adding a column. Update and delete then compare the loaded checksum with the current row inside the write transaction and refuse a stale change.
- Fields follow the columns: their kind, whether they are required, a text column's length (4,000 characters when it has none) and an integer column's range. A computed or database-generated column is read-only, and binary columns are left out.

The table needs a one-column primary or unique key, of a number or text. Choose a SQL data source for a table without one.

### What a backing class does

The data source checks its own Access, groups and allow flags before it asks a backing class, so the class's checks can only narrow access, never widen it. Every hook checks the caller, and the write hooks show where to change or refuse values.

## Limits

- Only assemblies the site has loaded can be referenced. A package the site does not use cannot be added from the section.
- Static state starts again with each compilation, because each compilation's types are new types.
- Only the five extension points above are read from the folder. Other services, such as an `IProtectedPageAdmission`, still belong in the site's project.
- The wizard writes a class once. It never changes a file again, and a table that changes needs its class changed by hand.

## Form field kinds

Use the values in `AurorisNet.AppBlocks.DataSources.FieldKinds` when declaring `FormField.Kind`.

| Kind | Form value |
| --- | --- |
| `text` | Text, including a stored choice key |
| `number` | An invariant decimal |
| `date` | A calendar date |
| `time` | A time of day |
| `datetime` | A date and time with an offset |
| `checkbox` | A boolean |
