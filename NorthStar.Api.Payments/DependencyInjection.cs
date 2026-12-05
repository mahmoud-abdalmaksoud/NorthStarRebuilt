using Microsoft.Extensions.DependencyInjection;
using NorthStar.Api.Payments.Controllers;

namespace NorthStar.Api.Payments;

public static class DependencyInjection
{
    public static IMvcBuilder AddPaymentsApi(this IMvcBuilder builder) =>
        builder.AddApplicationPart(typeof(PaymentsController).Assembly);
}
