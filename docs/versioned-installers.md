# Versioned installers

Keep a package's definitions, C# installation steps and SQL in `Migrations/<version>-Current/<component>/`. Supply the matching Base snapshot and subsequent transitions as described in the [release procedure](../Migrations/README.md). A site with one component directly under the snapshot can use `.` for the component.

For a project at `src/Orders/Orders.csproj` with `Migrations` at the repository root, add the following to the project. Reference `Microsoft.Extensions.FileProviders.Embedded` so its build target generates the resource manifest.

```xml
<PropertyGroup>
  <MigrationsDirectory>$(MSBuildProjectDirectory)/../../Migrations/</MigrationsDirectory>
  <MigrationsComponent>Orders</MigrationsComponent>
  <GenerateEmbeddedFilesManifest>true</GenerateEmbeddedFilesManifest>
</PropertyGroup>
<!-- The AppBlocks targets set InstallRoot after selecting the snapshot. -->
<Target Name="EmbedOrdersDefinitions" BeforeTargets="PrepareForBuild">
  <ItemGroup>
    <_OrdersDefinition Include="$(InstallRoot)$(MigrationsComponent)/Schema/**/*.config" />
    <EmbeddedResource Include="@(_OrdersDefinition)"
                      Link="Schema\%(_OrdersDefinition.RecursiveDir)%(_OrdersDefinition.Filename)%(_OrdersDefinition.Extension)" />
  </ItemGroup>
</Target>
```

`PackageDefinitions` reads the `.config` files from `Schema/ContentTypes` and `Schema/DataTypes` inside the assembly. The `Link` preserves those paths for the selected snapshot. The targets supplied by the AppBlocks NuGet package also compile the installer's C# and embed its SQL.

For a project reference, import those targets explicitly after setting the properties. `AppBlocksRoot` below points from `src/Orders` to an AppBlocks checkout beside the Orders repository. Set it in a shared `Directory.Build.props` if several projects use it.

```xml
<PropertyGroup>
  <AppBlocksRoot Condition="'$(AppBlocksRoot)' == ''">$(MSBuildProjectDirectory)/../../../AurorisNet.Umbraco.AppBlocks</AppBlocksRoot>
</PropertyGroup>
<Import Project="$(AppBlocksRoot)/src/AppBlocks/buildTransitive/AurorisNet.Umbraco.AppBlocks.targets" />
```

This import adds the settings schema to Umbraco’s generated schema and excludes the runtime C# folder from project compilation. A library using only the installer can import `buildTransitive/Migrations.props` directly.

Set `EmbedMigrationSql` to false when the project already embeds its SQL with its own logical paths. Pass `-p:InstallSnapshot=1.0.0-Base` to test a clean Base installation. The default selects Current.

Use `ApplicationSchema.FromReleaseAssembly` with the embedded schema's path and stable name. Use `DependsOn` to ensure a prerequisite schema before this one. Register each Umbraco definitions assembly as a `PackageDefinitions` singleton. A notification handler for `AppBlocksReadyNotification` can start work that requires those definitions after AppBlocks has ensured them.

The `AppBlocks.Blocks.v1:` seed and .NET Guid byte order are permanent. Content and data types use their aliases, and properties use `typeAlias:propertyAlias`. Historical exceptions retain the keys listed in the [compatibility table](../Migrations/Tests/legacy-definition-keys.tsv).
