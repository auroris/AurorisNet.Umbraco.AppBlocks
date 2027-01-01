using System.Security.Claims;
using System.Text.Json;
using AurorisNet.AppBlocks.Attachments;
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.DataSources;
using AurorisNet.AppBlocks.Forms;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Umbraco.Cms.Core.DependencyInjection;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Blocks;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.Tests;

/// <summary>What the form engine tells the attachment layer about a record it deleted, and that it never fails the delete.</summary>
public sealed class FormRecordEventsTests
{
    static FormRecordEventsTests()
    {
        StaticServiceProvider.Instance ??= new ServiceCollection()
            .AddSingleton<IPublishedValueFallback>(new NoopPublishedValueFallback())
            .BuildServiceProvider();
    }

    [Fact]
    public async Task A_completed_delete_tells_the_attachment_layer_once_with_the_resource_and_key()
    {
        var events = new RecordedEvents();
        var resource = Resource(deleteStatus: 204);
        var result = await Service(events).SubmitAsync(Form(resource), "7", Submission(), FormOperation.Delete, Context(), () => null, default);
        Assert.Equal(204, result.Status);
        Assert.Equal(("deleted", "test.resource", "7"), Assert.Single(events.Calls));
    }

    [Fact]
    public async Task A_refused_delete_tells_nothing()
    {
        var events = new RecordedEvents();
        var result = await Service(events).SubmitAsync(Form(Resource(deleteStatus: 403)), "7", Submission(), FormOperation.Delete, Context(), () => null, default);
        Assert.Equal(403, result.Status);
        Assert.Empty(events.Calls);
    }

    [Fact]
    public async Task A_failure_in_the_attachment_layer_still_answers_the_completed_delete()
    {
        var events = new RecordedEvents { Fail = true };
        var after = new RecordedEvents();
        var result = await Service(events, after).SubmitAsync(Form(Resource(deleteStatus: 204)), "7", Submission(), FormOperation.Delete, Context(), () => null, default);
        Assert.Equal(204, result.Status);
        // A later listener is still told.
        Assert.Single(after.Calls);
    }

    [Fact]
    public async Task Without_the_attachment_layer_a_delete_works_as_before()
    {
        var service = new FormSubmissionService([], null!, [], NullLoggerFactory.Instance, Conditions());
        Assert.Equal(204, (await service.SubmitAsync(Form(Resource(deleteStatus: 204)), "7", Submission(), FormOperation.Delete, Context(), () => null, default)).Status);
    }

    // The delete path reads no lists of values, so the choices service is not needed.
    private static FormSubmissionService Service(params IAttachmentRecordEvents[] events)
        => new([], null!, [], NullLoggerFactory.Instance, Conditions(), null, events);

    private static FormSubmission Submission() => new("1", null, JsonSerializer.SerializeToElement(new { }), Guid.NewGuid().ToString());

    private static FormExecutionContext Context() => new(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "10")], "Identity.Application")),
        Guid.NewGuid(), Guid.NewGuid(), "1");

    internal static BlockConditions Conditions()
    {
        var users = TestStubs.Stub<IDataSourceUserResolver>((m, _) => m.Name == nameof(IDataSourceUserResolver.ResolveAsync)
            ? Task.FromResult<DataSourceUser?>(new("10", null, "member", "member@example.invalid", [], IsBackOfficeUser: false)) : null);
        var groups = TestStubs.Stub<IMemberGroupService>((m, _) => m.Name == nameof(IMemberGroupService.GetAllAsync)
            ? Task.FromResult<IEnumerable<IMemberGroup>>([]) : null);
        var http = TestStubs.Stub<IHttpContextAccessor>((m, _) => m.Name == "get_HttpContext" ? new DefaultHttpContext() : null);
        return new BlockConditions(users, groups, [], http);
    }

    private static IFormResource Resource(int deleteStatus)
    {
        var record = new FormRecord("7", null, new Dictionary<string, object?> { ["notes"] = "hi" }, new(Update: true, Delete: true));
        FormField[] fields = [new("notes", "Notes", "text")];
        return TestStubs.Stub<IFormResource>((m, _) => m.Name switch {
            "get_Alias" => "test.resource",
            "get_ContractVersion" => "1",
            "get_Fields" => (IReadOnlyList<FormField>)fields,
            nameof(IFormResource.LoadAsync) => Task.FromResult(FormResult.Ok(record)),
            nameof(IFormResource.DeleteAsync) => Task.FromResult(new FormResult(deleteStatus)),
            _ => null,
        });
    }

    internal static FormDefinition Form(IFormResource resource)
    {
        var notes = new BlockGridItem(Guid.NewGuid(), Element("appText", ("field", "notes")), null, null);
        var form = new BlockGridItem(Guid.NewGuid(), Element("appForm"), null, null) { Areas = [new BlockGridArea(new List<BlockGridItem> { notes }, "fields", 1, 12)] };
        return new FormDefinition(Page(), form, Element("appFormInterface"), resource, [notes]);
    }

    private static IPublishedElement Element(string alias, params (string Alias, object? Value)[] properties)
    {
        var map = properties.ToDictionary(p => p.Alias, p => p.Value, StringComparer.OrdinalIgnoreCase);
        var type = TestStubs.Stub<IPublishedContentType>((m, _) => m.Name switch {
            "get_Alias" => alias,
            "get_PropertyTypes" => Array.Empty<IPublishedPropertyType>(),
            _ => null,
        });
        return TestStubs.Stub<IPublishedElement>((m, args) => m.Name switch {
            "get_ContentType" => type,
            "get_Key" => Guid.NewGuid(),
            nameof(IPublishedElement.GetProperty) => map.TryGetValue((string)args![0]!, out var value) ? Property((string)args[0]!, value) : null,
            _ => null,
        });
    }

    private static IPublishedProperty Property(string alias, object? value) => TestStubs.Stub<IPublishedProperty>((m, _) => m.Name switch {
        "get_Alias" => alias,
        nameof(IPublishedProperty.HasValue) => value is not null,
        nameof(IPublishedProperty.GetValue) => value,
        nameof(IPublishedProperty.GetSourceValue) => value,
        _ => null,
    });

    private static IPublishedContent Page()
    {
        var type = TestStubs.Stub<IPublishedContentType>((m, _) => m.Name switch {
            "get_Alias" => "page",
            "get_PropertyTypes" => Array.Empty<IPublishedPropertyType>(),
            _ => null,
        });
        return TestStubs.Stub<IPublishedContent>((m, _) => m.Name switch {
            "get_ContentType" => type,
            "get_Key" => Guid.NewGuid(),
            "get_UpdateDate" => new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            "get_Cultures" => new Dictionary<string, PublishedCultureInfo>(),
            _ => null,
        });
    }

    private sealed class RecordedEvents : IAttachmentRecordEvents
    {
        public bool Fail { get; init; }
        public List<(string, string, string)> Calls { get; } = [];

        public Task RecordCreatedAsync(IFormResource resource, string key, CancellationToken ct)
        {
            Calls.Add(("created", resource.Alias, key));
            return Task.CompletedTask;
        }

        public Task RecordDeletedAsync(IFormResource resource, string key, CancellationToken ct)
        {
            Calls.Add(("deleted", resource.Alias, key));
            return Fail ? throw new InvalidOperationException("The store is down.") : Task.CompletedTask;
        }
    }
}
