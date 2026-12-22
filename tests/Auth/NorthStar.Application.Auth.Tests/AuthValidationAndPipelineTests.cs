using MediatR;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Auth.Abstractions;
using NorthStar.Application.Auth.Commands;
using NorthStar.Application.Auth.Queries;
using NorthStar.Application.Common;
using Xunit;

namespace NorthStar.Application.Auth.Tests;

public sealed class AuthValidationAndPipelineTests
{
    private const string ValidEmail = "user@example.test";
    private const string ValidPassword = "Strong-password-123!";
    private const string ValidUserId = "user-123";

    [Theory]
    [InlineData("", ValidPassword, "Email")]
    [InlineData("not-an-email", ValidPassword, "Email")]
    [InlineData(ValidEmail, "", "Password")]
    public async Task Login_validator_rejects_invalid_inputs(string email, string password, string expectedField)
    {
        var result = await new LoginValidator().ValidateAsync(new LoginCommand(email, password));
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == expectedField);
    }

    [Fact]
    public async Task Login_validator_rejects_oversized_password_and_accepts_valid_command()
    {
        var oversized = await new LoginValidator().ValidateAsync(new LoginCommand(ValidEmail, new string('a', 129)));
        Assert.False(oversized.IsValid);
        Assert.Contains(oversized.Errors, e => e.PropertyName == "Password");

        var valid = await new LoginValidator().ValidateAsync(new LoginCommand(ValidEmail, ValidPassword));
        Assert.True(valid.IsValid);
    }

    [Fact]
    public async Task Refresh_and_logout_validators_enforce_required_fields_and_length_limits()
    {
        Assert.False((await new RefreshTokenValidator().ValidateAsync(new RefreshTokenCommand(""))).IsValid);
        Assert.False((await new RefreshTokenValidator().ValidateAsync(new RefreshTokenCommand(new string('t', 513)))).IsValid);
        Assert.True((await new RefreshTokenValidator().ValidateAsync(new RefreshTokenCommand("valid-token"))).IsValid);

        Assert.False((await new LogoutValidator().ValidateAsync(new LogoutCommand("", "token"))).IsValid);
        Assert.False((await new LogoutValidator().ValidateAsync(new LogoutCommand(ValidUserId, ""))).IsValid);
        Assert.True((await new LogoutValidator().ValidateAsync(new LogoutCommand(ValidUserId, "token"))).IsValid);

        Assert.False((await new LogoutAllValidator().ValidateAsync(new LogoutAllCommand(""))).IsValid);
        Assert.False((await new LogoutAllValidator().ValidateAsync(new LogoutAllCommand(new string('u', 129)))).IsValid);
        Assert.True((await new LogoutAllValidator().ValidateAsync(new LogoutAllCommand(ValidUserId))).IsValid);
    }

    [Fact]
    public async Task Password_management_validators_enforce_required_fields_and_bounds()
    {
        Assert.False((await new ChangePasswordValidator().ValidateAsync(new ChangePasswordCommand("", ValidPassword, ValidPassword))).IsValid);
        Assert.False((await new ChangePasswordValidator().ValidateAsync(new ChangePasswordCommand(ValidUserId, "", ValidPassword))).IsValid);
        Assert.False((await new ChangePasswordValidator().ValidateAsync(new ChangePasswordCommand(ValidUserId, ValidPassword, ""))).IsValid);
        Assert.True((await new ChangePasswordValidator().ValidateAsync(new ChangePasswordCommand(ValidUserId, ValidPassword, "Another-123!"))).IsValid);

        Assert.False((await new ForgotPasswordValidator().ValidateAsync(new ForgotPasswordCommand("bad-email"))).IsValid);
        Assert.True((await new ForgotPasswordValidator().ValidateAsync(new ForgotPasswordCommand(ValidEmail))).IsValid);

        Assert.False((await new ResetPasswordValidator().ValidateAsync(new ResetPasswordCommand("bad-email", "code", ValidPassword))).IsValid);
        Assert.False((await new ResetPasswordValidator().ValidateAsync(new ResetPasswordCommand(ValidEmail, "", ValidPassword))).IsValid);
        Assert.False((await new ResetPasswordValidator().ValidateAsync(new ResetPasswordCommand(ValidEmail, new string('c', 4097), ValidPassword))).IsValid);
        Assert.False((await new ResetPasswordValidator().ValidateAsync(new ResetPasswordCommand(ValidEmail, "code", ""))).IsValid);
        Assert.True((await new ResetPasswordValidator().ValidateAsync(new ResetPasswordCommand(ValidEmail, "code", ValidPassword))).IsValid);
    }

    [Fact]
    public async Task OAuth_role_and_user_query_validators_enforce_rules()
    {
        Assert.False((await new OAuthLoginValidator().ValidateAsync(new OAuthLoginCommand("Google", "", "https://app.test"))).IsValid);
        Assert.False((await new OAuthLoginValidator().ValidateAsync(new OAuthLoginCommand("Google", new string('x', 4097), "https://app.test"))).IsValid);
        Assert.True((await new OAuthLoginValidator().ValidateAsync(new OAuthLoginCommand("Google", "valid-code", "https://app.test"))).IsValid);

        Assert.False((await new AssignRoleValidator().ValidateAsync(new AssignRoleCommand("", ValidUserId, AuthRoles.Admin))).IsValid);
        Assert.False((await new AssignRoleValidator().ValidateAsync(new AssignRoleCommand(ValidUserId, "", AuthRoles.Admin))).IsValid);
        Assert.False((await new AssignRoleValidator().ValidateAsync(new AssignRoleCommand(ValidUserId, ValidUserId, ""))).IsValid);
        Assert.False((await new AssignRoleValidator().ValidateAsync(new AssignRoleCommand(ValidUserId, ValidUserId, new string('r', 257)))).IsValid);
        Assert.True((await new AssignRoleValidator().ValidateAsync(new AssignRoleCommand(ValidUserId, ValidUserId, AuthRoles.Admin))).IsValid);

        Assert.False((await new GetCurrentUserValidator().ValidateAsync(new GetCurrentUserQuery(""))).IsValid);
        Assert.True((await new GetCurrentUserValidator().ValidateAsync(new GetCurrentUserQuery(ValidUserId))).IsValid);

        Assert.False((await new GetUserByIdValidator().ValidateAsync(new GetUserByIdQuery("", ValidUserId))).IsValid);
        Assert.False((await new GetUserByIdValidator().ValidateAsync(new GetUserByIdQuery(ValidUserId, ""))).IsValid);
        Assert.True((await new GetUserByIdValidator().ValidateAsync(new GetUserByIdQuery(ValidUserId, ValidUserId))).IsValid);
    }

    [Fact]
    public void AddAuthApplication_registers_mediatr_validation_pipeline_and_validators()
    {
        var services = new ServiceCollection();
        services.AddAuthApplication();

        Assert.Contains(services, d => d.ServiceType == typeof(ISender));
        Assert.Contains(services, d => d.ServiceType == typeof(IPipelineBehavior<,>));
        Assert.Contains(services, d => d.ImplementationType == typeof(RegisterUserValidator));
        Assert.Contains(services, d => d.ImplementationType == typeof(LoginValidator));
        Assert.Contains(services, d => d.ImplementationType == typeof(RefreshTokenValidator));
        Assert.Contains(services, d => d.ImplementationType == typeof(LogoutAllValidator));
        Assert.Contains(services, d => d.ImplementationType == typeof(OAuthLoginValidator));

        IValidatedRequest request = new RegisterUserCommand(ValidEmail, ValidPassword);
        Assert.Equal("auth.validation", request.ValidationErrorCode);
    }
}
