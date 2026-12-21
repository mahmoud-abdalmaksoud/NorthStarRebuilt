namespace NorthStar.Api.Common;

public static class AuthPolicies
{
    // Legacy & core constants
    public const string Admin = "AdminOnly";
    public const string AdminRole = "Admin";
    public const string SubjectClaim = "sub";

    // Staff authentication claims
    public const string TokenUseClaim = "token_use";
    public const string StaffTokenUseValue = "staff";
    public const string CustomerTokenUseValue = "customer";
    public const string SessionIdClaim = "sid";
    public const string PermissionVersionClaim = "pver";
    public const string PermissionClaim = "perm";
    public const string StaffRoleClaim = "staff_role";
    public const string StaffDisplayNameClaim = "staff_name";
    public const string MfaVerifiedAtClaim = "mfa_verified_at";
    public const string AmrClaim = "amr";
    public const string AmrMfaValue = "mfa";

    // Granular authorization policies
    public const string CustomerOnly = "CustomerOnly";
    public const string StaffAny = "StaffAny";
    public const string FreshMfa = "StaffFreshMfa";
    public const string DashboardView = "Perm.DashboardView";
    public const string OrdersRead = "Perm.OrdersRead";
    public const string OrdersManage = "Perm.OrdersManage";
    public const string OrdersRefund = "Perm.OrdersRefund";
    public const string CatalogRead = "Perm.CatalogRead";
    public const string CatalogManage = "Perm.CatalogManage";
    public const string InventoryRead = "Perm.InventoryRead";
    public const string InventoryManage = "Perm.InventoryManage";
    public const string InventoryReservationsManage = "Perm.InventoryReservationsManage";
    public const string CustomersRead = "Perm.CustomersRead";
    public const string CustomersManage = "Perm.CustomersManage";
    public const string ReportsSalesRead = "Perm.ReportsSalesRead";
    public const string ReportsOrdersRead = "Perm.ReportsOrdersRead";
    public const string ReportsCatalogRead = "Perm.ReportsCatalogRead";
    public const string ReportsInventoryRead = "Perm.ReportsInventoryRead";
    public const string ReportsCustomersRead = "Perm.ReportsCustomersRead";
    public const string ReportsRefundsRead = "Perm.ReportsRefundsRead";
    public const string ReportsWishlistRead = "Perm.ReportsWishlistRead";
    public const string ReportsExport = "Perm.ReportsExport";
    public const string StaffRead = "Perm.StaffRead";
    public const string StaffManage = "Perm.StaffManage";
    public const string AuditRead = "Perm.AuditRead";
    public const string AuditExport = "Perm.AuditExport";
    public const string SystemHealthRead = "Perm.SystemHealthRead";

    // Rate limits & CORS
    public const string CredentialRateLimit = "CredentialRequests";
    public const string CheckoutRateLimit = "CheckoutAndPayments";
    public const string CatalogSearchRateLimit = "CatalogSearch";
    public const string WebhookRateLimit = "PaymentWebhooks";
    public const string HealthProbeRateLimit = "HealthProbes";
    public const string OAuthClient = "OAuthClient";
    public const string SpaClient = "SpaClient";
}
