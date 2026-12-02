using System.Reflection;
using System.Xml.Linq;
using Microsoft.Extensions.FileProviders;

namespace AurorisNet.AppBlocks.Setup;

/// <summary>Embedded schema contributed by AppBlocks or an installed companion.</summary>
public sealed record PackageDefinitions(Assembly Assembly)
{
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

    /// <summary>The definitions of one kind, <c>ContentTypes</c> or <c>DataTypes</c>, in file name order.</summary>
    public IEnumerable<XElement> Definitions(string kind)
    {
        foreach (var file in new ManifestEmbeddedFileProvider(Assembly).GetDirectoryContents("Schema/" + kind)
            .Where(f => !f.IsDirectory).OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            using var stream = file.CreateReadStream();
            yield return XElement.Load(stream);
        }
    }
}
