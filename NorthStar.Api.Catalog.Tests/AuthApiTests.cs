using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Auth;
using NorthStar.Application.Auth.Abstractions;
using NorthStar.Infrastructure.Auth;
using NorthStar.Persistence.Catalog;
using NorthStar.Persistence.Catalog.Tests;
using Xunit;

namespace NorthStar.Api.Catalog.Tests;

public sealed class AuthApiFixture : IAsyncLifetime
{
    private SqlServerTestDatabase? _database;
    private CatalogApiFactory? _sqlFactory;

    internal CatalogApiFactory DefaultFactory { get; } = new(relaxRateLimiting: true);
    internal CatalogApiFactory DevelopmentFactory { get; } = new(environment: "Development", relaxRateLimiting: true);

    internal SqlServerTestDatabase Database =>
        _database ?? throw new InvalidOperationException("SQL Server test database is not initialized.");

    internal CatalogApiFactory SqlFactory =>
        _sqlFactory ?? throw new InvalidOperationException("SQL Server API factory is not initialized.");

    public async Task InitializeAsync()
    {
        if (SqlServerTestDatabase.SkipReason is not null)
            return;

        _database = await SqlServerTestDatabase.CreateAsync(initializeSchema: false);
        _sqlFactory = new CatalogApiFactory(_database.ConnectionString, relaxRateLimiting: true);

        await using var scope = _sqlFactory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        await services.GetRequiredService<CatalogDbContext>().Database.MigrateAsync();
        await services.GetRequiredService<AuthDbContext>().Database.MigrateAsync();
        await services.GetRequiredService<AuthProvisioning>().ProvisionRolesAsync(CancellationToken.None);
    }

    internal async Task ResetSqlAsync(bool provisionAdmin = false, string adminPassword = "")
    {
        await Database.ResetDataAsync("auth.AspNetRoles");
        if (_sqlFactory?.Services.GetService<IMemoryCache>() is MemoryCache memoryCache)
            memoryCache.Clear();

        if (provisionAdmin)
        {
            await using var scope = SqlFactory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AuthProvisioning>()
                .ProvisionAdminAsync("admin@example.test", adminPassword, CancellationToken.None);
        }
    }

    public async Task DisposeAsync()
    {
        await DefaultFactory.DisposeAsync();
        await DevelopmentFactory.DisposeAsync();
        if (_sqlFactory is not null)
            await _sqlFactory.DisposeAsync();
        if (_database is not null)
            await _database.DisposeAsync();
    }
}

public sealed class AuthApiTests(AuthApiFixture shared) : IClassFixture<AuthApiFixture>
{
    private const string Email = "customer@example.test";
    private const string Password = "Api-test-password-123!";
    private const string AdminCatalog = "/api/catalog/admin/products";
    private const string GoogleLogin = "/api/auth/oauth/google";
    private const string OAuthOrigin = "https://shop.example.test";

    [Fact]
    public async Task Swagger_lists_auth_endpoints_and_marks_protected_routes_with_the_bearer_scheme()
    {
        using var client = shared.DevelopmentFactory.CreateClient();
        using var swagger = await client.GetAsync("/swagger/index.html");
        Assert.Equal(HttpStatusCode.OK, swagger.StatusCode);
        var document = await client.GetFromJsonAsync<JsonElement>("/openapi/v1.json");
        var scheme = document.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer");
        Assert.Equal("http", scheme.GetProperty("type").GetString());
        Assert.Equal("bearer", scheme.GetProperty("scheme").GetString());

        var paths = document.GetProperty("paths");
        string[] anonymous = ["register", "login", "oauth/{provider}", "refresh", "forgot-password", "reset-password"];
        foreach (var action in anonymous)
        {
            var operation = paths.GetProperty($"/api/auth/{action}").GetProperty("post");
            Assert.False(operation.TryGetProperty("security", out _));
            Assert.True(operation.GetProperty("responses").TryGetProperty("429", out _));
        }

        (string Path, string Method)[] protectedRoutes =
        [
            ("/api/auth/me", "get"), ("/api/auth/logout", "post"), ("/api/auth/change-password", "post"),
            ("/api/auth/users/{userId}", "get"), ("/api/auth/users/{userId}/roles", "post"), (AdminCatalog, "get")
        ];
        foreach (var (path, method) in protectedRoutes)
        {
            var operation = paths.GetProperty(path).GetProperty(method);
            Assert.Contains(operation.GetProperty("security").EnumerateArray(), item => item.TryGetProperty("Bearer", out _));
            Assert.True(operation.GetProperty("responses").TryGetProperty("401", out _));
        }

        Assert.False(paths.GetProperty("/api/catalog/products").GetProperty("get").TryGetProperty("security", out _));
    }

