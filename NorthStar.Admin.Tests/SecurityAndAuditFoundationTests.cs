using NorthStar.Application.Common;
using NorthStar.Application.Common.Auditing;
using NorthStar.Application.Common.Security;
using Xunit;

namespace NorthStar.Admin.Tests;

public sealed class SecurityAndAuditFoundationTests
{
    [Fact]
    public void SuperAdmin_has_all_defined_admin_permissions()
    {
        var resolved = StaffRolePermissions.ResolvePermissions([StaffRoles.SuperAdmin]);
        foreach (var permission in AdminPermissions.All)
        {
            Assert.Contains(permission, resolved);
        }
    }

    [Fact]
    public void OrderManager_can_manage_orders_but_cannot_issue_refunds_or_manage_staff()
    {
        var resolved = StaffRolePermissions.ResolvePermissions([StaffRoles.OrderManager]);
        Assert.Contains(AdminPermissions.DashboardView, resolved);
        Assert.Contains(AdminPermissions.OrdersRead, resolved);
        Assert.Contains(AdminPermissions.OrdersManage, resolved);
        Assert.DoesNotContain(AdminPermissions.OrdersRefund, resolved);
        Assert.DoesNotContain(AdminPermissions.StaffManage, resolved);
        Assert.DoesNotContain(AdminPermissions.AuditRead, resolved);
    }

    [Fact]
    public void AnalyticsViewer_is_read_only_and_has_no_mutation_permissions()
    {
        var resolved = StaffRolePermissions.ResolvePermissions([StaffRoles.AnalyticsViewer]);
        Assert.Contains(AdminPermissions.DashboardView, resolved);
        Assert.Contains(AdminPermissions.ReportsSalesRead, resolved);
        Assert.Contains(AdminPermissions.ReportsExport, resolved);
        Assert.DoesNotContain(AdminPermissions.OrdersManage, resolved);
        Assert.DoesNotContain(AdminPermissions.OrdersRefund, resolved);
        Assert.DoesNotContain(AdminPermissions.CatalogManage, resolved);
        Assert.DoesNotContain(AdminPermissions.InventoryManage, resolved);
        Assert.DoesNotContain(AdminPermissions.CustomersManage, resolved);
        Assert.DoesNotContain(AdminPermissions.StaffManage, resolved);
    }

    [Fact]
    public void Multi_role_assignment_computes_union_and_ignores_unknown_roles()
    {
        var resolved = StaffRolePermissions.ResolvePermissions([StaffRoles.ProductManager, StaffRoles.InventoryManager, "NonExistentRole"]);
        Assert.Contains(AdminPermissions.CatalogManage, resolved);
        Assert.Contains(AdminPermissions.InventoryManage, resolved);
        Assert.DoesNotContain(AdminPermissions.StaffManage, resolved);
    }

    [Fact]
    public void AuditPayloadSanitizer_redacts_secrets_tokens_and_sensitive_fields_while_preserving_safe_metadata()
    {
        var payload = new Dictionary<string, object?>
        {
            ["status"] = "Shipped",
            ["carrier"] = "UPS",
            ["password"] = "SuperSecret123!",
            ["totpSecret"] = "JBSWY3DPEHPK3PXP",
            ["refreshToken"] = "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.signature",
            ["notes"] = "Bearer eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.signature",
            ["email"] = "customer@example.com"
        };

        var json = AuditPayloadSanitizer.SanitizeToJson(payload);
        Assert.NotNull(json);
        Assert.Contains("Shipped", json, StringComparison.Ordinal);
        Assert.Contains("UPS", json, StringComparison.Ordinal);
        Assert.DoesNotContain("SuperSecret123!", json, StringComparison.Ordinal);
        Assert.DoesNotContain("JBSWY3DPEHPK3PXP", json, StringComparison.Ordinal);
        Assert.DoesNotContain("eyJhbGciOiJIUzI1NiJ9", json, StringComparison.Ordinal);
        Assert.DoesNotContain("customer@example.com", json, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("=SUM(A1:A2)", "'=SUM(A1:A2)")]
    [InlineData("+1+2", "'+1+2")]
    [InlineData("-cmd|' /C calc'!A0", "'-cmd|' /C calc'!A0")]
    [InlineData("@IMPORTXML()", "'@IMPORTXML()")]
    [InlineData("\t=1+1", "'\t=1+1")]
    [InlineData("Plain Product, \"Large\"", "\"Plain Product, \"\"Large\"\"\"")]
    public void CsvSanitizer_neutralizes_spreadsheet_formulas_and_escapes_rfc4180(string input, string expected)
    {
        Assert.Equal(expected, CsvSanitizer.EscapeCell(input));
    }
}
