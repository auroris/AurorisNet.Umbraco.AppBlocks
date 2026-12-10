# AppBlocks Interactive Report block

Adds the **Interactive Report** block to [AppBlocks](https://github.com/auroris/AurorisNet.Umbraco.AppBlocks) on Umbraco 18: its element type, its view, its browser code and its backoffice editors and preview. It presents `AurorisNet.Umbraco.AppBlocks.InteractiveReports`, which it brings in.

```powershell
dotnet add package AurorisNet.Umbraco.AppBlocks.InteractiveReportsFormComponent --version 0.1.0-alpha.1
```

A report block can declare report parameters, values a reader chooses in a parameter bar that its data source's SQL names as `:REPORT.name`. Another report block on the page can follow its parameters and cutoff, and a block can be a download-only CSV button. See [Report parameters](https://github.com/auroris/AurorisNet.Umbraco.AppBlocks/blob/main/docs/interactive-reports.md#report-parameters).

See the [Interactive Reports guide](https://github.com/auroris/AurorisNet.Umbraco.AppBlocks/blob/main/docs/interactive-reports.md) and [MIT License](https://github.com/auroris/AurorisNet.Umbraco.AppBlocks/blob/main/LICENSE).
