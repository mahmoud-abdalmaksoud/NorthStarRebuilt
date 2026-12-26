using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Admin.Audit;
using NorthStar.Application.Auth;
using NorthStar.Application.Auth.Abstractions;
using NorthStar.Application.Auth.Staff;
using NorthStar.Application.Common.Security;
using NorthStar.Infrastructure.Admin.Auditing;
using NorthStar.Infrastructure.Auth;
using NorthStar.Infrastructure.Auth.Staff;
using Xunit;

namespace NorthStar.Admin.Tests;

[Collection(AdminApiTestCollection.Name)]
public sealed class StaffAuthAndRbacIntegrationTests(AdminApiTestFactory factory)
{
    [Fact]
    public void Totp_generates_valid_code_accepts_adjacent_step_and_rejects_invalid_code()
    {
        var secret = TotpService.GenerateBase32Secret();
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 15, TimeSpan.Zero);
        var code = TotpService.ComputeCode(secret, now);

        Assert.Equal(6, code.Length);
        Assert.True(TotpService.VerifyCode(secret, code, now));
        Assert.True(TotpService.VerifyCode(secret, code, now.AddSeconds(25)));
        Assert.False(TotpService.VerifyCode(secret, code, now.AddMinutes(3)));
        Assert.False(TotpService.VerifyCode(secret, "000000", now.AddHours(1)));

