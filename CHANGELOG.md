# Changelog

## Unreleased

### Installing the plugin packages

- The `AurorisNet.Umbraco.AppBlocks` package brings in all ten supporting layers. Sites using attachments, schedules, anti-spam, account pickers or the C# editor must install the corresponding `AppBlocks.Attachments`, `AppBlocks.Schedules`, `AppBlocks.AntiSpam`, `AppBlocks.AccountPickers` or `AppBlocks.Code` package, each with the `AurorisNet.Umbraco.` prefix. Install the plugins before starting the upgraded site so their definitions and submission checks are available.
- A published form that depends on a missing block plugin refuses reads and submissions. Restore the plugin, or remove the control and republish the form.
- Recompile integrations that reference moved types. Namespaces and the main project path are preserved. Source references to InteractiveReports and Documents now point to `plugins/<Name>/src/AppBlocks.<Name>.csproj`.
- `AppBlocksBuilder.AddApplicationDatabase` keeps fluent registration. Code calling the static `ApplicationDatabase.AddApplicationDatabase` method directly passes a `ConnectionRegistry`. When constructing layer services explicitly, supply the connection, definition or key-segment registry their constructor requests.
- Use `form.BlocksOf("appAntiSpam")` in place of `FormDefinition.AntiSpam`. `BlocksOf(alias)` returns the matching blocks visible to the current caller. Submission gates implement `IFormSubmissionGate`. Duplicate Anti-spam block errors now appear before duplicate field, field rule, parent form and link errors.
- List-of-values submission validation is now `FormChoices.ValidateAsync`. Form-specific condition checks are extension methods in `AurorisNet.AppBlocks.Forms`. Hosts that construct the registries and validators directly can use their new constructor signatures or resolve them through DI.
- The attachment SQL is shipped by `AppBlocks.Attachments`. Existing databases keep their `AppBlocks:Attachments/Schema` history. Each installed block plugin contributes its block to the Forms container grid.

### SQL planner contracts

`AppBlocks.Sql` publishes `SqlTemplate`, `SqlParameters`, `SqlUse`, `TypedValue`, `DataSourcePlan`, `DataSourcePlanner`, `PlanColumn`, `InsertValue`, `FieldValues`, `BindVariableValues` and `SqlPreviewTrace`. These contracts serve the layers that validate and execute queries and may evolve with those layers before 1.0.

### Earlier changes in this release

- Member account keys now use the member’s GUID key in `:USER_KEY`, account pickers, saved-view owners and report administrators. Convert stored numeric member keys before upgrading.
- `InteractiveReport:IdentityClaim` now defaults to `urn:appblocks:account-key`.
- Removed `SchemaInstaller.ContentUpgrades`, `ContentStepRunner`, and the associated step and result types. Ship page changes through the release’s uSync export. `ContentPatcher` remains available for changes that preserve editor drafts.

- The package namespaces now start with `AurorisNet.AppBlocks`. See the [namespace migration guide](docs/site-integration.md#migrating-c-namespaces).
- Register form classes, policies and bind variables explicitly. The assembly-scanning helpers have been removed. Plugins that install Umbraco definitions register `PackageDefinitions` for their assembly. This replaces `AppBlocksPackagePlan` and `InstallPackageDefinitions`.
- Form classes may expose a stable `IFormResource.ResourceKey`. The default is null. The default provider now resolves every form class that supplies a key. Form results accept successful and error HTTP statuses.
- Update `Views/_ViewImports.cshtml` in hosts that keep their own copy and update source files in the site's C# code folder before the first start. Recompile the folder and check its data source policies before opening the site.
- Use `AddAppBlocks` and each installed plugin’s composer to register features. Their Umbraco pipeline filters map the endpoints.
- Startup now rejects out-of-range option values, duplicate form aliases or resource keys, and unknown field kinds. Correct the setting or form class named in the startup error.
- Pass the form alias with its exact case to `AddFormValidation` so the validation runs for that form.
- Report, download and paper-report URLs now follow `AppBlocks:ApiRoot`. Sites that changed the API root must update callers that use paths beginning with `/api`.
- When an application schema supplies SQL for other dialects only, opening it for the connection's dialect now fails. Supply that dialect's scripts before deploying.
- Reinstall restores a renamed package content type's alias when available. If a site type already owns the alias, it keeps it and the installer reports the conflict.
- Update log filters to the `AurorisNet.AppBlocks` prefix. Form, tabular, attachment and print operations use `ApplicationForms`, `ApplicationTabular`, `ApplicationAttachments` and `ReportPrinting` under that prefix.
- Visitor validation and report notices use the site's text sources and shipped English and French. Settings schema completion uses Umbraco's project schema.
