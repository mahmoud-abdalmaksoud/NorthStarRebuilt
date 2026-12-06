using System.Net.Http.Headers;
using System.Security.Cryptography;
using MediatR;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using NorthStar.Application.Auth;
using NorthStar.Application.Auth.Abstractions;
using NorthStarRebuilt;

namespace NorthStar.Api.Catalog.Tests;

internal sealed class CatalogApiFactory(
    string connectionString = "Server=unused;Database=CatalogTransportTests;Integrated Security=True;TrustServerCertificate=True",
    RecordingSender? sender = null, string environment = "Production") : WebApplicationFactory<Program>
{
    internal const string JwtIssuer = "NorthStar.Test.Api";
    internal const string JwtAudience = "NorthStar.Test.Client";
    internal string JwtSecretKey { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    internal HttpClient CreateAdminClient()
    {
        var client = CreateClient();
        var issuer = Services.GetRequiredService<IAccessTokenIssuer>();
        var access = issuer.Issue("catalog-test-admin", "admin@example.test", [AuthRoles.Admin]);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access.Token);
        return client;
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        // Host configuration is forwarded to CreateBuilder(args) before Program reads the connection.
        builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:Catalog"] = connectionString,
                [HostDefaults.EnvironmentKey] = environment,
                ["Payments:Provider"] = "Simulated"
            }));
        return base.CreateHost(builder);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Jwt:Issuer"] = JwtIssuer,
                ["Jwt:Audience"] = JwtAudience,
                ["Jwt:SecretKey"] = JwtSecretKey,
                ["Jwt:AccessTokenExpirationMinutes"] = "15",
                ["Payments:Provider"] = "Simulated"
            }));
        if (sender is not null)
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ISender>();
                services.AddSingleton<ISender>(sender);
            });
    }
}
