# Authentication HTTP API

In Development, open [Swagger UI](http://localhost:5212/swagger).
Register a Customer account, then sign in with `POST /api/auth/login`. Copy the
`accessToken` into Swagger's **Authorize** dialog. The configured `https` launch
profile also exposes Swagger at `https://localhost:7137/swagger`.

Initialize the Auth schema, provision the built-in roles, and configure the JWT
signing key before using the API. [Authentication setup](../NorthStar.Infrastructure.Auth/README.md)

| Method | Route | Access |
| --- | --- | --- |
| POST | `/api/auth/register` | Anonymous |
| POST | `/api/auth/login` | Anonymous |
| POST | `/api/auth/oauth/google` | Anonymous with a Google authorization code |
| POST | `/api/auth/refresh` | Anonymous with a valid refresh token |
| POST | `/api/auth/forgot-password` | Anonymous |
| POST | `/api/auth/reset-password` | Anonymous with a valid reset code |
| GET | `/api/auth/me` | Authenticated |
| GET | `/api/auth/users/{userId}` | Owner or Admin |
| POST | `/api/auth/logout` | Authenticated session owner |
| POST | `/api/auth/change-password` | Authenticated |
| POST | `/api/auth/users/{userId}/roles` | Admin |

Login and refresh return both tokens in JSON and set `Cache-Control: no-store`.
Use the new refresh token after each successful rotation. Logout revokes the
refresh session. An issued access token expires on its configured schedule.

Credential endpoints share a limit of 30 requests per minute per connection IP
per API instance. A rejected request returns `429` and `Retry-After`. Password
reset requests return `503` while an email delivery adapter is unavailable.

Catalog browsing is public. Catalog routes under `/api/catalog/admin` require
an `Admin` bearer token. Use operator provisioning to create the first Admin.

## Sign in with Google

The first Google sign-in creates a Customer account from the verified Google
profile. Later sign-ins use the same account even if the Google email changes.
If the email already belongs to a different NorthStar account, the API returns
`409` with `auth.email_conflict`. The Google account is the sign-in credential
for customers registered through this flow. Password reset is available for
accounts with a password.

Create a Google OAuth **Web application** client and add the storefront's
origin to its authorized JavaScript origins. Set these deployment values or
use the equivalent `Authentication:Google` keys in ASP.NET Core user secrets
for local development.

| Environment variable | Value |
| --- | --- |
| `Authentication__Google__ClientId` | Google OAuth web client ID |
| `Authentication__Google__ClientSecret` | Google OAuth web client secret from your secret provider |
| `Authentication__Google__ClientOrigin` | Storefront origin, such as `https://shop.example.com` or `http://localhost:3000`, without a trailing slash |

The API uses the configured storefront origin as the Google popup code
exchange's `redirect_uri`. With all three settings omitted, Google sign-in is
disabled. The existing Identity schema already includes the external login
table. Provision the Customer role before accepting Google sign-ins.

Load the [Google Identity Services client](https://accounts.google.com/gsi/client)
in the storefront and call the following after it loads. Pass the public OAuth
client ID, your NorthStar API base URL, and the storefront's session and error
handlers. `onSignedIn` receives the same JSON as password login.

```javascript
function connectGoogleSignIn(button, clientId, apiBaseUrl, onSignedIn, onError) {
  const googleLogin = google.accounts.oauth2.initCodeClient({
    client_id: clientId,
    scope: 'openid email',
    ux_mode: 'popup',
    callback: async ({ code, error }) => {
      try {
        if (!code) throw new Error(error ?? 'Google did not return a code.');
        const response = await fetch(new URL('/api/auth/oauth/google', apiBaseUrl), {
          method: 'POST',
          headers: {
            'Content-Type': 'application/json',
            'X-Requested-With': 'XMLHttpRequest'
          },
          body: JSON.stringify({ code })
        });
        if (!response.ok) throw await response.json();
        onSignedIn(await response.json());
      } catch (failure) {
        onError(failure);
      }
    },
    error_callback: onError
  });
  button.addEventListener('click', () => googleLogin.requestCode());
}
```

The browser sends `Origin` automatically. The endpoint accepts the configured
origin and requires `X-Requested-With: XMLHttpRequest`. It returns `401` for
invalid or expired codes and `503` while the provider is unavailable. Use the
same NorthStar access token, refresh, and logout flows after signing in.
[Google authorization code model](https://developers.google.com/identity/oauth2/web/guides/use-code-model)
