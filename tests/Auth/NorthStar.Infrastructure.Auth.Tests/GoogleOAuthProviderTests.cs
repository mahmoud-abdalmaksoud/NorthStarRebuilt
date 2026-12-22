using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using NorthStar.Application.Auth;
using NorthStar.Application.Auth.Abstractions;
using NorthStar.Infrastructure.Auth.OAuth;
using NorthStar.Infrastructure.Auth.Staff;
using Xunit;

namespace NorthStar.Infrastructure.Auth.Tests;

public sealed class GoogleOAuthProviderTests
{
    private const string ValidOrigin = "https://app.northstar.test";

    [Theory]
    [InlineData("", "", "", false, true)]
    [InlineData("client-id", "client-secret", "https://app.northstar.test", true, true)]
    [InlineData("client-id", "client-secret", "http://localhost:5173", true, true)]
    [InlineData("client-id", "client-secret", "http://127.0.0.1:3000", true, true)]
    [InlineData("client-id", "client-secret", "http://app.northstar.test", true, false)]
    [InlineData("client-id", "client-secret", "https://app.northstar.test/callback", true, false)]
    [InlineData("client-id", "client-secret", "https://user:pass@app.northstar.test", true, false)]
    [InlineData(" client-id", "client-secret", "https://app.northstar.test", true, false)]
    [InlineData("client-id", "", "https://app.northstar.test", true, false)]
    public void GoogleOAuthOptions_validates_credentials_and_origin_rules(
        string clientId, string clientSecret, string clientOrigin, bool expectedEnabled, bool expectedValid)
    {
        var options = new GoogleOAuthOptions
        {
            ClientId = clientId,
            ClientSecret = clientSecret,
            ClientOrigin = clientOrigin
        };

        Assert.Equal(expectedEnabled, options.IsEnabled);
        Assert.Equal(expectedValid, options.IsValid());
    }

    [Fact]
    public async Task VerifyAsync_returns_unavailable_when_provider_is_disabled()
    {
        var called = false;
        var provider = CreateProvider(
            new GoogleOAuthOptions(),
            (_, _) =>
            {
                called = true;
                throw new InvalidOperationException("Must not call HTTP when disabled.");
            });

        var result = await provider.VerifyAsync("code", ValidOrigin, CancellationToken.None);

        Assert.False(called);
        Assert.Equal(AuthErrors.OAuthUnavailable, SingleError(result));
    }

    [Fact]
    public async Task VerifyAsync_returns_forbidden_on_origin_mismatch()
    {
        var provider = CreateProvider(
            EnabledOptions(),
            (_, _) => throw new InvalidOperationException("Must not call HTTP on origin mismatch."));

        var result = await provider.VerifyAsync("code", "https://evil.example.test", CancellationToken.None);

        Assert.Equal(AuthErrors.OAuthRequestForbidden, SingleError(result));
    }

    [Fact]
    public async Task VerifyAsync_exchanges_code_and_returns_verified_identity_on_success()
    {
        string? capturedForm = null;
        string? capturedAuthHeader = null;
        var provider = CreateProvider(EnabledOptions(), async (req, ct) =>
        {
            if (req.RequestUri!.AbsoluteUri == "https://oauth2.googleapis.com/token")
            {
                capturedForm = await req.Content!.ReadAsStringAsync(ct);
                return JsonResponse(HttpStatusCode.OK, """{"access_token":"google-access-token"}""");
            }

            if (req.RequestUri.AbsoluteUri == "https://openidconnect.googleapis.com/v1/userinfo")
            {
                capturedAuthHeader = req.Headers.Authorization?.ToString();
                return JsonResponse(HttpStatusCode.OK, """{"sub":"google-12345","email":"user@northstar.test","email_verified":true}""");
            }

            throw new InvalidOperationException($"Unexpected URI: {req.RequestUri}");
        });

        var result = await provider.VerifyAsync("auth-code-99", ValidOrigin, CancellationToken.None);

        Assert.Equal("Google", provider.Name);
        Assert.True(result.IsSuccess);
        Assert.Equal(new ExternalIdentity("google-12345", "user@northstar.test"), result.Value);
        Assert.Contains("grant_type=authorization_code", capturedForm);
        Assert.Contains("code=auth-code-99", capturedForm);
        Assert.Contains("client_id=client-id", capturedForm);
        Assert.Equal("Bearer google-access-token", capturedAuthHeader);
    }

