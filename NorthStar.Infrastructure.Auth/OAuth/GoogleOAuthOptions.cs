namespace NorthStar.Infrastructure.Auth.OAuth;

internal sealed class GoogleOAuthOptions
{
    internal const string SectionName = "Authentication:Google";

    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
    public string ClientOrigin { get; set; } = string.Empty;

    internal bool IsEnabled => !string.IsNullOrWhiteSpace(ClientId);

    internal bool IsValid() => string.IsNullOrEmpty(ClientId) && string.IsNullOrEmpty(ClientSecret) && string.IsNullOrEmpty(ClientOrigin)
        || IsCredential(ClientId) && IsCredential(ClientSecret) && IsOrigin(ClientOrigin);

    private static bool IsCredential(string value) => !string.IsNullOrWhiteSpace(value) && value.Length == value.Trim().Length;

    private static bool IsOrigin(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback) &&
        string.IsNullOrEmpty(uri.UserInfo) && value == uri.GetLeftPart(UriPartial.Authority);
}
