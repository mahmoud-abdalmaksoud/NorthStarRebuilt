using Microsoft.Extensions.DependencyInjection;
using NorthStar.Api.Inventory.Controllers;

namespace NorthStar.Api.Inventory;

public static class DependencyInjection
{
    public static IMvcBuilder AddInventoryApi(this IMvcBuilder builder) =>
        builder.AddApplicationPart(typeof(InventoryController).Assembly);
}
