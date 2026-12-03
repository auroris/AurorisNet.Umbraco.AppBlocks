# Changelog

## Unreleased

- Member account keys now use the member’s GUID key in `:USER_KEY`, account pickers, saved-view owners and report administrators. Convert stored numeric member keys before upgrading.
- `InteractiveReport:IdentityClaim` now defaults to `urn:appblocks:account-key`.
- Removed `SchemaInstaller.ContentUpgrades`, `ContentStepRunner`, and the associated step and result types. Ship page changes through the release’s uSync export. `ContentPatcher` remains available for changes that preserve editor drafts.

- The package namespaces now start with `AurorisNet.AppBlocks`. See the [namespace migration guide](docs/site-integration.md#migrating-c-namespaces).
- Register form classes, policies and bind variables explicitly. The assembly-scanning helpers have been removed. Plugins that install Umbraco definitions register `PackageDefinitions` for their assembly. This replaces `AppBlocksPackagePlan` and `InstallPackageDefinitions`.
- Form classes may expose a stable `IFormResource.ResourceKey`. The default is null. The default provider now resolves every form class that supplies a key. Form results accept successful and error HTTP statuses.
- Update `Views/_ViewImports.cshtml` in hosts that keep their own copy and update source files in the site's C# code folder before the first start. Recompile the folder and check its data source policies before opening the site.
- Use `AddAppBlocks` and the companion composers to register features. Their pipeline filters map the endpoints. These former entry points are now internal:
  - Core registration: `AddDataSources`, `AddApiEndpoints`, `AddAttachments`, `AddAttachmentsDatabase`, `AddSchedules`, `AddTabular`, `AddAntiSpam`.
  - Core routes: `MapAppBlocks`, `MapApplicationForms`, `MapAttachments`, `MapTabular`, `MapApiEndpoints`.
  - Companion setup: `MapAppBlocksInteractiveReports`, `UseInteractiveReportsSite`, `AddInteractiveReportsSite`, `MapPaperReports`.
- Startup now rejects out-of-range option values, duplicate form aliases or resource keys, and unknown field kinds. Correct the setting or form class named in the startup error.
- Pass the form alias with its exact case to `AddFormValidation` so the validation runs for that form.
- Report, download and paper-report URLs now follow `AppBlocks:ApiRoot`. Sites that changed the API root must update callers that use paths beginning with `/api`.
- When an application schema supplies SQL for other dialects only, opening it for the connection's dialect now fails. Supply that dialect's scripts before deploying.
- Reinstall restores a renamed package content type's alias when available. If a site type already owns the alias, it keeps it and the installer reports the conflict.
- Update log filters to the `AurorisNet.AppBlocks` prefix. Form, tabular, attachment and print operations use `ApplicationForms`, `ApplicationTabular`, `ApplicationAttachments` and `ReportPrinting` under that prefix.
- Visitor validation and report notices use the site's text sources and shipped English and French. Settings schema completion uses Umbraco's project schema.
