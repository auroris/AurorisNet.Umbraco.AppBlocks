# Versioned installers

Keep a package's definitions, C# installation steps and SQL in `Migrations/<version>-Current/<component>/`. Supply the matching Base snapshot and subsequent transitions as described in the [release procedure](../Migrations/README.md). A site with one component directly under the snapshot can use `.` for the component.

Set the directory before the AppBlocks targets run. A NuGet reference imports them automatically. For a project reference, import the same helper from the source checkout after setting the properties.

```xml
<PropertyGroup>
  <MigrationsDirectory>$(MSBuildProjectDirectory)/Migrations/</MigrationsDirectory>
  <MigrationsComponent>Orders</MigrationsComponent>
  <GenerateEmbeddedFilesManifest>true</GenerateEmbeddedFilesManifest>
</PropertyGroup>
<!-- For a source checkout -->
<Import Project="$(AppBlocksRoot)/src/AppBlocks/buildTransitive/AurorisNet.Umbraco.AppBlocks.targets" />
```

This source import also adds the settings schema to Umbraco’s generated schema and excludes the runtime C# folder from project compilation. A library using only the installer can import `buildTransitive/Migrations.props` directly.

Reference `Microsoft.Extensions.FileProviders.Embedded` so its build target generates the manifest. The helper compiles installation C# and embeds SQL. Set `EmbedMigrationSql` to false when the project already embeds its SQL with its own logical paths. Pass `-p:InstallSnapshot=1.0.0-Base` to test a clean Base installation. The default selects Current.

Use `ApplicationSchema.FromReleaseAssembly` with the embedded schema's path and stable name. Use `DependsOn` to ensure a prerequisite schema before this one. Register each Umbraco definitions assembly as a `PackageDefinitions` singleton. A notification handler for `AppBlocksReadyNotification` can start work that requires those definitions after AppBlocks has ensured them.

The `AppBlocks.Blocks.v1:` seed and .NET Guid byte order are permanent. Content and data types use their aliases, and properties use `typeAlias:propertyAlias`. Historical exceptions retain the keys listed in the [compatibility table](../Migrations/Tests/legacy-definition-keys.tsv).