    [Fact]
    public async Task VerifyAsync_maps_token_exchange_invalid_grant_and_upstream_errors()
    {
        var invalidGrant = CreateProvider(EnabledOptions(), (_, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""")));
        Assert.Equal(AuthErrors.InvalidOAuthCredentials, SingleError(await invalidGrant.VerifyAsync("code", ValidOrigin, CancellationToken.None)));

        var otherBadRequest = CreateProvider(EnabledOptions(), (_, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.BadRequest, """{"error":"invalid_client"}""")));
        Assert.Equal(AuthErrors.OAuthUnavailable, SingleError(await otherBadRequest.VerifyAsync("code", ValidOrigin, CancellationToken.None)));

        var serverError = CreateProvider(EnabledOptions(), (_, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.ServiceUnavailable, """{}""")));
        Assert.Equal(AuthErrors.OAuthUnavailable, SingleError(await serverError.VerifyAsync("code", ValidOrigin, CancellationToken.None)));

        var emptyAccessToken = CreateProvider(EnabledOptions(), (_, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.OK, """{"access_token":"   "}""")));
        Assert.Equal(AuthErrors.OAuthUnavailable, SingleError(await emptyAccessToken.VerifyAsync("code", ValidOrigin, CancellationToken.None)));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "auth.invalid_oauth_credentials")]
    [InlineData(HttpStatusCode.Forbidden, "auth.invalid_oauth_credentials")]
    [InlineData(HttpStatusCode.InternalServerError, "auth.oauth_unavailable")]
    public async Task VerifyAsync_maps_userinfo_http_failures(HttpStatusCode status, string expectedErrorCode)
    {
        var provider = CreateProvider(EnabledOptions(), (req, _) =>
        {
            if (req.RequestUri!.AbsoluteUri.Contains("token"))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, """{"access_token":"tok"}"""));
            return Task.FromResult(JsonResponse(status, """{}"""));
        });

        var result = await provider.VerifyAsync("code", ValidOrigin, CancellationToken.None);

        Assert.Equal(expectedErrorCode, SingleError(result).Code);
    }

    [Theory]
    [InlineData("""{"sub":"123","email":"user@northstar.test","email_verified":false}""")]
    [InlineData("""{"sub":"","email":"user@northstar.test","email_verified":true}""")]
    [InlineData("""{"sub":"bad sub","email":"user@northstar.test","email_verified":true}""")]
    [InlineData("""{"sub":"bad\u0001sub","email":"user@northstar.test","email_verified":true}""")]
    [InlineData("""{"sub":"123","email":"not-an-email","email_verified":true}""")]
    [InlineData("""{"sub":"123","email":"user @northstar.test","email_verified":true}""")]
    public async Task VerifyAsync_rejects_unverified_or_malformed_userinfo_claims(string userInfoJson)
    {
        var provider = CreateProvider(EnabledOptions(), (req, _) =>
        {
            if (req.RequestUri!.AbsoluteUri.Contains("token"))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, """{"access_token":"tok"}"""));
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, userInfoJson));
        });

        var result = await provider.VerifyAsync("code", ValidOrigin, CancellationToken.None);

        Assert.Equal(AuthErrors.InvalidOAuthCredentials, SingleError(result));
    }

    [Fact]
    public async Task VerifyAsync_handles_transport_json_and_timeout_exceptions_but_propagates_caller_cancellation()
    {
        var httpFailure = CreateProvider(EnabledOptions(), (_, _) => throw new HttpRequestException("network down"));
        Assert.Equal(AuthErrors.OAuthUnavailable, SingleError(await httpFailure.VerifyAsync("code", ValidOrigin, CancellationToken.None)));

        var badJson = CreateProvider(EnabledOptions(), (_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{not-json", Encoding.UTF8, "application/json")
            }));
        Assert.Equal(AuthErrors.OAuthUnavailable, SingleError(await badJson.VerifyAsync("code", ValidOrigin, CancellationToken.None)));

        var timeout = CreateProvider(EnabledOptions(), (_, _) => throw new TaskCanceledException("HttpClient timeout"));
        Assert.Equal(AuthErrors.OAuthUnavailable, SingleError(await timeout.VerifyAsync("code", ValidOrigin, CancellationToken.None)));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var callerCanceled = CreateProvider(EnabledOptions(), (_, ct) => Task.FromCanceled<HttpResponseMessage>(ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => callerCanceled.VerifyAsync("code", ValidOrigin, cts.Token));
    }

    [Fact]
    public async Task Unavailable_email_senders_report_unconfigured_state()
    {
        var resetSender = new UnavailablePasswordResetEmailSender();
        Assert.False(resetSender.IsConfigured);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            resetSender.QueueAsync(new PasswordResetMessage("user@northstar.test", "code"), CancellationToken.None));

        var inviteSender = new UnavailableStaffInvitationEmailSender();
        Assert.False(inviteSender.IsConfigured);
        await inviteSender.SendInvitationAsync("staff@northstar.test", "Staff", "tok", DateTimeOffset.UtcNow.AddHours(1));
    }

    private static GoogleOAuthOptions EnabledOptions() => new()
    {
        ClientId = "client-id",
        ClientSecret = "client-secret",
        ClientOrigin = ValidOrigin
    };

    private static GoogleOAuthProvider CreateProvider(
        GoogleOAuthOptions options,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) =>
        new(new HttpClient(new StubHttpMessageHandler(handler)), Options.Create(options));

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static NorthStar.Application.Common.Error SingleError<T>(NorthStar.Application.Common.Result<T> result)
    {
        Assert.False(result.IsSuccess);
        return Assert.Single(result.Errors);
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }
}
