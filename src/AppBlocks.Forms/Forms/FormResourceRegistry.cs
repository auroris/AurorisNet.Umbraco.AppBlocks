using System.Security.Claims;
using AurorisNet.AppBlocks.Blocks;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.Forms;

/// <summary>The check AppBlocks makes for <see cref="IFormResource.RequireMember"/> wherever it calls a form class for a caller.</summary>
public static class FormResourceAccess
{
    /// <summary>The status that refuses <paramref name="caller"/>: 401 with no account, 403 for an account with no Member identity; null when the class may be called.</summary>
    public static int? Refusal(IFormResource resource, ClaimsPrincipal caller)
    {
        if (!resource.RequireMember) return null;
        if (!caller.Identities.Any(identity => identity.IsAuthenticated)) return 401;
        return Authentication.ApplicationAccessPolicy.MemberIdentity(caller) is null ? 403 : null;
    }
}

/// <summary>
/// Resources available to forms, record owners and tabular forms, by alias. C# resources come first and keep their alias when a provider
/// offers the same one: code is the authority, and publishing a data source with a taken alias is refused.
/// Classes compiled into the site come before classes compiled from the C# folder (<see cref="Code.ICompiledTypes"/>), which keep only an alias still free.
/// Provider resources are read on first use, so a request that only needs a C# resource never reads content.
/// </summary>
public sealed class FormResourceRegistry(IEnumerable<IFormResource> resources, IEnumerable<IFormResourceProvider> providers, Code.ICompiledTypes? compiled = null, ILogger<FormResourceRegistry>? logger = null,
    DataSources.PublishedDefinitionWarnings? warnings = null, IServiceProvider? services = null)
{
    // Resolve gates only when checking a form. A gate may itself depend on this request's resource registry.
    internal bool IsGuarded(FormDefinition form) => services?.GetServices<IFormSubmissionGate>().Any(gate => gate.Guards(form)) == true;
    internal PublishedFormBlocks Blocks { get; } = new(services?.GetService<IContentTypeService>());
    internal IEnumerable<IAppBlockPlugin> InstalledPlugins => services?.GetServices<IAppBlockPlugin>() ?? [];

    internal void LogResolution(Guid page, Guid block, DateTime updated, string reason)
    {
        if (warnings?.FirstFormFailure(page, block, updated) != false)
            logger?.LogWarning("Form {Block} on page {Page} could not be resolved: {Reason}", block, page, reason);
    }

    private Dictionary<string, IFormResource>? indexed;
    // Compiled classes are made on first use, not in the constructor, so one that takes this registry is given this instance.
    private Dictionary<string, IFormResource> Indexed => indexed ??= Index(resources, compiled);

    private static Dictionary<string, IFormResource> Index(IEnumerable<IFormResource> resources, Code.ICompiledTypes? compiled)
    {
        var index = resources.ToDictionary(r => r.Alias, StringComparer.Ordinal);
        foreach (var resource in compiled?.Create<IFormResource>() ?? [])
            if (!string.IsNullOrWhiteSpace(resource.Alias)) index.TryAdd(resource.Alias, resource);
        return index;
    }

    private IReadOnlyDictionary<string, IFormResource>? all;
    private Dictionary<Guid, IFormResource>? byKey;

    private Task? loading;
    public Task LoadAsync() => loading ??= LoadCoreAsync();
    public IReadOnlyDictionary<string, IFormResource> Resources => all ?? (providers.Any()
        ? throw new NotLoadedException(typeof(FormResourceRegistry)) : Indexed);
    /// <summary>The C# resources alone, registered and compiled, which need no content read; <see cref="Resources"/> adds the providers'.</summary>
    public IReadOnlyDictionary<string, IFormResource> RegisteredResources => Indexed;
    public IFormResource? Find(string selection)
    {
        if (AurorisNet.AppBlocks.Blocks.AppBlockValues.DocumentKey(selection) is { } key)
        {
            _ = Resources;
            if (byKey is not null && byKey.TryGetValue(key, out var found)) return found;
            foreach (var provider in providers)
                if (provider.FindByKey(key) is { } supplied) return supplied;
            return Indexed.Values.FirstOrDefault(resource => resource.ResourceKey == key);
        }
        return Indexed.GetValueOrDefault(selection) ?? Resources.GetValueOrDefault(selection);
    }

    public async Task<IFormResource?> FindAsync(string alias)
    {
        if (AurorisNet.AppBlocks.Blocks.AppBlockValues.DocumentKey(alias) is null && Indexed.TryGetValue(alias, out var resource)) return resource;
        await LoadAsync();
        return Find(alias);
    }

    private async Task LoadCoreAsync()
    {
        var merged = new Dictionary<string, IFormResource>(Indexed, StringComparer.Ordinal);
        var keys = new Dictionary<Guid, IFormResource>();
        foreach (var resource in Indexed.Values)
            if (resource.ResourceKey is { } key) keys.TryAdd(key, resource);
        foreach (var provider in providers)
            foreach (var resource in await provider.GetResourcesAsync())
            {
                merged.TryAdd(resource.Alias, resource);
                if (resource.ResourceKey is { } key) keys.TryAdd(key, resource);
            }
        byKey = keys;
        all = merged;
    }
}
