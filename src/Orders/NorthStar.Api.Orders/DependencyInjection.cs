using Microsoft.Extensions.DependencyInjection;
using NorthStar.Api.Orders.Controllers;

namespace NorthStar.Api.Orders;

public static class DependencyInjection
{
    public static IMvcBuilder AddOrdersApi(this IMvcBuilder builder) =>
        builder.AddApplicationPart(typeof(OrdersController).Assembly);
}
