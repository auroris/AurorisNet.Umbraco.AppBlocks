using System.Globalization;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.Blocks;

/// <summary>Resolves visitor messages while a public endpoint runs, including validation inside form classes.</summary>
public static class VisitorText
{
    private static readonly AsyncLocal<AppBlocksText?> RequestText = new();
    private static readonly AppBlocksText Shipped = new([new ShippedTextSource(new([new(typeof(AppBlocksText).Assembly)]))]);
    /// <summary>The text sources for the current visitor request, with shipped defaults outside a request.</summary>
    public static AppBlocksText Text => RequestText.Value ?? Shipped;
    internal static string Format(string id, string english, params object?[] values)
        => string.Format(CultureInfo.CurrentUICulture, Text[id, english], values);

    /// <summary>Applies the configured site language and visitor text sources while a public endpoint runs.</summary>
    public static async ValueTask<object?> ForRequest(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var http = invocation.HttpContext;
        var previousText = RequestText.Value;
        var previousCulture = CultureInfo.CurrentUICulture;
        try
        {
            RequestText.Value = http.RequestServices.GetRequiredService<AppBlocksText>();
            if (AppBlockContent.RequestCulture(http) is { } name)
            {
                var languages = await http.RequestServices.GetRequiredService<ILanguageService>().GetAllAsync();
                var language = languages.FirstOrDefault(item => item.IsoCode.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (language?.CultureInfo is { } culture) CultureInfo.CurrentUICulture = culture;
            }
            return await next(invocation);
        }
        finally
        {
            RequestText.Value = previousText;
            CultureInfo.CurrentUICulture = previousCulture;
        }
    }
}