    [Fact]
    public async Task Anonymous_requests_can_browse_but_protected_paths_challenge_for_bearer_authentication()
    {
        await using var factory = new CatalogApiFactory(sender: new RecordingSender());
        using var client = factory.CreateClient();
        using var catalog = await client.GetAsync("/api/catalog/products");
        Assert.Equal(HttpStatusCode.OK, catalog.StatusCode);
        foreach (var path in new[] { "/api/auth/me", "/api/auth/users/someone", AdminCatalog })
        {
            using var response = await client.GetAsync(path);
            await HttpContractTests.AssertProblem(response, 401);
            Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        }
    }

    [Fact]
    public async Task Missing_password_reset_delivery_and_rate_limits_use_problem_details()
    {
        await using var factory = new CatalogApiFactory();
        using var client = factory.CreateClient();
        using var forgotten = await client.PostAsJsonAsync("/api/auth/forgot-password", new { email = Email });
        await AssertErrorAsync(forgotten, 503, "auth.password_reset_unavailable");

        for (var i = 0; i < 29; i++)
        {
            using var invalid = await client.PostAsJsonAsync("/api/auth/login", new { email = "invalid", password = "" });
            await AssertErrorAsync(invalid, 400, "auth.validation");
        }

        using var throttled = await client.PostAsJsonAsync("/api/auth/login", new { email = Email, password = Password });
        await HttpContractTests.AssertProblem(throttled, 429);
        Assert.NotNull(throttled.Headers.RetryAfter);
    }

    [Theory]
    [InlineData("{invalid", "http.binding")]
    [InlineData("{\"email\":\"customer@example.test\"}", "http.binding")]
    [InlineData("{\"email\":\"not-an-address\",\"password\":\"strong-test-password-123!\"}", "auth.validation")]
    public async Task Invalid_registration_requests_are_rejected_before_account_creation(string body, string errorCode)
    {
        using var client = shared.DefaultFactory.CreateClient();
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await client.PostAsync("/api/auth/register", content);

        await AssertErrorAsync(response, 400, errorCode);
    }

