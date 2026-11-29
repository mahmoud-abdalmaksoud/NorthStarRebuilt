using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Cart.Commands;
using NorthStar.Application.Cart.Contracts;

namespace NorthStar.Application.Cart;

public static class DependencyInjection
{
    public static IServiceCollection AddCartApplication(this IServiceCollection services)
    {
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
