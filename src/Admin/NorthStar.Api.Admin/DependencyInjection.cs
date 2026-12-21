using Microsoft.Extensions.DependencyInjection;

namespace NorthStar.Api.Admin;

public static class DependencyInjection
{
    public static IMvcBuilder AddAdminApi(this IMvcBuilder builder) =>
        builder.AddApplicationPart(typeof(DependencyInjection).Assembly);
}
