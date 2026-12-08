using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Admin.Customers;
using NorthStar.Application.Admin.Dashboard;
using NorthStar.Application.Admin.Reports;
using NorthStar.Application.Common;

namespace NorthStar.Application.Admin;

public sealed class StoreReportingOptions
{
    public const string SectionName = "Store";
    public string Currency { get; init; } = "USD";
    public string TimeZoneId { get; init; } = "UTC";
}

public static class DependencyInjection
{
    public static IServiceCollection AddAdminApplication(this IServiceCollection services, StoreReportingOptions? options = null)
    {
        services.AddSingleton(options ?? new StoreReportingOptions());
        services.AddMediatR(config => config.RegisterServicesFromAssembly(typeof(DependencyInjection).Assembly));
        services.AddApplicationValidationBehavior();
        services.AddScoped<IAdminDashboardService, AdminDashboardService>();
        services.AddScoped<IAdminCustomersService, AdminCustomersService>();
        services.AddScoped<IAdminReportsService, AdminReportsService>();
        return services;
    }
}
