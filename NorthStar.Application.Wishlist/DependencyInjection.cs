using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Wishlist.Commands;

namespace NorthStar.Application.Wishlist;

public static class DependencyInjection
{
    public static IServiceCollection AddWishlistApplication(this IServiceCollection services,
        int maxItems = WishlistOptions.DefaultMaxItems)
    {
        if (maxItems <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxItems), "Wishlist:MaxItems must be a positive integer.");

        services.TryAddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton(new WishlistOptions(maxItems));
        services.AddMediatR(configuration =>
        {
            configuration.RegisterServicesFromAssemblyContaining<AddWishlistItem>();
            configuration.AddOpenBehavior(typeof(ValidationBehavior<,>));
        });
        services.AddValidatorsFromAssemblyContaining<AddWishlistItemValidator>();
        return services;
    }
}

public sealed record WishlistOptions(int MaxItems)
{
    public const int DefaultMaxItems = 500;
}
