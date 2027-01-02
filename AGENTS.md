# Working on AppBlocks

AppBlocks is a family of Umbraco 18 packages for .NET 10. Start with [Developing AppBlocks](docs/developing.md) for build commands, test fixtures and the code map. The [README](README.md) links to the feature guides.

- Keep to the [settled decisions](docs/developing.md#settled-decisions): signed-in backoffice users are trusted, and tests aim for at most 20 minutes.
- Use Umbraco's services and follow its observable behavior, including quirks. Use custom code where Umbraco does not provide the operation.
- Core services and default blocks live in `src/AppBlocks`. Abstractions and Testing have separate projects in `src`. Each optional plugin under `plugins/<Name>/src` owns its services, blocks, views, schema and assets. Schedule has its own package in `components/ScheduleFormComponent/src`. Feature tests remain in `components/<Name>/tests` and `plugins/<Name>/tests`. Use `tests/test-changed.ps1 -List` to inspect the affected suites.
- Source and file searches start at the repository root. Schema installation code lives in `src/AppBlocks/Migrations`. The Uppy and Tom Select build tools are in `components/AttachmentsFormComponent/tools/uppy` and `components/BasicListFormComponents/tools/tom-select`.
- Until 1.0.0 ships, change versioned database installation files in `Migrations/1.0.0-Current` and mirror them in `1.0.0-Base`. Keep native Umbraco definitions under the owning project’s `Schema/` directory and preserve their keys and aliases. Follow the [release procedure](Migrations/README.md) after release.
- AppHost and its sites normally consume published packages. Use their explicit source switches for cross-checkout development, and check their callers when changing a public member. Serialize builds and test runs across checkouts that share the same `bin` and `obj` directories.
- When an endpoint changes, update its client in `src/AppBlocks.Testing` and exercise it through HTTP. The Testing package is independent of the site's test framework.
- Follow the [common change checklists](docs/developing.md#common-changes) for definitions, settings and endpoints. Check both the rendered block and its backoffice preview when changing a block's presentation.

Use a patch to edit text containing typographic quotation marks. PowerShell treats curly quotes as string delimiters, and UI text and tests can depend on the exact characters. After editing a line with a literal `\u` escape, use `rg -F '\u' <file>` to verify the escape survived.

## Running tests

```powershell
dotnet build AppBlocks.slnx
dotnet test --no-build --project tests/AppBlocks.Tests --filter-class AurorisNet.AppBlocks.Tests.SchemaCheckTests
```

These projects use xUnit v3 on Microsoft.Testing.Platform. Use `--list-tests` to see fully qualified names. An empty filter fails. Use `--filter-not-trait Category=Site` for the fast loop and `--filter-trait Category=Site` for site tests. SQL Server coverage needs LocalDB. See the [inner loop](docs/developing.md#run-part-of-a-suite) for method filters and explicit tests.

Use `scripts/Invoke-SharedDotnet.ps1` from AurorisNet.Build for builds and test runs that share AppBlocks project outputs. Run the wrapper from the checkout you are building and pass the usual dotnet arguments.
