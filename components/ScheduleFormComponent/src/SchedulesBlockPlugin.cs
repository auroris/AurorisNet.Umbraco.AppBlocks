using System.Text.Json;
using AurorisNet.AppBlocks.Blocks;
using Microsoft.Extensions.Options;

namespace AurorisNet.AppBlocks.Schedules;

internal sealed class SchedulesBlockPlugin(ScheduleSources? schedules = null, IOptions<ScheduleOptions>? options = null) : IAppBlockPlugin
{
    public string Alias => BlockDefinitionKeys.ScheduleAlias;
    public string ViewPath => "~/Views/Partials/ApplicationBlocks/Schedule.cshtml";
    public bool RequiresUser => false;
    public void Validate(JsonElement block, List<string> errors) { }
    public bool VariesByData => true;
    public bool RendersQueryValues => true;

    public Task LoadAsync() => schedules?.LoadAsync() ?? Task.CompletedTask;

    public void Validate(AppBlockValidation block)
    {
        var settings = ScheduleSettings.Read(block.Text);
        block.CheckLinkPage(settings.LinkTemplate);
        block.Errors.AddRange(ScheduleValidation.Validate(settings, schedules is null ? null : schedules.Schema,
            block.Text(ScheduleSettings.ColumnsAlias), options?.Value));
    }
}
