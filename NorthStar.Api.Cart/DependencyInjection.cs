using Microsoft.Extensions.DependencyInjection;
using NorthStar.Api.Cart.Controllers;

namespace NorthStar.Api.Cart;

public static class DependencyInjection
{
    public static IMvcBuilder AddCartApi(this IMvcBuilder builder) =>
        builder.AddApplicationPart(typeof(CartController).Assembly);
}
