using Microsoft.Extensions.DependencyInjection;
using NorthStar.Api.Wishlist.Controllers;

namespace NorthStar.Api.Wishlist;

public static class DependencyInjection
{
    public static IMvcBuilder AddWishlistApi(this IMvcBuilder builder) =>
        builder.AddApplicationPart(typeof(WishlistController).Assembly);
}
