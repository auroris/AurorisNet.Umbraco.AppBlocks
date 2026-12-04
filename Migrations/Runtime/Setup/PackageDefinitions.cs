using System.Reflection;
using System.Xml.Linq;
using Microsoft.Extensions.FileProviders;

namespace AurorisNet.AppBlocks.Setup;

/// <summary>Embedded schema contributed by AppBlocks or an installed companion.</summary>
public record PackageDefinitions(Assembly Assembly)
{
    internal async Task InstallDataTypesAsync(SchemaInstaller cms, SchemaInstaller.Installation run, CancellationToken ct)
    {
        var definitions = Definitions("DataTypes").ToArray();
        run.Created.UnionWith(await cms.ImportDataTypesAsync(definitions, run.Change, ct));
        foreach (var definition in definitions) await cms.ReconcileDataTypeAsync(definition, run, ct);
    }

    internal async Task CreateContentTypesAsync(SchemaInstaller cms, SchemaInstaller.Installation run, CancellationToken ct)
        => run.Created.UnionWith(await cms.ImportContentTypesAsync(Definitions("ContentTypes"), run.Change, ct));

    internal async Task ReconcileContentTypesAsync(SchemaInstaller cms, SchemaInstaller.Installation run, CancellationToken ct)
    {
        foreach (var definition in Definitions("ContentTypes")) await cms.ReconcileContentTypeAsync(definition, run, ct);
    }

    /// <summary>The relative paths of the embedded Umbraco content and data type definitions.</summary>
    public IEnumerable<string> Files()
    {
        using var manifest = Assembly.GetManifestResourceStream("AppBlocks.DefinitionFiles");
        if (manifest is null)
        {
            var provider = new ManifestEmbeddedFileProvider(Assembly);
            foreach (var kind in new[] { "ContentTypes", "DataTypes" })
                foreach (var file in provider.GetDirectoryContents("Schema/" + kind).Where(f => !f.IsDirectory)) yield return kind + "/" + file.Name;
            yield break;
        }
        using var reader = new StreamReader(manifest);
        while (reader.ReadLine() is { } line) yield return line;
    }

    /// <summary>The permanent Umbraco key in a native data type or document type definition.</summary>
    public static Guid Key(XElement definition) => definition.Name == "DataType"
        ? (Guid)definition.Attribute("Definition")! : (Guid)definition.Element("Info")!.Element("Key")!;

    /// <summary>The document type alias or the data type name in an Umbraco package definition.</summary>
    public static string Alias(XElement definition) => definition.Name == "DataType"
        ? definition.Attribute("Name")!.Value : definition.Element("Info")!.Element("Alias")!.Value;

    /// <summary>The definitions of one kind, <c>ContentTypes</c> or <c>DataTypes</c>, in file name order.</summary>
    public virtual IEnumerable<XElement> Definitions(string kind)
    {
        foreach (var file in new ManifestEmbeddedFileProvider(Assembly).GetDirectoryContents("Schema/" + kind)
            .Where(f => !f.IsDirectory).OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            using var stream = file.CreateReadStream();
            yield return XElement.Load(stream);
        }
    }
}