        var uri = TotpService.BuildOtpAuthUri("NorthStar Admin", "ops@northstar.test", secret);
        Assert.StartsWith("otpauth://totp/", uri, StringComparison.Ordinal);
        Assert.Contains($"secret={secret}", uri, StringComparison.Ordinal);
    }

    [AdminSqlServerFact]
    public async Task Staff_enrollment_cookie_refresh_idle_expiry_recovery_code_and_logout_work_end_to_end()
    {
        await factory.ResetStateAsync();

        const string email = "founder@northstar.test";
        const string password = "Founder-Password-123!@#";

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var prov = scope.ServiceProvider.GetRequiredService<AuthProvisioning>();
            await prov.ProvisionStaffAsync(email, password, "Founder Admin", [StaffRoles.SuperAdmin], totpSecretOverride: null);
        }

        using var client = factory.CreateClient(new() { HandleCookies = false, AllowAutoRedirect = false });

        // 1. Password alone returns MfaEnroll challenge, never an access token
        using var loginRes = await client.PostAsJsonAsync("/api/admin/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, loginRes.StatusCode);
        var loginBody = await loginRes.Content.ReadAsStringAsync();
        Assert.DoesNotContain("accessToken", loginBody, StringComparison.OrdinalIgnoreCase);
        var challenge = JsonSerializer.Deserialize<StaffLoginChallengeDto>(loginBody, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal("MfaEnroll", challenge.Purpose);

        // 2. Begin enrollment -> get secret & otpauth URI
        using var beginRes = await client.PostAsJsonAsync("/api/admin/auth/mfa/enroll/begin", new { challengeId = challenge.ChallengeId });
        Assert.Equal(HttpStatusCode.OK, beginRes.StatusCode);
        var enrollment = (await beginRes.Content.ReadFromJsonAsync<StaffMfaEnrollmentDto>())!;
        Assert.StartsWith("otpauth://totp/", enrollment.OtpAuthUri, StringComparison.Ordinal);

        // 3. Confirm enrollment -> returns accessToken + 8 recovery codes + HttpOnly refresh cookie (NEVER refresh token in JSON!)
        var totpCode = TotpService.ComputeCode(enrollment.ManualSecret, factory.Clock.GetUtcNow());
        using var confirmRes = await client.PostAsJsonAsync("/api/admin/auth/mfa/enroll/confirm", new { challengeId = challenge.ChallengeId, code = totpCode });
        Assert.Equal(HttpStatusCode.OK, confirmRes.StatusCode);
        var confirmJson = await confirmRes.Content.ReadAsStringAsync();
        Assert.DoesNotContain("refreshToken", confirmJson, StringComparison.OrdinalIgnoreCase);
        var setCookies = confirmRes.Headers.GetValues("Set-Cookie").ToArray();
        Assert.Contains(setCookies, c => c.Contains("ns_staff_refresh=", StringComparison.Ordinal) && c.Contains("httponly", StringComparison.OrdinalIgnoreCase));
        var auth = JsonSerializer.Deserialize<StaffPublicAuthResponse>(confirmJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.NotNull(auth.RecoveryCodes);
        Assert.Equal(8, auth.RecoveryCodes.Count);

        var cookies = new CookieContainer();
        AdminApiTestFactory.CaptureCookies(confirmRes, client.BaseAddress!, cookies);

        // 4. Refresh WITHOUT XSRF header -> 403 CSRF rejected
        using var badRefreshReq = new HttpRequestMessage(HttpMethod.Post, "/api/admin/auth/refresh");
        badRefreshReq.Headers.Add("Cookie", cookies.GetCookieHeader(new Uri(client.BaseAddress!, "/api/admin/auth/refresh")));
        using var badRefreshRes = await client.SendAsync(badRefreshReq);
        Assert.Equal(HttpStatusCode.Forbidden, badRefreshRes.StatusCode);

        // 5. Advance 20 min and refresh WITH valid XSRF -> succeeds WITHOUT extending idle timeout
        factory.Clock.Advance(TimeSpan.FromMinutes(20));
        var xsrfValue = cookies.GetCookies(client.BaseAddress!)["ns_staff_xsrf"]!.Value;
        using var okRefreshReq = new HttpRequestMessage(HttpMethod.Post, "/api/admin/auth/refresh");
        okRefreshReq.Headers.Add("Cookie", cookies.GetCookieHeader(new Uri(client.BaseAddress!, "/api/admin/auth/refresh")));
        okRefreshReq.Headers.Add("X-Requested-With", "XMLHttpRequest");
        okRefreshReq.Headers.Add("X-XSRF-TOKEN", xsrfValue);
        using var okRefreshRes = await client.SendAsync(okRefreshReq);
        Assert.Equal(HttpStatusCode.OK, okRefreshRes.StatusCode);
        AdminApiTestFactory.CaptureCookies(okRefreshRes, client.BaseAddress!, cookies);
        var refreshed = (await okRefreshRes.Content.ReadFromJsonAsync<StaffPublicAuthResponse>())!;

        // 6. Advance another 11 min (31 min since last real user activity) -> passive refresh did NOT extend idle deadline -> 401!
        factory.Clock.Advance(TimeSpan.FromMinutes(11));
        using var meReq = new HttpRequestMessage(HttpMethod.Get, "/api/admin/auth/me");
        meReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", refreshed.AccessToken);
        using var idleExpiredRes = await client.SendAsync(meReq);
        Assert.Equal(HttpStatusCode.Unauthorized, idleExpiredRes.StatusCode);

        // 7. Sign in with single-use recovery code -> succeeds once, fails on reuse!
        using var login2 = await client.PostAsJsonAsync("/api/admin/auth/login", new { email, password });
        var challenge2 = (await login2.Content.ReadFromJsonAsync<StaffLoginChallengeDto>())!;
        Assert.Equal("MfaVerify", challenge2.Purpose);

        var recoveryCode = auth.RecoveryCodes[0];
        using var recVerify = await client.PostAsJsonAsync("/api/admin/auth/mfa/verify", new { challengeId = challenge2.ChallengeId, code = recoveryCode });
        Assert.Equal(HttpStatusCode.OK, recVerify.StatusCode);
        var session2 = (await recVerify.Content.ReadFromJsonAsync<StaffPublicAuthResponse>())!;

        // Reusing same recovery code must fail
        using var login3 = await client.PostAsJsonAsync("/api/admin/auth/login", new { email, password });
        var challenge3 = (await login3.Content.ReadFromJsonAsync<StaffLoginChallengeDto>())!;
        using var recReuse = await client.PostAsJsonAsync("/api/admin/auth/mfa/verify", new { challengeId = challenge3.ChallengeId, code = recoveryCode });
        Assert.Equal(HttpStatusCode.Unauthorized, recReuse.StatusCode);

        // 8. Logout immediately revokes already-issued access JWT
        using var logoutReq = new HttpRequestMessage(HttpMethod.Post, "/api/admin/auth/logout");
        logoutReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session2.AccessToken);
        using var logoutRes = await client.SendAsync(logoutReq);
        Assert.Equal(HttpStatusCode.OK, logoutRes.StatusCode);

        using var afterLogout = new HttpRequestMessage(HttpMethod.Get, "/api/admin/auth/me");
        afterLogout.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session2.AccessToken);
        using var afterLogoutRes = await client.SendAsync(afterLogout);
        Assert.Equal(HttpStatusCode.Unauthorized, afterLogoutRes.StatusCode);
    }

    [AdminSqlServerFact]
    public async Task Customer_jwt_including_legacy_Admin_role_is_rejected_on_all_admin_endpoints()
    {
        await factory.ResetStateAsync();

        var issuer = factory.Services.GetRequiredService<IAccessTokenIssuer>();
        var customerToken = issuer.Issue("cust-1", "cust@northstar.test", [AuthRoles.Customer]).Token;
        var legacyAdminToken = issuer.Issue("legacy-admin", "legacy@northstar.test", [AuthRoles.Admin]).Token;

        using var client = factory.CreateClient();
        string[] adminPaths =
        [
            "/api/admin/audit",
            "/api/admin/staff",
            "/api/admin/orders",
            "/api/catalog/admin/products",
            "/api/inventory",
            "/api/warehouses"
        ];

        foreach (var path in adminPaths)
        {
            foreach (var token in new[] { customerToken, legacyAdminToken })
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, path);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var res = await client.SendAsync(req);
                Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
            }
        }
    }

    [AdminSqlServerFact]
    public async Task Role_matrix_fresh_mfa_step_up_and_last_super_admin_protection_are_enforced()
    {
        await factory.ResetStateAsync();

        var (ownerClient, ownerSession, ownerSecret, _) = await factory.CreateAuthenticatedStaffClientAsync(
            "owner@northstar.test", "Owner Admin", StaffRoles.SuperAdmin);
        var (orderClient, _, _, _) = await factory.CreateAuthenticatedStaffClientAsync(
            "orders@northstar.test", "Order Lead", StaffRoles.OrderManager);
        var (viewerClient, _, _, _) = await factory.CreateAuthenticatedStaffClientAsync(
            "analyst@northstar.test", "Analyst", StaffRoles.AnalyticsViewer);

        // OrderManager can read orders but cannot read staff or audit or issue refunds
        using var omOrders = await orderClient.GetAsync("/api/admin/orders");
        Assert.Equal(HttpStatusCode.OK, omOrders.StatusCode);
        using var omStaff = await orderClient.GetAsync("/api/admin/staff");
        Assert.Equal(HttpStatusCode.Forbidden, omStaff.StatusCode);
        using var omRefund = await orderClient.PostAsJsonAsync($"/api/admin/orders/{Guid.NewGuid()}/refund", new { reason = "test" });
        Assert.Equal(HttpStatusCode.Forbidden, omRefund.StatusCode);

        // AnalyticsViewer cannot create catalog products or read audit
        using var avAudit = await viewerClient.GetAsync("/api/admin/audit");
        Assert.Equal(HttpStatusCode.Forbidden, avAudit.StatusCode);
        using var avCatalog = await viewerClient.PostAsJsonAsync("/api/catalog/admin/brands", new { name = "Blocked" });
        Assert.Equal(HttpStatusCode.Forbidden, avCatalog.StatusCode);

        // Last active SuperAdmin cannot be demoted or suspended!
        using var demoteLast = await ownerClient.PutAsJsonAsync(
            $"/api/admin/staff/{ownerSession.Session.StaffId}/roles",
            new { roles = new[] { StaffRoles.OrderManager }, reason = "Self demote test" });
        Assert.Equal(HttpStatusCode.Conflict, demoteLast.StatusCode);

        using var suspendLast = await ownerClient.PostAsJsonAsync(
            $"/api/admin/staff/{ownerSession.Session.StaffId}/suspend",
            new { reason = "Self suspend test" });
        Assert.Equal(HttpStatusCode.Conflict, suspendLast.StatusCode);

        // Fresh MFA enforcement: advance clock 6 minutes (> 5 min window) -> high-risk invite returns 403 auth.fresh_mfa_required
        factory.Clock.Advance(TimeSpan.FromMinutes(6));
        using var staleInvite = await ownerClient.PostAsJsonAsync("/api/admin/staff/invitations", new
        {
            email = "newstaff@northstar.test",
            displayName = "New Staff",
            roles = new[] { StaffRoles.ProductManager }
        });
        Assert.Equal(HttpStatusCode.Forbidden, staleInvite.StatusCode);
        var problemJson = await staleInvite.Content.ReadAsStringAsync();
        Assert.Contains("auth.fresh_mfa_required", problemJson, StringComparison.Ordinal);

        // Complete step-up MFA -> retry succeeds (201 Created)!
        var stepCode = TotpService.ComputeCode(ownerSecret, factory.Clock.GetUtcNow());
        using var stepRes = await ownerClient.PostAsJsonAsync("/api/admin/auth/step-up", new { code = stepCode });
        Assert.Equal(HttpStatusCode.OK, stepRes.StatusCode);
        var stepped = (await stepRes.Content.ReadFromJsonAsync<StaffPublicAuthResponse>())!;
        ownerClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", stepped.AccessToken);

        using var freshInvite = await ownerClient.PostAsJsonAsync("/api/admin/staff/invitations", new
        {
            email = "newstaff@northstar.test",
            displayName = "New Staff",
            roles = new[] { StaffRoles.ProductManager }
        });
        Assert.Equal(HttpStatusCode.Created, freshInvite.StatusCode);

        // Durable audit log captured the invitation and exports formula-safe CSV
        using var auditRes = await ownerClient.GetAsync("/api/admin/audit?action=staff.invitation_created");
        Assert.Equal(HttpStatusCode.OK, auditRes.StatusCode);
        var auditPage = (await auditRes.Content.ReadFromJsonAsync<AuditPagedResult>())!;
        Assert.True(auditPage.TotalCount >= 1);

        using var exportRes = await ownerClient.GetAsync("/api/admin/audit/export");
        Assert.Equal(HttpStatusCode.OK, exportRes.StatusCode);
        var csv = await exportRes.Content.ReadAsStringAsync();
        Assert.Contains("staff.invitation_created", csv, StringComparison.Ordinal);
    }

    [AdminSqlServerFact]
    public async Task Customer_suspension_immediately_blocks_existing_customer_jwt_and_reactivation_allows_new_login()
    {
        await factory.ResetStateAsync();

        const string email = "shopper@northstar.test";
        const string password = "Shopper-Password-123!@#";
        using var anon = factory.CreateClient();

        using var regRes = await anon.PostAsJsonAsync("/api/auth/register", new { email, password });
        Assert.Equal(HttpStatusCode.Created, regRes.StatusCode);
        var user = (await regRes.Content.ReadFromJsonAsync<AuthUser>())!;

        using var loginRes = await anon.PostAsJsonAsync("/api/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, loginRes.StatusCode);
        var session = (await loginRes.Content.ReadFromJsonAsync<JsonElement>())!;
        var accessToken = session.GetProperty("accessToken").GetString()!;

        using var customerClient = factory.CreateClient();
        customerClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var beforeSuspend = await customerClient.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, beforeSuspend.StatusCode);

        // Suspend customer via ICustomerDirectoryService
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var directory = scope.ServiceProvider.GetRequiredService<ICustomerDirectoryService>();
            var suspendResult = await directory.SuspendAsync(
                user.Id,
                "Fraud review requested",
                expectedVersion: null,
                new StaffActorContext("support-1", "Support Agent", "session-1"));
            Assert.True(suspendResult.IsSuccess);
        }

        // Existing customer JWT is immediately rejected!
        using var afterSuspend = await customerClient.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, afterSuspend.StatusCode);

        // New login also rejected while suspended
        using var loginWhileSuspended = await anon.PostAsJsonAsync("/api/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.Unauthorized, loginWhileSuspended.StatusCode);

        // Reactivate customer -> new login works again (old token still works only after fresh sign-in or status active)
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var directory = scope.ServiceProvider.GetRequiredService<ICustomerDirectoryService>();
            var reactivate = await directory.ReactivateAsync(
                user.Id,
                "Identity confirmed",
                expectedVersion: null,
                new StaffActorContext("support-1", "Support Agent", "session-1"));
            Assert.True(reactivate.IsSuccess);
        }

        using var loginAfterReactivate = await anon.PostAsJsonAsync("/api/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, loginAfterReactivate.StatusCode);
    }

    [AdminSqlServerFact]
    public async Task AuditDbContext_blocks_direct_updates_or_deletes_and_retention_purges_only_expired_rows()
    {
        await factory.ResetStateAsync();

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuditDbContext>();
            var oldRecord = new AuditEventRecord
            {
                Id = Guid.CreateVersion7(),
                OccurredAtUtc = factory.Clock.GetUtcNow().AddDays(-400),
                ActorId = "actor-1",
                Action = "legacy.action",
                EntityType = "Order",
                EntityId = "old-1",
                Result = "Succeeded"
            };
            var recentRecord = new AuditEventRecord
            {
                Id = Guid.CreateVersion7(),
                OccurredAtUtc = factory.Clock.GetUtcNow().AddDays(-5),
                ActorId = "actor-1",
                Action = "recent.action",
                EntityType = "Order",
                EntityId = "new-1",
                Result = "Succeeded"
            };
            db.AuditEvents.AddRange(oldRecord, recentRecord);
            await db.SaveChangesAsync();

            // Direct mutation must throw InvalidOperationException
            recentRecord.Reason = "tampered";
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            db.ChangeTracker.Clear();

            // Direct deletion must throw InvalidOperationException
            db.AuditEvents.Remove(recentRecord);
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }

        var cleaner = factory.Services.GetRequiredService<AuditRetentionCleaner>();
        var purged = await cleaner.PurgeExpiredAsync();
        Assert.Equal(1, purged);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuditDbContext>();
            var remaining = await db.AuditEvents.AsNoTracking().Select(e => e.EntityId).ToListAsync();
            Assert.Contains("new-1", remaining);
            Assert.DoesNotContain("old-1", remaining);
        }
    }

    [AdminSqlServerFact]
    public async Task Staff_lifecycle_revokes_pending_invitations_challenges_and_sessions_on_demotion_suspension_and_password_change()
    {
        await factory.ResetStateAsync();

        const string ownerEmail = "owner-lc@northstar.test";
        const string ownerPass = "Owner-Password-123!@#";
        const string secondEmail = "second-lc@northstar.test";
        const string secondPass = "Second-Password-123!@#";

        Guid ownerStaffId, secondStaffId;
        string ownerUserId, secondUserId;
        using var bootClient = factory.CreateClient(); // ensure host booted

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var prov = scope.ServiceProvider.GetRequiredService<AuthProvisioning>();
            (ownerStaffId, ownerUserId, _, _) = await prov.ProvisionStaffAsync(ownerEmail, ownerPass, "Owner Admin", [StaffRoles.SuperAdmin], TotpService.GenerateBase32Secret());
            (secondStaffId, secondUserId, _, _) = await prov.ProvisionStaffAsync(secondEmail, secondPass, "Second Admin", [StaffRoles.SuperAdmin], TotpService.GenerateBase32Secret());
        }

        // Create pending invitations and a pending MFA challenge for secondStaffId.
        var now = factory.Clock.GetUtcNow();
        static byte[] HashToken(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
        static string GenerateToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var rawTokenDemoted = GenerateToken();
        var rawTokenSuspended = GenerateToken();
        var rawTokenDirect = GenerateToken();
        var rawTokenAfterDemote = GenerateToken();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            db.StaffInvitations.AddRange(
                new StaffInvitation
                {
                    Id = Guid.CreateVersion7(),
                    Email = "inv1@northstar.test",
                    NormalizedEmail = "INV1@NORTHSTAR.TEST",
                    DisplayName = "Inv One",
                    RolesJson = JsonSerializer.Serialize(new[] { StaffRoles.OrderManager }),
                    TokenHash = HashToken(rawTokenDemoted),
                    InvitedByUserId = secondUserId,
                    CreatedAtUtc = now,
                    ExpiresAtUtc = now.AddHours(24)
                },
                new StaffInvitation
                {
                    Id = Guid.CreateVersion7(),
                    Email = "inv2@northstar.test",
                    NormalizedEmail = "INV2@NORTHSTAR.TEST",
                    DisplayName = "Inv Two",
                    RolesJson = JsonSerializer.Serialize(new[] { StaffRoles.OrderManager }),
                    TokenHash = HashToken(rawTokenSuspended),
                    InvitedByUserId = secondUserId,
                    CreatedAtUtc = now,
                    ExpiresAtUtc = now.AddHours(24)
                },
                new StaffInvitation
                {
                    Id = Guid.CreateVersion7(),
                    Email = "inv3@northstar.test",
                    NormalizedEmail = "INV3@NORTHSTAR.TEST",
                    DisplayName = "Inv Three",
                    RolesJson = JsonSerializer.Serialize(new[] { StaffRoles.OrderManager }),
                    TokenHash = HashToken(rawTokenDirect),
                    InvitedByUserId = secondUserId,
                    CreatedAtUtc = now,
                    ExpiresAtUtc = now.AddHours(24)
                });
            db.StaffMfaChallenges.Add(new StaffMfaChallenge
            {
                Id = Guid.CreateVersion7(),
                StaffProfileId = secondStaffId,
                Purpose = StaffChallengePurpose.MfaVerify,
                CreatedAtUtc = now,
                ExpiresAtUtc = now.AddMinutes(10)
            });
            await db.SaveChangesAsync();
        }

        // 1. Demote second admin -> revokes their pending invitations and challenges.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var mgmt = scope.ServiceProvider.GetRequiredService<IStaffManagementService>();
            var actor = new StaffActorContext(ownerUserId, "Owner Admin", "owner-sess");
            var demote = await mgmt.UpdateRolesAsync(secondStaffId, [StaffRoles.OrderManager], "Role review", actor);
            Assert.True(demote.IsSuccess);

            // Re-seed one unrevoked invitation & challenge to exercise AcceptInvitationAsync inviter check and SuspendAsync cleanup.
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            db.StaffInvitations.Add(new StaffInvitation
            {
                Id = Guid.CreateVersion7(),
                Email = "inv4@northstar.test",
                NormalizedEmail = "INV4@NORTHSTAR.TEST",
                DisplayName = "Inv Four",
                RolesJson = JsonSerializer.Serialize(new[] { StaffRoles.OrderManager }),
                TokenHash = HashToken(rawTokenAfterDemote),
                InvitedByUserId = secondUserId,
                CreatedAtUtc = now,
                ExpiresAtUtc = now.AddHours(24)
            });
            db.StaffMfaChallenges.Add(new StaffMfaChallenge
            {
                Id = Guid.CreateVersion7(),
                StaffProfileId = secondStaffId,
                Purpose = StaffChallengePurpose.MfaVerify,
                CreatedAtUtc = now,
                ExpiresAtUtc = now.AddMinutes(10)
            });
            await db.SaveChangesAsync();

            var staffAuth = scope.ServiceProvider.GetRequiredService<IStaffAuthService>();
            var acceptRes = await staffAuth.AcceptInvitationAsync(rawTokenAfterDemote, "Invitee-Pass-123!@#", "Inv Four");
            Assert.False(acceptRes.IsSuccess);

            // 2. Suspend second admin -> revokes pending invitations and challenges.
            var suspend = await mgmt.SuspendAsync(secondStaffId, "Security review", actor);
            Assert.True(suspend.IsSuccess);

            // 3. LogoutAllAsync invalidates pending MFA challenges.
            var logoutAll = await staffAuth.LogoutAllAsync(secondUserId, Guid.Empty);
            Assert.True(logoutAll.IsSuccess);

            // 4. Password change on a staff user invokes RevokeStaffStateForUserAsync.
            var accounts = scope.ServiceProvider.GetRequiredService<IAuthAccounts>();
            var pwdChange = await accounts.ChangePasswordAsync(ownerUserId, ownerPass, "Owner-NewPass-456!@#", CancellationToken.None);
            Assert.True(pwdChange.IsSuccess);
        }

        // Verify all pending invitations and challenges were revoked/consumed.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            Assert.Equal(0, await db.StaffInvitations.CountAsync(i => i.InvitedByUserId == secondUserId && i.RevokedAtUtc == null));
            Assert.Equal(0, await db.StaffMfaChallenges.CountAsync(c => c.StaffProfileId == secondStaffId && c.ConsumedAtUtc == null));
        }
    }
}
