using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Cart.Abstractions;
using NorthStar.Persistence.Cart.Application;

namespace NorthStar.Persistence.Cart;

public static class DependencyInjection
{
    public static IServiceCollection AddCartPersistence(this IServiceCollection services, string connectionString,
        Action<SqlServerDbContextOptionsBuilder> configureSqlServer)
    {
        services.AddDbContext<CartDbContext>(options => options.UseSqlServer(connectionString, configureSqlServer));
        services.AddScoped<ICartRepository, CartRepository>();
        services.AddScoped<ICartUnitOfWork, CartUnitOfWork>();
        return services;
    }
}
