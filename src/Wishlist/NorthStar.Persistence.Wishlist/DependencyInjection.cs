using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Wishlist.Abstractions;
using NorthStar.Application.Wishlist.Contracts;
using NorthStar.Persistence.Wishlist.Application;

namespace NorthStar.Persistence.Wishlist;

public static class DependencyInjection
{
    public static IServiceCollection AddWishlistPersistence(this IServiceCollection services, string connectionString,
        Action<SqlServerDbContextOptionsBuilder> configureSqlServer)
    {
        services.AddDbContext<WishlistDbContext>(options => options.UseSqlServer(connectionString, configureSqlServer));
        services.AddScoped<IWishlistRepository, WishlistRepository>();
        services.AddScoped<IWishlistUnitOfWork, WishlistUnitOfWork>();
        services.AddScoped<IWishlistInsightsService, WishlistInsightsService>();
        return services;
    }
}
