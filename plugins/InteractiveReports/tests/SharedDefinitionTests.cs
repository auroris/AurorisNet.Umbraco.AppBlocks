using AurorisNet.AppBlocks.Databases;
using AurorisNet.AppBlocks.InteractiveReports.Blocks;
using AurorisNet.AppBlocks.InteractiveReports.DataSources;
using AurorisNet.AppBlocks.InteractiveReports.Reports;
using InteractiveReport.Core.Definitions;
using InteractiveReport.Core.Model;
using InteractiveReport.Core.SavedReports;
using Microsoft.Extensions.DependencyInjection;

namespace AurorisNet.AppBlocks.InteractiveReports.Tests;

/// <summary>What every request shares: cached report definitions, and the stores a site registered, which keep the lifetime it gave them.</summary>
public sealed class SharedDefinitionTests
{
    [Fact]
    public void A_configured_reports_authorization_reaches_a_copy_and_leaves_the_cached_definition_alone()
    {
        var cached = new PublishedReport(Guid.NewGuid(), "orders",
            new ReportDefinition { Name = "orders", Title = "Orders", Connection = "Business", Sql = "SELECT ID FROM ORDERS" }, null, "7");
        var seed = new ReportDefinition { Authorization = new() { Policy = "built-in-administrators" } };

        var copy = PublishedReportCatalog.WithAuthorizationOf(cached, seed);

        Assert.Null(cached.Definition.Authorization);
        Assert.NotSame(cached.Definition, copy.Definition);
        Assert.Equal("built-in-administrators", copy.Definition.Authorization?.Policy);
        Assert.Equal((cached.Key, cached.Alias, cached.DataSource, cached.MemberGroups), (copy.Key, copy.Alias, copy.DataSource, copy.MemberGroups));
        Assert.Equal(("orders", "Orders", "Business", "SELECT ID FROM ORDERS"), (copy.Definition.Name, copy.Definition.Title, copy.Definition.Connection, copy.Definition.Sql));
    }

    [Theory]
    [InlineData(ServiceLifetime.Singleton)]
    [InlineData(ServiceLifetime.Scoped)]
    [InlineData(ServiceLifetime.Transient)]
    public void The_stores_AppBlocks_wraps_keep_the_lifetime_they_were_registered_with(ServiceLifetime lifetime)
    {
        IServiceCollection services = new ServiceCollection();
        services.Add(new ServiceDescriptor(typeof(ISavedReportStore), _ => null!, lifetime));
        services.Add(new ServiceDescriptor(typeof(IReportDefinitionStore), _ => null!, lifetime));

        InteractiveReportsExtensions.WrapSavedReportStore(services);
        InteractiveReportsExtensions.WrapReportDefinitionStore(services);

        Assert.Equal(lifetime, Assert.Single(services, d => d.ServiceType == typeof(SavedViewStore)).Lifetime);
        Assert.Equal(lifetime, Assert.Single(services, d => d.ServiceType == typeof(ISavedReportStore)).Lifetime);
        Assert.Equal(lifetime, Assert.Single(services, d => d.ServiceType == typeof(ConfiguredReportStore)).Lifetime);
        // What is known about the table is the site's, however often a store is made.
        Assert.Equal(ServiceLifetime.Singleton, Assert.Single(services, d => d.ServiceType == typeof(SavedViewReadiness)).Lifetime);
        // The setup screen reads the store, so it lives no longer than the store.
        var setup = Assert.Single(services, d => d.ServiceType == typeof(IDatabaseSetupFeature));
        Assert.Equal(typeof(SavedViewsDatabaseSetup), setup.ImplementationType);
        Assert.Equal(lifetime == ServiceLifetime.Singleton ? ServiceLifetime.Singleton : ServiceLifetime.Scoped, setup.Lifetime);
        Assert.Equal(ServiceLifetime.Scoped, Assert.Single(services, d => d.ServiceType == typeof(IReportDefinitionStore)).Lifetime);
    }
}
