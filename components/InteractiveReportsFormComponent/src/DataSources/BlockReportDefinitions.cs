namespace AurorisNet.AppBlocks.InteractiveReports.DataSources;

/// <summary>Reads the source and presentation properties of a report block using the provider's published catalogue.</summary>
public static class BlockReportDefinitions
{
    public static async Task<PublishedReport?> ReadBlockReportAsync(this PublishedReportCatalog catalog, Guid key, Func<string, object?> value, ICollection<string> errors)
    {
        var selection = value("dataSource")?.ToString()?.Trim() ?? "";
        return Read(catalog, key, value, selection, await catalog.ResolveBlockSourceAsync(key, selection, errors), errors);
    }

    public static PublishedReport? ReadBlockReport(this PublishedReportCatalog catalog, Guid key, Func<string, object?> value, ICollection<string> errors)
    {
        var selection = value("dataSource")?.ToString()?.Trim() ?? "";
        return Read(catalog, key, value, selection, catalog.ResolveBlockSource(key, selection, errors), errors);
    }

    private static PublishedReport? Read(PublishedReportCatalog catalog, Guid key, Func<string, object?> value, string selection,
        AurorisNet.AppBlocks.DataSources.DataSourceDefinition? source, ICollection<string> errors)
    {
        // Umbraco publishes an unset integer as zero. Leave the report's default page size in effect.
        if (source is null) return catalog.ReadSourceReport(key, null, selection, errors);
        var storedSize = value("pageSize");
        var pageSize = storedSize is 0 or "0" ? null : storedSize?.ToString();
        return catalog.ReadSourceReport(key, source, selection, errors, value("heading")?.ToString()?.Trim() ?? "", pageSize, value("controls")?.ToString());
    }
}
