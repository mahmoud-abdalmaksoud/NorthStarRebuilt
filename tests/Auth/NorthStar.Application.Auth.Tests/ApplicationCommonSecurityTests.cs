using NorthStar.Application.Common;
using NorthStar.Application.Common.Auditing;
using NorthStar.Application.Common.Security;
using Xunit;

namespace NorthStar.Application.Auth.Tests;

public sealed class ApplicationCommonSecurityTests
{
    [Fact]
    public void AuditPayloadSanitizer_redacts_sensitive_keys_masks_emails_scrubs_inline_secrets_and_bounds_depth_and_size()
    {
        Assert.Null(AuditPayloadSanitizer.SanitizeToJson(null));
        Assert.Null(AuditPayloadSanitizer.SanitizeToJson(new Dictionary<string, object?>()));
        Assert.Null(AuditPayloadSanitizer.SanitizeText("   "));

        var fakeJwt = string.Concat("eyJhbGciOiJIUzI1NiJ9", ".", "eyJzdWIiOiJ1c2VyLTEifQ", ".", "signature123456");
        var fakeStripe = string.Concat("sk", "_test_", "1234567890abcdef");
        var deep = new Dictionary<string, object?>
        {
            ["lvl1"] = new Dictionary<string, object?>
            {
                ["lvl2"] = new Dictionary<string, object?>
                {
                    ["lvl3"] = new Dictionary<string, object?>
                    {
                        ["lvl4"] = new Dictionary<string, object?> { ["leaf"] = "too-deep" }
                    }
                }
            }
        };

        var payload = new Dictionary<string, object?>
        {
            ["   "] = "ignored",
            ["customerEmail"] = "alice@example.test",
            ["altEmail"] = 12345,
            ["passwordHash"] = "super-secret",
            ["totpSecret"] = "BASE32",
            ["api_key"] = "key-123",
            ["postalCode"] = "11511",
            ["note"] = $"Header Bearer abc.def-123 and {fakeJwt} and {fakeStripe}",
            ["count"] = 42,
            ["kind"] = ErrorKind.Forbidden,
            ["tags"] = Enumerable.Range(1, 60).Select(i => $"tag-{i}").ToArray(),
            ["nested"] = new Dictionary<string, object?>
            {
                ["contactEmail"] = "bob@example.test",
                ["cardNumber"] = "4111111111111111",
                ["safe"] = "ok"
            },
            ["deep"] = deep
        };

        var json = AuditPayloadSanitizer.SanitizeToJson(payload)!;

        Assert.Contains("a***@example.test", json);
        Assert.Contains("b***@example.test", json);
        Assert.DoesNotContain("alice@example.test", json);
        Assert.DoesNotContain("super-secret", json);
        Assert.DoesNotContain("BASE32", json);
        Assert.DoesNotContain("key-123", json);
        Assert.DoesNotContain("11511", json);
        Assert.DoesNotContain("4111111111111111", json);
        Assert.DoesNotContain(fakeJwt, json);
        Assert.DoesNotContain(fakeStripe, json);
        Assert.Contains("Bearer [REDACTED]", json);
        Assert.Contains("\"Forbidden\"", json);
        Assert.Contains("tag-50", json);
        Assert.DoesNotContain("tag-51", json);
        Assert.DoesNotContain("too-deep", json);

        var longText = AuditPayloadSanitizer.SanitizeText(new string('z', 600), maxLength: 50);
        Assert.Equal(50, longText!.Length);

        var hugeJson = AuditPayloadSanitizer.SanitizeToJson(
            Enumerable.Range(0, 40).ToDictionary(i => $"k{i}", i => (object?)new string('x', 400)))!;
        Assert.Equal(8000, hugeJson.Length);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("plain", "plain")]
    [InlineData("=SUM(A1:A2)", "'=SUM(A1:A2)")]
    [InlineData("+1234", "'+1234")]
    [InlineData("-cmd", "'-cmd")]
    [InlineData("@mention", "'@mention")]
    [InlineData("\tformula", "'\tformula")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("=1,2", "\"'=1,2\"")]
    public void CsvSanitizer_neutralizes_formulas_and_escapes_delimiters(string? input, string expected) =>
        Assert.Equal(expected, CsvSanitizer.EscapeCell(input));

    [Fact]
    public void CsvSanitizer_BuildCsv_and_JoinRow_format_rows_invariantly()
    {
        var csv = CsvSanitizer.BuildCsv(["H1", "H2"], [["a", "=1+1"]]);
        Assert.Contains("H1,H2", csv);
        Assert.Contains("a,'=1+1", csv);

        var row = CsvSanitizer.JoinRow("item", 12.50m, null);
        Assert.Equal("item,12.50,", row);
    }

    [Theory]
    [InlineData(null, "[REDACTED]")]
    [InlineData("", "[REDACTED]")]
    [InlineData("no-at-sign", "[REDACTED]")]
    [InlineData("@domain.test", "[REDACTED]")]
    [InlineData("user@", "[REDACTED]")]
    [InlineData("a@domain.test", "*@domain.test")]
    [InlineData("  alice@domain.test  ", "a***@domain.test")]
    public void LogDataMasker_masks_emails_consistently(string? email, string expected) =>
        Assert.Equal(expected, LogDataMasker.MaskEmail(email));

    [Fact]
    public void StaffRolePermissions_resolves_role_permissions_and_ignores_unknown_or_blank_roles()
    {
        Assert.Empty(StaffRolePermissions.GetPermissionsForRole("UnknownRole"));
        Assert.Empty(StaffRolePermissions.ResolvePermissions(["", "   ", "UnknownRole"]));

        var super = StaffRolePermissions.ResolvePermissions([StaffRoles.SuperAdmin]);
        Assert.Equal(AdminPermissions.All.Count, super.Count);
        Assert.Contains(AdminPermissions.StaffManage, super);
        Assert.Contains(AdminPermissions.AuditExport, super);

        var combined = StaffRolePermissions.ResolvePermissions([StaffRoles.CustomerSupport, StaffRoles.AnalyticsViewer]);
        Assert.Contains(AdminPermissions.CustomersManage, combined);
        Assert.Contains(AdminPermissions.ReportsSalesRead, combined);
        Assert.DoesNotContain(AdminPermissions.StaffManage, combined);
    }
}
