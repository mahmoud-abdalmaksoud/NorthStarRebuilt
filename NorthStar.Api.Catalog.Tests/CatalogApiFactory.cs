using MediatR;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using NorthStarRebuilt;

namespace NorthStar.Api.Catalog.Tests;

internal sealed class CatalogApiFactory(
    string connectionString = "Server=unused;Database=CatalogTransportTests;Integrated Security=True;TrustServerCertificate=True",
    RecordingSender? sender = null, string environment = "Production") : WebApplicationFactory<Program>
{
    protected override IHost CreateHost(IHostBuilder builder)
    {
        // Host configuration is forwarded to CreateBuilder(args) before Program reads the connection.
        builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:Catalog"] = connectionString,
                [HostDefaults.EnvironmentKey] = environment
            }));
        return base.CreateHost(builder);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        if (sender is not null)
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ISender>();
                services.AddSingleton<ISender>(sender);
            });
    }
}
