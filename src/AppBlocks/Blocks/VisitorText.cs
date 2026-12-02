using System.Globalization;

namespace AurorisNet.AppBlocks.Blocks;

/// <summary>Resolves visitor messages while a public endpoint runs, including validation inside form classes.</summary>
internal static class VisitorText
{
    private static readonly AsyncLocal<AppBlocksText?> RequestText = new();
    private static readonly AppBlocksText Shipped = new([new ShippedTextSource(new([new(typeof(AppBlocksText).Assembly)]))]);
    internal static AppBlocksText Text => RequestText.Value ?? Shipped;
    internal static string Format(string id, string english, params object?[] values)
        => string.Format(CultureInfo.CurrentUICulture, Text[id, english], values);

    internal static async ValueTask<object?> ForRequest(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var http = invocation.HttpContext;
        var previousText = RequestText.Value;
        var previousCulture = CultureInfo.CurrentUICulture;
        try
        {
            RequestText.Value = http.RequestServices.GetRequiredService<AppBlocksText>();
            if (AppBlockContent.RequestCulture(http) is { } name)
            {
                try { CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(name); }
                catch (CultureNotFoundException) { /* Keep the request's negotiated culture. */ }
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
