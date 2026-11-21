using Microsoft.Extensions.DependencyInjection;
using NorthStar.Api.Auth.Controllers;

namespace NorthStar.Api.Auth;

public static class DependencyInjection
{
    public static IMvcBuilder AddAuthApi(this IMvcBuilder builder) =>
        builder.AddApplicationPart(typeof(AuthController).Assembly);
}
