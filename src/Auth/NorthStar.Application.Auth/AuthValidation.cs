using FluentValidation;

namespace NorthStar.Application.Auth;

internal static class AuthValidation
{
    internal static void Email<T>(this IRuleBuilder<T, string> rule) => rule.NotEmpty().MaximumLength(256).EmailAddress();
    internal static void NewPassword<T>(this IRuleBuilder<T, string> rule) => rule.NotEmpty().MaximumLength(128);
    internal static void UserId<T>(this IRuleBuilder<T, string> rule) => rule.NotEmpty().MaximumLength(128);
    internal static void RefreshToken<T>(this IRuleBuilder<T, string> rule) => rule.NotEmpty().MaximumLength(512);
}
