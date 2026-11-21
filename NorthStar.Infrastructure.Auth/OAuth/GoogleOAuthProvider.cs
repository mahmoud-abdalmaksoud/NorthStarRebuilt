using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using NorthStar.Application.Auth;
using NorthStar.Application.Auth.Abstractions;
using NorthStar.Application.Common;

namespace NorthStar.Infrastructure.Auth.OAuth;

internal sealed class GoogleOAuthProvider(HttpClient client, IOptions<GoogleOAuthOptions> options) : IExternalOAuthProvider
{
    private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private const string UserInfoEndpoint = "https://openidconnect.googleapis.com/v1/userinfo";
    private static readonly EmailAddressAttribute EmailAddress = new();

    public string Name => "Google";

    public async Task<Result<ExternalIdentity>> VerifyAsync(string code, string origin, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (!settings.IsEnabled) return Result<ExternalIdentity>.Failure(AuthErrors.OAuthUnavailable);
        if (origin != settings.ClientOrigin) return Result<ExternalIdentity>.Failure(AuthErrors.OAuthRequestForbidden);

        try
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["client_id"] = settings.ClientId,
                ["client_secret"] = settings.ClientSecret,
                ["redirect_uri"] = settings.ClientOrigin
            });
            using var exchange = await client.PostAsync(TokenEndpoint, form, cancellationToken);
            if (!exchange.IsSuccessStatusCode)
            {
                if (exchange.StatusCode == HttpStatusCode.BadRequest &&
                    (await exchange.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken))?.Error == "invalid_grant")
                    return Result<ExternalIdentity>.Failure(AuthErrors.InvalidOAuthCredentials);

                return Result<ExternalIdentity>.Failure(AuthErrors.OAuthUnavailable);
            }

            var token = await exchange.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken);
            if (string.IsNullOrWhiteSpace(token?.AccessToken)) return Result<ExternalIdentity>.Failure(AuthErrors.OAuthUnavailable);

            using var request = new HttpRequestMessage(HttpMethod.Get, UserInfoEndpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
            using var userInfo = await client.SendAsync(request, cancellationToken);
            if (userInfo.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return Result<ExternalIdentity>.Failure(AuthErrors.InvalidOAuthCredentials);
            if (!userInfo.IsSuccessStatusCode) return Result<ExternalIdentity>.Failure(AuthErrors.OAuthUnavailable);

            var profile = await userInfo.Content.ReadFromJsonAsync<UserInfoResponse>(cancellationToken);
            if (profile is not { Subject.Length: > 0 and <= 255, Email.Length: > 0 and <= 256, EmailVerified: true } ||
                profile.Subject.Any(character => !char.IsAscii(character) || char.IsWhiteSpace(character) || char.IsControl(character)) ||
                profile.Email.Any(char.IsWhiteSpace) || !EmailAddress.IsValid(profile.Email))
                return Result<ExternalIdentity>.Failure(AuthErrors.InvalidOAuthCredentials);

            return Result<ExternalIdentity>.Success(new ExternalIdentity(profile.Subject, profile.Email));
        }
        catch (HttpRequestException)
        {
            return Result<ExternalIdentity>.Failure(AuthErrors.OAuthUnavailable);
        }
        catch (JsonException)
        {
            return Result<ExternalIdentity>.Failure(AuthErrors.OAuthUnavailable);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Result<ExternalIdentity>.Failure(AuthErrors.OAuthUnavailable);
        }
    }

    private sealed record TokenResponse([property: JsonPropertyName("access_token")] string? AccessToken, string? Error);
    private sealed record UserInfoResponse([property: JsonPropertyName("sub")] string? Subject, string? Email,
        [property: JsonPropertyName("email_verified")] bool EmailVerified);
}
