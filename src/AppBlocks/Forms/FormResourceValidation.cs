using AurorisNet.AppBlocks.DataSources;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Services;

namespace AurorisNet.AppBlocks.Forms;

internal sealed class FormResourceValidation(IServiceScopeFactory scopes, IRuntimeState? runtime = null) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (runtime is not null && runtime.Level != RuntimeLevel.Run) return Task.CompletedTask;
        using var scope = scopes.CreateScope();
        var aliases = new Dictionary<string, Type>(StringComparer.Ordinal);
        var keys = new Dictionary<Guid, string>();
        var problems = new List<string>();
        foreach (var form in scope.ServiceProvider.GetServices<IFormResource>())
        {
            var type = form.GetType();
            if (string.IsNullOrWhiteSpace(form.Alias)) problems.Add($"{type.FullName} requires a form alias.");
            else if (!aliases.TryAdd(form.Alias, type)) problems.Add($"Form alias '{form.Alias}' is registered by {aliases[form.Alias].FullName} and {type.FullName}.");
            if (form.ResourceKey is { } key && !keys.TryAdd(key, form.Alias))
                problems.Add($"Form key '{key}' is registered by both '{keys[key]}' and '{form.Alias}'.");
            foreach (var field in form.Fields)
                if (!FieldKinds.All.Contains(field.Kind, StringComparer.Ordinal))
                    problems.Add($"{type.FullName}, form '{form.Alias}', field '{field.Key}' has unknown kind '{field.Kind}'. Expected one of {string.Join(", ", FieldKinds.All)}.");
        }
        if (problems.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, problems));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