    [SqlServerFact]
    public async Task Registration_session_ownership_and_admin_role_management_work_over_http()
    {
        await shared.ResetSqlAsync(provisionAdmin: true, adminPassword: Password);
        var factory = shared.SqlFactory;
        using var visitor = factory.CreateClient();

        using var registration = await visitor.PostAsJsonAsync("/api/auth/register",
            new { email = Email, password = Password, role = AuthRoles.Admin });
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        var user = await registration.Content.ReadFromJsonAsync<AuthUser>();
        Assert.NotNull(user);
        Assert.Equal([AuthRoles.Customer], user.Roles);
        var userPath = $"/api/auth/users/{user.Id}";
        Assert.EndsWith(userPath, registration.Headers.Location?.ToString());

        using var duplicate = await visitor.PostAsJsonAsync("/api/auth/register", new { email = Email.ToUpperInvariant(), password = Password });
        await AssertErrorAsync(duplicate, 409, "auth.email_conflict");
        using var incorrect = await visitor.PostAsJsonAsync("/api/auth/login", new { email = Email, password = "incorrect" });
        await AssertErrorAsync(incorrect, 401, "auth.invalid_credentials");

        var session = await LoginAsync(visitor, Email);
        using var customer = factory.CreateClient();
        SetBearer(customer, session.AccessToken);
        var me = await customer.GetFromJsonAsync<AuthUser>("/api/auth/me");
        Assert.Equal(user.Id, me?.Id);
        Assert.Equal(user.Id, (await customer.GetFromJsonAsync<AuthUser>(registration.Headers.Location!))?.Id);

        using var admin = factory.CreateClient();
        var adminSession = await LoginAsync(visitor, "admin@example.test");
        SetBearer(admin, adminSession.AccessToken);
        var adminProfile = await admin.GetFromJsonAsync<AuthUser>("/api/auth/me");
        Assert.NotNull(adminProfile);
        using var privateProfile = await customer.GetAsync($"/api/auth/users/{adminProfile.Id}");
        await AssertErrorAsync(privateProfile, 403, "auth.forbidden");
        using var customerCatalog = await customer.GetAsync(AdminCatalog);
        await HttpContractTests.AssertProblem(customerCatalog, 403);
        // Legacy customer-audience Admin token is rejected on admin routes; verified staff token is required.
        using var legacyAdminCatalog = await admin.GetAsync(AdminCatalog);
        await HttpContractTests.AssertProblem(legacyAdminCatalog, 403);

        using var staffAdmin = factory.CreateClient();
        SetBearer(staffAdmin, factory.IssueStaffToken(adminProfile.Id, "admin@example.test"));
        using var adminCatalog = await staffAdmin.GetAsync(AdminCatalog);
        Assert.Equal(HttpStatusCode.OK, adminCatalog.StatusCode);

        var rolePath = $"{userPath}/roles";
        using var selfPromotion = await customer.PostAsJsonAsync(rolePath, new { role = AuthRoles.Admin });
        await HttpContractTests.AssertProblem(selfPromotion, 403);
        using var grant = await staffAdmin.PostAsJsonAsync(rolePath, new { role = AuthRoles.Admin });
        Assert.Equal(HttpStatusCode.OK, grant.StatusCode);
        using var oldSession = await visitor.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = session.RefreshToken });
        await AssertErrorAsync(oldSession, 401, "auth.invalid_session");

        var promoted = await LoginAsync(visitor, Email);
        SetBearer(customer, promoted.AccessToken);
        using var renewal = await visitor.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = promoted.RefreshToken });
        var renewed = await ReadSessionAsync(renewal);
        Assert.NotEqual(promoted.RefreshToken, renewed.RefreshToken);
        using var logout = await customer.PostAsJsonAsync("/api/auth/logout", new { refreshToken = renewed.RefreshToken });
        Assert.Equal(HttpStatusCode.OK, logout.StatusCode);
        using var revoked = await visitor.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = renewed.RefreshToken });
        await AssertErrorAsync(revoked, 401, "auth.invalid_session");

        using var change = await customer.PostAsJsonAsync("/api/auth/change-password",
            new { currentPassword = Password, newPassword = "New-api-test-password-456!" });
        Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        using var invalidReset = await visitor.PostAsJsonAsync("/api/auth/reset-password",
            new { email = Email, code = "invalid!", newPassword = Password });
        await AssertErrorAsync(invalidReset, 400, "auth.invalid_reset_code");
    }

    [SqlServerFact]
    public async Task Refresh_replay_revokes_only_its_family_and_logout_uses_the_authenticated_subject()
    {
        await shared.ResetSqlAsync();
        var factory = shared.SqlFactory;
        using var visitor = factory.CreateClient();
        var owner = await RegisterAsync(visitor, Email);
        const string OtherEmail = "another-customer@example.test";
        await RegisterAsync(visitor, OtherEmail);

        var ownerSession = await LoginAsync(visitor, Email);
        var independentSession = await LoginAsync(visitor, Email);
        var otherSession = await LoginAsync(visitor, OtherEmail);
        using var otherUser = factory.CreateClient();
        SetBearer(otherUser, otherSession.AccessToken);
        using var attemptedLogout = await otherUser.PostAsJsonAsync("/api/auth/logout",
            new { refreshToken = ownerSession.RefreshToken, userId = owner.Id });
        Assert.Equal(HttpStatusCode.OK, attemptedLogout.StatusCode);

        using var rotated = await visitor.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = ownerSession.RefreshToken });
        var replacement = await ReadSessionAsync(rotated);
        Assert.NotEqual(ownerSession.RefreshToken, replacement.RefreshToken);
        using var replay = await visitor.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = ownerSession.RefreshToken });
        await AssertErrorAsync(replay, 401, "auth.invalid_session");
        using var invalidatedReplacement = await visitor.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = replacement.RefreshToken });
        await AssertErrorAsync(invalidatedReplacement, 401, "auth.invalid_session");

        using var unaffected = await visitor.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = independentSession.RefreshToken });
        Assert.Equal(HttpStatusCode.OK, unaffected.StatusCode);
    }

    [SqlServerFact]
    public async Task Password_reset_acknowledgement_is_uniform_and_codes_are_bound_to_one_account_and_one_use()
    {
        await shared.ResetSqlAsync();
        var emailSender = new RecordingResetEmailSender();
        await using var factory = shared.SqlFactory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddSingleton<IPasswordResetEmailSender>(emailSender);
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
        }));
        using var client = factory.CreateClient();
        await RegisterAsync(client, Email);
        const string OtherEmail = "another-customer@example.test";
        await RegisterAsync(client, OtherEmail);
        var priorSession = await LoginAsync(client, Email);

        using var unknown = await client.PostAsJsonAsync("/api/auth/forgot-password", new { email = "unknown@example.test" });
        Assert.Equal(HttpStatusCode.OK, unknown.StatusCode);
        Assert.Empty(emailSender.Messages);
        using var known = await client.PostAsJsonAsync("/api/auth/forgot-password", new { email = Email });
        Assert.Equal(unknown.StatusCode, known.StatusCode);
        var acknowledgement = await known.Content.ReadAsStringAsync();
        Assert.Equal(await unknown.Content.ReadAsStringAsync(), acknowledgement);
        var message = Assert.Single(emailSender.Messages);
        Assert.Equal(Email, message.Email);
        Assert.DoesNotContain(message.Code, acknowledgement);

        const string NewPassword = "Recovered-api-test-password-456!";
        using var otherAccount = await client.PostAsJsonAsync("/api/auth/reset-password",
            new { email = OtherEmail, code = message.Code, newPassword = NewPassword });
        await AssertErrorAsync(otherAccount, 400, "auth.invalid_reset_code");
        using var reset = await client.PostAsJsonAsync("/api/auth/reset-password",
            new { email = Email, code = message.Code, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        using var repeated = await client.PostAsJsonAsync("/api/auth/reset-password",
            new { email = Email, code = message.Code, newPassword = Password });
        await AssertErrorAsync(repeated, 400, "auth.invalid_reset_code");
        using var oldSession = await client.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = priorSession.RefreshToken });
        await AssertErrorAsync(oldSession, 401, "auth.invalid_session");
        using var oldPassword = await client.PostAsJsonAsync("/api/auth/login", new { email = Email, password = Password });
        await AssertErrorAsync(oldPassword, 401, "auth.invalid_credentials");
        Assert.NotEmpty((await LoginAsync(client, Email, NewPassword)).AccessToken);
    }

    [Fact]
    public async Task Google_login_rejects_untrusted_requests_and_invalid_profiles_before_accessing_the_database()
    {
        var root = shared.DefaultFactory;
        using var disabledClient = root.CreateClient();
        using var disabled = await GoogleLoginAsync(disabledClient, "any-code");
        await AssertErrorAsync(disabled, 503, "auth.oauth_unavailable");

        await using var factory = WithGoogle(root, new Dictionary<string, GoogleProfile>
        {
            ["unverified"] = new("google-subject", Email, Verified: false)
        });
        using var client = factory.CreateClient();
        using var missingHeader = await client.PostAsJsonAsync(GoogleLogin, new { code = "unverified" });
        await AssertErrorAsync(missingHeader, 403, "auth.oauth_request_forbidden");
        using var wrongOrigin = await GoogleLoginAsync(client, "unverified", "https://other.example.test");
        await AssertErrorAsync(wrongOrigin, 403, "auth.oauth_request_forbidden");
        using var invalidCode = await GoogleLoginAsync(client, "invalid-code");
        await AssertErrorAsync(invalidCode, 401, "auth.invalid_oauth_credentials");
        using var unverified = await GoogleLoginAsync(client, "unverified");
        await AssertErrorAsync(unverified, 401, "auth.invalid_oauth_credentials");
    }

    [Fact]
    public async Task Google_login_allows_browser_preflight_from_the_configured_origin()
    {
        await using var factory = WithGoogle(shared.DefaultFactory, new Dictionary<string, GoogleProfile>());
        using var client = factory.CreateClient();

        using var preflight = new HttpRequestMessage(HttpMethod.Options, GoogleLogin);
        preflight.Headers.Add("Origin", OAuthOrigin);
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        preflight.Headers.Add("Access-Control-Request-Headers", "content-type,x-requested-with");
        using var response = await client.SendAsync(preflight);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(OAuthOrigin, Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
    }

    [SqlServerFact]
    public async Task Google_registers_once_by_subject_and_returns_a_customer_session_without_linking_by_email()
    {
        const string PasswordAccountEmail = "password-customer@example.test";
        await shared.ResetSqlAsync();
        await using var factory = WithGoogle(shared.SqlFactory, new Dictionary<string, GoogleProfile>
        {
            ["first-code"] = new("Google-Subject", Email),
            ["concurrent-code"] = new("Google-Subject", Email),
            ["changed-email"] = new("Google-Subject", "updated-address@example.test"),
            ["other-subject"] = new("google-subject", Email),
            ["password-email"] = new("another-google-subject", PasswordAccountEmail)
        });
        using var client = factory.CreateClient();
        await RegisterAsync(client, PasswordAccountEmail);

        var firstSignIns = await Task.WhenAll(SignInWithGoogleAsync("first-code"), SignInWithGoogleAsync("concurrent-code"));
        var customer = await CurrentUserAsync(firstSignIns[0]);
        Assert.Equal(Email, customer.Email);
        Assert.Equal([AuthRoles.Customer], customer.Roles);
        Assert.Equal(customer.Id, (await CurrentUserAsync(firstSignIns[1])).Id);

        var returningSession = await SignInWithGoogleAsync("changed-email");
        Assert.Equal(customer.Id, (await CurrentUserAsync(returningSession)).Id);
        using var refresh = await client.PostAsJsonAsync("/api/auth/refresh", new { refreshToken = returningSession.RefreshToken });
        Assert.Equal(customer.Id, (await CurrentUserAsync(await ReadSessionAsync(refresh))).Id);

        using var replay = await GoogleLoginAsync(client, "first-code");
        await AssertErrorAsync(replay, 401, "auth.invalid_oauth_credentials");
        using var caseVariant = await GoogleLoginAsync(client, "other-subject");
        await AssertErrorAsync(caseVariant, 409, "auth.email_conflict");
        using var collision = await GoogleLoginAsync(client, "password-email");
        await AssertErrorAsync(collision, 409, "auth.email_conflict");
        Assert.NotEmpty((await LoginAsync(client, PasswordAccountEmail)).AccessToken);

        async Task<SessionResponse> SignInWithGoogleAsync(string code)
        {
            using var response = await GoogleLoginAsync(client, code);
            return await ReadSessionAsync(response);
        }

        async Task<AuthUser> CurrentUserAsync(SessionResponse session)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
            using var response = await client.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<AuthUser>())!;
        }
    }

    private static WebApplicationFactory<NorthStarRebuilt.Program> WithGoogle(CatalogApiFactory root,
        IReadOnlyDictionary<string, GoogleProfile> profiles) => root.WithWebHostBuilder(builder =>
    {
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Authentication:Google:ClientId"] = "test-google-client",
            ["Authentication:Google:ClientSecret"] = "test-google-secret",
            ["Authentication:Google:ClientOrigin"] = OAuthOrigin
        }));
        builder.ConfigureServices(services => services.AddHttpClient(nameof(IExternalOAuthProvider))
            .ConfigurePrimaryHttpMessageHandler(() => new GoogleBackchannel(profiles)));
    });

    private static async Task<HttpResponseMessage> GoogleLoginAsync(HttpClient client, string code, string origin = OAuthOrigin)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, GoogleLogin) { Content = JsonContent.Create(new { code }) };
        request.Headers.Add("Origin", origin);
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        return await client.SendAsync(request);
    }

    private sealed record GoogleProfile(string Subject, string Email, bool Verified = true);

    private sealed class GoogleBackchannel(IReadOnlyDictionary<string, GoogleProfile> profiles) : HttpMessageHandler
    {
        private readonly ConcurrentDictionary<string, byte> _usedCodes = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal("https://oauth2.googleapis.com/token", request.RequestUri!.AbsoluteUri);
                var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken));
                Assert.Equal("authorization_code", form["grant_type"].ToString());
                Assert.Equal("test-google-client", form["client_id"].ToString());
                Assert.Equal("test-google-secret", form["client_secret"].ToString());
                Assert.Equal(OAuthOrigin, form["redirect_uri"].ToString());
                var code = form["code"].ToString();
                return profiles.ContainsKey(code) && _usedCodes.TryAdd(code, 0)
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { access_token = code }) }
                    : new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = "invalid_grant" }) };
            }

            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://openidconnect.googleapis.com/v1/userinfo", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            var profile = profiles[request.Headers.Authorization.Parameter!];
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { sub = profile.Subject, email = profile.Email, email_verified = profile.Verified })
            };
        }
    }

    private static async Task InitializeAsync(IServiceProvider provider, bool provisionAdmin = false)
    {
        await using var scope = provider.CreateAsyncScope();
        var services = scope.ServiceProvider;
        await services.GetRequiredService<CatalogDbContext>().Database.MigrateAsync();
        await services.GetRequiredService<AuthDbContext>().Database.MigrateAsync();
        var auth = services.GetRequiredService<AuthProvisioning>();
        await auth.ProvisionRolesAsync(CancellationToken.None);
        if (provisionAdmin) await auth.ProvisionAdminAsync("admin@example.test", Password, CancellationToken.None);
    }

    private static void SetBearer(HttpClient client, string token) =>
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

    private static async Task<AuthUser> RegisterAsync(HttpClient client, string email)
    {
        using var response = await client.PostAsJsonAsync("/api/auth/register", new { email, password = Password });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var user = await response.Content.ReadFromJsonAsync<AuthUser>();
        Assert.NotNull(user);
        return user;
    }

    private static async Task<SessionResponse> LoginAsync(HttpClient client, string email, string password = Password)
    {
        using var response = await client.PostAsJsonAsync("/api/auth/login", new { email, password });
        return await ReadSessionAsync(response);
    }

    private static async Task<SessionResponse> ReadSessionAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var session = await response.Content.ReadFromJsonAsync<SessionResponse>();
        Assert.NotNull(session);
        return session;
    }

    private static async Task AssertErrorAsync(HttpResponseMessage response, int status, string code)
    {
        var problem = await HttpContractTests.AssertProblem(response, status);
        Assert.Equal(code, problem.GetProperty("errors")[0].GetProperty("code").GetString());
    }

    private sealed record SessionResponse(string AccessToken, string RefreshToken);

    private sealed class RecordingResetEmailSender : IPasswordResetEmailSender
    {
        public bool IsConfigured => true;
        public List<PasswordResetMessage> Messages { get; } = [];

        public Task QueueAsync(PasswordResetMessage message, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Messages.Add(message);
            return Task.CompletedTask;
        }
    }
}
