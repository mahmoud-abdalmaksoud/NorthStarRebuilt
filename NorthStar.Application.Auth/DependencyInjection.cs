using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Auth.Commands;

namespace NorthStar.Application.Auth;

public static class DependencyInjection
{
    public static IServiceCollection AddAuthApplication(this IServiceCollection services)
    {
        services.AddMediatR(configuration =>
        {
            configuration.RegisterServicesFromAssemblyContaining<RegisterUserCommand>();
            configuration.AddOpenBehavior(typeof(ValidationBehavior<,>));
        });
        services.AddValidatorsFromAssemblyContaining<RegisterUserValidator>();
        return services;
    }
}
