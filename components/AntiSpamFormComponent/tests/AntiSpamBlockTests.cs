using AurorisNet.AppBlocks.Setup;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using AurorisNet.AppBlocks.AntiSpam;
using AurorisNet.AppBlocks.AntiSpamFormComponent;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Forms;
using Microsoft.Extensions.FileProviders;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>The rules and definition of the Anti-spam block, apart from a site. <see cref="AntiSpamSiteTests"/> proves them end to end.</summary>
public sealed class AntiSpamBlockTests
{
    [Fact]
    public void The_gate_has_no_way_to_hand_out_a_secret()
    {
        Assert.DoesNotContain(typeof(AntiSpamGate).GetMethods(BindingFlags.Public | BindingFlags.Instance), method => method.ReturnType == typeof(string) && method.Name.Contains("Secret"));
    }

    [Fact]
    public void Scores_and_site_keys_take_only_what_they_should()
    {
        Assert.Equal(0.5m, AntiSpamBlock.Threshold("0.5"));
        Assert.Equal(0m, AntiSpamBlock.Threshold("0"));
        Assert.Equal(1m, AntiSpamBlock.Threshold("1"));
        foreach (var bad in new[] { "1.1", "-0.1", "half", "", null }) Assert.Null(AntiSpamBlock.Threshold(bad));
        Assert.True(AntiSpamBlock.IsSiteKey("6LeIxAcTAAAAAJcZVRqyHh71UMIEGNQ_MXjiZKhI"));
        Assert.True(AntiSpamBlock.IsSiteKey("10000000-ffff-ffff-ffff-000000000001"));
        foreach (var bad in new[] { "a b", "\"><script>", "a&b=c", new string('k', 257) }) Assert.False(AntiSpamBlock.IsSiteKey(bad));
    }

    /// <summary>A form over <see cref="SampleOrdersResource"/> with these blocks in it, and the page around it.</summary>
    private static (JsonNode Page, string Json) FormWith(params (string Alias, string Value)[][] blocks)
    {
        var page = BlockPages.ContentBlocksForm();
        var area = BlockPages.Layout(page)[0]!["areas"]![0]!["items"]!.AsArray();
        foreach (var values in blocks) area.Add(BlockPages.Add(page, BlockDefinitionKeys.AntiSpamAlias, values));
        return (page, page.ToJsonString());
    }

    private static AppBlocksValidator Validator() => new(new FormResourceRegistry([new SampleOrdersResource()], []), plugins: [new AntiSpamBlockPlugin(), .. ShippedBlocks.All]);

    [Fact]
    public void Publishing_takes_the_block_inside_a_form_and_nowhere_else()
    {
        var validator = Validator();
        Assert.Empty(validator.Validate(FormWith([("service", "honeypot")]).Json));
        Assert.Empty(validator.Validate(FormWith([("service", "honeypot")]).Json));
        Assert.Empty(validator.Validate(FormWith([("service", "turnstile"), ("siteKey", "public-key"), ("scoreThreshold", "0.7"), ("theme", "dark"), ("size", "compact")]).Json));

        // Inside a fieldset inside the form is still inside the form.
        var nested = BlockPages.ContentBlocksForm();
        var fieldset = BlockPages.Wrap(nested, "appFieldset", [BlockPages.Add(nested, BlockDefinitionKeys.AntiSpamAlias, ("service", "honeypot"))]);
        BlockPages.Layout(nested)[0]!["areas"]![0]!["items"]!.AsArray().Add(fieldset);
        Assert.Empty(validator.Validate(nested.ToJsonString()));

        // Outside one it is refused, wherever it was left.
        var page = BlockPages.Empty();
        BlockPages.Layout(page).Add(BlockPages.Add(page, BlockDefinitionKeys.AntiSpamAlias, ("service", "honeypot")));
        Assert.Contains("Place the Anti-spam block inside the form it protects.", validator.Validate(page.ToJsonString()));
        Assert.Contains("Place the Anti-spam block inside the form it protects.", validator.Validate(page.ToJsonString()));
        Assert.Contains("Place the Anti-spam block inside the form it protects.", validator.Validate(page.ToJsonString()));
        page = BlockPages.Empty();
        BlockPages.Layout(page).Add(BlockPages.Wrap(page, BlockDefinitionKeys.RegionAlias, [BlockPages.Add(page, BlockDefinitionKeys.AntiSpamAlias, ("service", "honeypot"))]));
        Assert.Contains("Place the Anti-spam block inside the form it protects.", validator.Validate(page.ToJsonString()));
    }

    [Fact]
    public void Publishing_refuses_a_block_set_up_wrongly()
    {
        var validator = Validator();
        Assert.Contains("Use one Anti-spam block per form.", validator.Validate(FormWith([("service", "honeypot")], [("service", "honeypot")]).Json));
        Assert.Contains("Choose a service for the Anti-spam block.", validator.Validate(FormWith([("theme", "dark")]).Json));
        Assert.Contains(validator.Validate(FormWith([("service", "recaptchaV3"), ("scoreThreshold", "1.5")]).Json), error => error.Contains("score threshold"));
        Assert.Contains(validator.Validate(FormWith([("service", "turnstile"), ("siteKey", "not a key\"")]).Json), error => error.Contains("site key holds"));
    }

    private static string Config(string path)
    {
        using var stream = new ManifestEmbeddedFileProvider(typeof(AntiSpamFormComponentComposer).Assembly).GetFileInfo(path).CreateReadStream();
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Fact]
    public void The_block_has_its_stable_key_and_nowhere_for_a_secret()
    {
        var definition = XElement.Parse(Config("Schema/ContentTypes/appantispam.xml"));
        Assert.Equal(BlockDefinitionKeys.Key(BlockDefinitionKeys.AntiSpamAlias).ToString(), PackageDefinitions.Key(definition).ToString());
        Assert.Equal("bb529b16-87cc-a2f5-2806-165bb5edcd8c", PackageDefinitions.Key(definition).ToString());
        var aliases = definition.Element("GenericProperties")!.Elements("GenericProperty").Select(property => property.Element("Alias")!.Value).ToArray();
        Assert.Equal(new[] { "service", "siteKey", "scoreThreshold", "theme", "size", BlockConditions.Visibility, BlockConditions.Security }, aliases);
        // The schema offers no property a secret could be typed into.
        Assert.DoesNotContain(aliases, alias => alias.Contains("secret", StringComparison.OrdinalIgnoreCase));
        // Editors are told about the third-party scripts.
        var description = definition.Element("Info")!.Element("Description")!.Value;
        Assert.Contains("third-party scripts", description);
        Assert.Contains("cookie consent", description);
        Assert.Contains("Content-Security-Policy", description);


    }
}
