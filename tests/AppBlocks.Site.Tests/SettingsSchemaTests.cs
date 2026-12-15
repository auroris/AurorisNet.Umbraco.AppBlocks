using System.Runtime.CompilerServices;
using System.Text.Json;
using AurorisNet.AppBlocks.Api;
using AurorisNet.AppBlocks.Attachments;
using AurorisNet.AppBlocks.Authentication;
using AurorisNet.AppBlocks.Code;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.InteractiveReports;
using AurorisNet.AppBlocks.Publishing;
using AurorisNet.AppBlocks.Procedures;
using AurorisNet.AppBlocks.Schedules;
using AurorisNet.AppBlocks.Tabular;

namespace AurorisNet.AppBlocks.Tests;

public sealed class SettingsSchemaTests
{
    [Fact]
    public void Bound_options_appear_in_the_settings_schema_and_configuration_guide()
    {
        var root = Repository();
        using var schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "src/AppBlocks/SettingsSchema/appsettings-schema.AppBlocks.json")));
        var guide = File.ReadAllText(Path.Combine(root, "docs/site-integration.md"));
        (Type Type, string Section)[] options = [
            (typeof(ApiEndpointOptions), ApiEndpointOptions.Section), (typeof(AttachmentSettings), AttachmentSettings.Section),
            (typeof(AdministratorOptions), AdministratorOptions.Section), (typeof(WebsiteIdentityOptions), "AppBlocks:WebsiteIdentity"),
            (typeof(CodeOptions), CodeOptions.Section), (typeof(DataSourceOptions), DataSourceOptions.Section),
            (typeof(CodeSettings), CodeSettings.Section), (typeof(ProcedureOptions), ProcedureOptions.Section),
            (typeof(PageCacheOptions), PageCacheOptions.Section), (typeof(ScheduleOptions), ScheduleOptions.Section),
            (typeof(TabularOptions), TabularOptions.Section), (typeof(AppBlocksOptions), AppBlocksOptions.Section),
            (typeof(SiteTimeZoneOptions), SiteTimeZoneOptions.Section),
        ];
        foreach (var (type, section) in options)
        {
            var node = schema.RootElement;
            foreach (var segment in section.Split(':')) node = node.GetProperty("properties").GetProperty(segment);
            foreach (var property in type.GetProperties().Where(p => p.SetMethod?.IsPublic == true))
            {
                var key = section + ":" + property.Name;
                Assert.True(node.GetProperty("properties").TryGetProperty(property.Name, out _), key);
                Assert.Contains("`" + key + "`", guide);
            }
        }
    }

    private static string Repository([CallerFilePath] string path = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../.."));
}
