using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Cart.Commands;
using NorthStar.Application.Cart.Contracts;

namespace NorthStar.Application.Cart;

public static class DependencyInjection
{
    public static IServiceCollection AddCartApplication(this IServiceCollection services)
    {
        services.TryAddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddMediatR(configuration =>
        {
            configuration.RegisterServicesFromAssemblyContaining<AddCartItem>();
            configuration.AddOpenBehavior(typeof(ValidationBehavior<,>));
        });
        services.AddValidatorsFromAssemblyContaining<AddCartItemValidator>();
        services.AddScoped<CartCommandExecutor>();
        services.AddScoped<ICartCheckoutService, CartCheckoutService>();
        return services;
    }
}
