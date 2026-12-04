using AurorisNet.AppBlocks.Blocks;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>A field block's saved settings for a test that asks a block directly, as a published element or a draft gives them.</summary>
internal sealed class TestSettings(params (string Alias, string Value)[] values) : AppBlockSettings
{
    public override string Text(string alias) => values.FirstOrDefault(value => value.Alias == alias).Value ?? "";
    public override bool Flag(string alias) => Text(alias) is "true" or "True" or "1";
}