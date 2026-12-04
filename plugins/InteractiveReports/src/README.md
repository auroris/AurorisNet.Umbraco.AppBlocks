# AppBlocks Interactive Reports

Adds the Interactive Reports engine to [AppBlocks](https://github.com/auroris/AurorisNet.Umbraco.AppBlocks) on Umbraco 18: report definitions, their connections and access, saved views, printing and the administration screens. With it, users search, filter, sort, chart, save views and export the results of a table or `SELECT` query. The **Interactive Report** block that editors place on a page is in `AurorisNet.Umbraco.AppBlocks.InteractiveReportsFormComponent`, which installs this package.

**Companion package:** Automatically pulls in `AurorisNet.Umbraco.AppBlocks`.

## Install

```powershell
dotnet add package AurorisNet.Umbraco.AppBlocks.InteractiveReportsFormComponent --version 0.1.0-alpha.1
```

Both packages register through their composers. This package installs the **Report definition** document type, and the block's package installs the **Interactive Report** element type. Allow the block on your Block Grid or Block List, add it to a page, and choose a table or SQL query.

> **Security:** A report on a page without Public Access is publicly readable and exportable. Protect the page if its rows are not public.

## Settings

| Setting | Default | Effect |
|---|---|---|
| `AppBlocks:ReportAdministratorGroups` | none | Extra backoffice user group aliases granted report admin rights (besides `admin` and `interactiveReportsAdministrator`). |
| `AppBlocks:IncludeBackOfficeReports` | `false` | Enables optional built-in backoffice reports. |
| `AppBlocks:InteractiveReports:PaperSizes` | `A4`, `Letter`, `Legal` | Paper sizes offered in the Print dialog. |
| `InteractiveReport:SavedReports:Connection` | `AppBlocksDb` | Database connection storing saved views. |

See the [Interactive Reports guide](https://github.com/auroris/AurorisNet.Umbraco.AppBlocks/blob/main/docs/interactive-reports.md) and [MIT License](https://github.com/auroris/AurorisNet.Umbraco.AppBlocks/blob/main/LICENSE).
