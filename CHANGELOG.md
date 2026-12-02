# Changelog

## Unreleased

- The package namespaces now start with `AurorisNet.AppBlocks`. See the [namespace migration guide](docs/site-integration.md#migrating-c-namespaces).
- Register form classes, policies and bind variables explicitly. The assembly-scanning helpers have been removed. Plugins that install Umbraco definitions register `PackageDefinitions` for their assembly. This replaces `AppBlocksPackagePlan` and `InstallPackageDefinitions`.
- Form classes may expose a stable `IFormResource.ResourceKey`. The default is null. The default provider now resolves every form class that supplies a key. Form results accept successful and error HTTP statuses.
- Update log filters for `AppBlocks.ApplicationForms`, `AppBlocks.ApplicationTabular`, `AppBlocks.ApplicationAttachments` and `AppBlocks.ReportPrinting`.
- Visitor validation and report notices use the site's text sources and shipped English and French. Settings schema completion uses Umbraco's project schema.
