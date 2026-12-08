using System.Collections.Frozen;

namespace NorthStar.Application.Common.Security;

public static class StaffRoles
{
    public const string SuperAdmin = "SuperAdmin";
    public const string OrderManager = "OrderManager";
    public const string ProductManager = "ProductManager";
    public const string InventoryManager = "InventoryManager";
    public const string CustomerSupport = "CustomerSupport";
    public const string AnalyticsViewer = "AnalyticsViewer";

    public static readonly IReadOnlyList<string> All =
    [
        SuperAdmin,
        OrderManager,
        ProductManager,
        InventoryManager,
        CustomerSupport,
        AnalyticsViewer
    ];

    public static bool IsValid(string? role) =>
        !string.IsNullOrWhiteSpace(role) && All.Contains(role.Trim(), StringComparer.Ordinal);
}

public static class AdminPermissions
{
    public const string DashboardView = "dashboard.view";
    public const string OrdersRead = "orders.read";
    public const string OrdersManage = "orders.manage";
    public const string OrdersRefund = "orders.refund";
    public const string CatalogRead = "catalog.read";
    public const string CatalogManage = "catalog.manage";
    public const string InventoryRead = "inventory.read";
    public const string InventoryManage = "inventory.manage";
    public const string InventoryReservationsManage = "inventory.reservations.manage";
    public const string CustomersRead = "customers.read";
    public const string CustomersManage = "customers.manage";
    public const string ReportsSalesRead = "reports.sales.read";
    public const string ReportsOrdersRead = "reports.orders.read";
    public const string ReportsCatalogRead = "reports.catalog.read";
    public const string ReportsInventoryRead = "reports.inventory.read";
    public const string ReportsCustomersRead = "reports.customers.read";
    public const string ReportsRefundsRead = "reports.refunds.read";
    public const string ReportsWishlistRead = "reports.wishlist.read";
    public const string ReportsExport = "reports.export";
    public const string StaffRead = "staff.read";
    public const string StaffManage = "staff.manage";
    public const string AuditRead = "audit.read";
    public const string AuditExport = "audit.export";
    public const string SystemHealthRead = "system.health.read";

    public static readonly IReadOnlyList<string> All =
    [
        DashboardView,
        OrdersRead,
        OrdersManage,
        OrdersRefund,
        CatalogRead,
        CatalogManage,
        InventoryRead,
        InventoryManage,
        InventoryReservationsManage,
        CustomersRead,
        CustomersManage,
        ReportsSalesRead,
        ReportsOrdersRead,
        ReportsCatalogRead,
        ReportsInventoryRead,
        ReportsCustomersRead,
        ReportsRefundsRead,
        ReportsWishlistRead,
        ReportsExport,
        StaffRead,
        StaffManage,
        AuditRead,
        AuditExport,
        SystemHealthRead
    ];
}

public static class StaffRolePermissions
{
    private static readonly FrozenDictionary<string, IReadOnlyList<string>> Matrix =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [StaffRoles.SuperAdmin] = AdminPermissions.All,
            [StaffRoles.OrderManager] =
            [
                AdminPermissions.DashboardView,
                AdminPermissions.OrdersRead,
                AdminPermissions.OrdersManage,
                AdminPermissions.InventoryRead,
                AdminPermissions.ReportsOrdersRead,
                AdminPermissions.ReportsExport
            ],
            [StaffRoles.ProductManager] =
            [
                AdminPermissions.DashboardView,
                AdminPermissions.CatalogRead,
                AdminPermissions.CatalogManage,
                AdminPermissions.InventoryRead,
                AdminPermissions.ReportsCatalogRead,
                AdminPermissions.ReportsWishlistRead,
                AdminPermissions.ReportsExport
            ],
            [StaffRoles.InventoryManager] =
            [
                AdminPermissions.DashboardView,
                AdminPermissions.OrdersRead,
                AdminPermissions.CatalogRead,
                AdminPermissions.InventoryRead,
                AdminPermissions.InventoryManage,
                AdminPermissions.InventoryReservationsManage,
                AdminPermissions.ReportsInventoryRead,
                AdminPermissions.ReportsExport
            ],
            [StaffRoles.CustomerSupport] =
            [
                AdminPermissions.DashboardView,
                AdminPermissions.OrdersRead,
                AdminPermissions.CustomersRead,
                AdminPermissions.CustomersManage,
                AdminPermissions.ReportsCustomersRead
            ],
            [StaffRoles.AnalyticsViewer] =
            [
                AdminPermissions.DashboardView,
                AdminPermissions.ReportsSalesRead,
                AdminPermissions.ReportsOrdersRead,
                AdminPermissions.ReportsCatalogRead,
                AdminPermissions.ReportsInventoryRead,
                AdminPermissions.ReportsCustomersRead,
                AdminPermissions.ReportsRefundsRead,
                AdminPermissions.ReportsWishlistRead,
                AdminPermissions.ReportsExport
            ]
        }.ToFrozenDictionary(StringComparer.Ordinal);

    public static IReadOnlyList<string> GetPermissionsForRole(string role) =>
        Matrix.TryGetValue(role, out var permissions) ? permissions : [];

    public static IReadOnlyList<string> ResolvePermissions(IEnumerable<string> roles)
    {
        var result = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var role in roles)
        {
            if (string.IsNullOrWhiteSpace(role)) continue;
            if (Matrix.TryGetValue(role.Trim(), out var permissions))
            {
                foreach (var permission in permissions)
                    result.Add(permission);
            }
        }

        return result.ToArray();
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> AllRoleDefinitions => Matrix;
}
