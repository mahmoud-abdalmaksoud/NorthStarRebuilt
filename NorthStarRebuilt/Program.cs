using NorthStar.Infrastructure.Caching;
using NorthStarRebuilt.Authentication;
using NorthStarRebuilt.HealthChecks;
using NorthStarRebuilt.Logging;
using NorthStarRebuilt.Security;
using NorthStarRebuilt.Startup;
using Serilog;

namespace NorthStarRebuilt;

public class Program
{
    public static async Task Main(string[] args)
    {
        SerilogSetup.InitializeBootstrapLogger();

        try
        {
            var hostCommand = HostCommand.Parse(args);
            var builder = WebApplication.CreateBuilder(hostCommand.BuilderArgs);

            builder.WebHost.ConfigureKestrelSecurity(builder.Configuration);

            builder.Services
                .AddApplicationLogging(builder.Configuration, builder.Environment)
                .AddNorthStarModules(builder.Configuration, builder.Environment)
                .AddNorthStarCaching(builder.Configuration, builder.Environment)
                .AddApiHealthChecks()
                .AddApiAuthentication(builder.Configuration)
                .AddApiSecurity(builder.Configuration, builder.Environment)
                .AddNorthStarWebApi(builder.Configuration)
                .AddOpenApiDocumentation();

            await using var app = builder.Build();

            if (await hostCommand.TryExecuteAsync(app))
                return;

            app.UseNorthStarMiddleware();
            app.MapNorthStarEndpoints();

            var startupLogger = app.Services.GetRequiredService<ILogger<Program>>();
            app.ValidateProductionSecurityStartup(startupLogger);
            startupLogger.LogInformation(
                "NorthStar API host initialized in {Environment} environment.",
                app.Environment.EnvironmentName);

            await app.RunAsync();
        }
        catch (Exception ex) when (ex is not HostAbortedException)
        {
            Log.Fatal(ex, "NorthStar API host terminated unexpectedly.");
            throw;
        }
        finally
        {
            await Log.CloseAndFlushAsync();
        }
    }
}
