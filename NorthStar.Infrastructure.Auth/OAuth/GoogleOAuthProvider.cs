using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NorthStar.Application.Auth;
using NorthStar.Application.Auth.Abstractions;
using NorthStar.Application.Common;

namespace NorthStar.Infrastructure.Auth.OAuth;

internal sealed class GoogleOAuthProvider(
    HttpClient client,
    IOptions<GoogleOAuthOptions> options,
    ILogger<GoogleOAuthProvider>? logger = null) : IExternalOAuthProvider
{
    private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private const string UserInfoEndpoint = "https://openidconnect.googleapis.com/v1/userinfo";
    private static readonly EmailAddressAttribute EmailAddress = new();
    private readonly ILogger<GoogleOAuthProvider> _logger = logger ?? NullLogger<GoogleOAuthProvider>.Instance;

    public string Name => "Google";

    public async Task<Result<ExternalIdentity>> VerifyAsync(string code, string origin, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (!settings.IsEnabled) return Result<ExternalIdentity>.Failure(AuthErrors.OAuthUnavailable);
        if (origin != settings.ClientOrigin)
        {
            _logger.LogWarning("Google OAuth rejected due to origin mismatch. OAuthProvider={OAuthProvider}", Name);
            return Result<ExternalIdentity>.Failure(AuthErrors.OAuthRequestForbidden);
        }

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
                {
                    _logger.LogWarning("Google OAuth token exchange rejected with invalid_grant. OAuthProvider={OAuthProvider}", Name);
                    return Result<ExternalIdentity>.Failure(AuthErrors.InvalidOAuthCredentials);
                }

                _logger.LogWarning("Google OAuth token exchange failed with HTTP {UpstreamStatusCode}. OAuthProvider={OAuthProvider}",
                    (int)exchange.StatusCode, Name);
                return Result<ExternalIdentity>.Failure(AuthErrors.OAuthUnavailable);
            }

            var token = await exchange.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken);
            if (string.IsNullOrWhiteSpace(token?.AccessToken))
            {
                _logger.LogWarning("Google OAuth token exchange returned empty access token. OAuthProvider={OAuthProvider}", Name);
                return Result<ExternalIdentity>.Failure(AuthErrors.OAuthUnavailable);
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, UserInfoEndpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
            using var userInfo = await client.SendAsync(request, cancellationToken);
            if (userInfo.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                _logger.LogWarning("Google OAuth userinfo rejected credentials with HTTP {UpstreamStatusCode}. OAuthProvider={OAuthProvider}",
                    (int)userInfo.StatusCode, Name);
                return Result<ExternalIdentity>.Failure(AuthErrors.InvalidOAuthCredentials);
            }
            if (!userInfo.IsSuccessStatusCode)
            {
                _logger.LogWarning("Google OAuth userinfo failed with HTTP {UpstreamStatusCode}. OAuthProvider={OAuthProvider}",
                    (int)userInfo.StatusCode, Name);
                return Result<ExternalIdentity>.Failure(AuthErrors.OAuthUnavailable);
            }

            var profile = await userInfo.Content.ReadFromJsonAsync<UserInfoResponse>(cancellationToken);
            if (profile is not { Subject.Length: > 0 and <= 255, Email.Length: > 0 and <= 256, EmailVerified: true } ||
                profile.Subject.Any(character => !char.IsAscii(character) || char.IsWhiteSpace(character) || char.IsControl(character)) ||
                profile.Email.Any(char.IsWhiteSpace) || !EmailAddress.IsValid(profile.Email))
            {
                _logger.LogWarning("Google OAuth userinfo returned invalid or unverified profile claims. OAuthProvider={OAuthProvider}", Name);
                return Result<ExternalIdentity>.Failure(AuthErrors.InvalidOAuthCredentials);
            }

            return Result<ExternalIdentity>.Success(new ExternalIdentity(profile.Subject, profile.Email));
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Google OAuth verification failed due to HTTP transport error. OAuthProvider={OAuthProvider}", Name);
            return Result<ExternalIdentity>.Failure(AuthErrors.OAuthUnavailable);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Google OAuth verification failed due to malformed JSON response. OAuthProvider={OAuthProvider}", Name);
            return Result<ExternalIdentity>.Failure(AuthErrors.OAuthUnavailable);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Google OAuth verification timed out. OAuthProvider={OAuthProvider}", Name);
            return Result<ExternalIdentity>.Failure(AuthErrors.OAuthUnavailable);
        }
    }

    private sealed record TokenResponse([property: JsonPropertyName("access_token")] string? AccessToken, string? Error);
    private sealed record UserInfoResponse([property: JsonPropertyName("sub")] string? Subject, string? Email,
        [property: JsonPropertyName("email_verified")] bool EmailVerified);
}
