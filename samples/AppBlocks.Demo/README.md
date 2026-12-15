# AppBlocks demo site

A plain Umbraco site that references AppBlocks as a project, for trying the packages during development.

```powershell
dotnet run --project samples/AppBlocks.Demo --urls http://localhost:5079
```

Complete Umbraco's installer in the browser, sign in and open **Settings → AppBlocks**.

## What the site contains

- A project reference to `AppBlocks.InteractiveReportsFormComponent`, which brings in AppBlocks. Both register through their composers.
- `DemoTasks`, a C# form class registered in `Program.cs` as an `IFormResource`, with the alias `demo.tasks`.
- `DemoSeed`, an optional seed that creates the `AppBlocksDemoTasks` table in the AppBlocks database and sample pages with a form and a report. The report blocks select `AppBlocksDb.AppBlocksDemoTasks`. In freshly seeded content, each report opens its own Task sidebar for Create and Open.
- The Code plugin and a direct Roslyn compiler reference. Run the demo in the ASP.NET Core `Development` environment to edit procedures under **Settings → AppBlocks → Procedures & C#**.
- A routed C# procedure at `/api/data/demo/tasks` and a second page, **Tasks with procedures**, whose form reads and saves through C# procedures. The procedures use the same SQLite task table as the original page.

Application data goes in `AppBlocks.sqlite.db` beside Umbraco's SQLite database. Forms, saved report views and uploads share that database.

## Seeding sample content

Set `AppBlocksDemo:SeedContent` to `true` in `appsettings.Development.local.json` in the demo's folder. Git ignores that file, and it may also hold unattended installation settings for automated checks. Keep it out of commits and published output, because it holds credentials.

[Developing AppBlocks](../../docs/developing.md#the-demo-site) describes the HTTP test that checks the seeded demo.

## Verify the procedure example

1. Start the demo in Development with `AppBlocksDemo:SeedContent` enabled and complete the Umbraco installer.
2. In the content tree, open **Tasks with procedures**. Its Task sidebar uses the `demo.procedure.tasks` data source. The original **A normal content page** remains available.
3. Sign in as a website Member. Open a task, change its title, and save. Create another task and confirm it appears in the report. The data source requires a signed-in caller.
4. With the same signed-in identity, request `GET /api/data/demo/tasks` and inspect the task rows. An anonymous request is refused.
5. Open **Settings → AppBlocks → Procedures & C#** to inspect `DemoTaskList`, `DemoTaskInsert`, and `DemoTaskUpdate`. The list also has the HTTP route. The other two are available to the data source.

The seed creates the procedure registry only when the site has no existing registry. On a site with an unrelated registry, it leaves that registry untouched and logs that the procedure example was skipped. The source templates are embedded from the demo's `Procedures` folder and copied into the configured AppBlocks code folder on the first seed.
