using NorthStar.Application.Auth.Staff;
using NorthStar.Application.Common;
using NorthStar.Application.Orders.Admin;
using NorthStar.Application.Orders.Queries;
using NorthStar.Application.Payments.Contracts;

namespace NorthStar.Application.Admin.Customers;

public sealed record AdminCustomerListItemDto(
    string UserId,
    string Email,
    string? FullName,
    DateTimeOffset? RegisteredAtUtc,
    bool IsRegistrationDateUnknown,
    string Status,
    DateTimeOffset? SuspendedAtUtc,
    string? SuspensionReason,
    int OrderCount,
    int PaidOrderCount,
    decimal ConfirmedGrossSpend,
    decimal ConfirmedRefunds,
    decimal ConfirmedNetSpend,
    DateTime? LastOrderAtUtc);

public sealed record AdminCustomerPageDto(
    IReadOnlyList<AdminCustomerListItemDto> Items,
    int Page,
    int PageSize,
    int TotalCount);

public sealed record AdminCustomerDetailDto(
    string UserId,
    string Email,
    string? FullName,
    DateTimeOffset? RegisteredAtUtc,
    bool IsRegistrationDateUnknown,
    string Status,
    DateTimeOffset? SuspendedAtUtc,
    string? SuspensionReason,
    int OrderCount,
    int PaidOrderCount,
    decimal ConfirmedGrossSpend,
    decimal ConfirmedRefunds,
    decimal ConfirmedNetSpend,
    DateTime? LastOrderAtUtc,
    IReadOnlyList<CustomerStatusHistoryRecord> StatusHistory,
    OrdersPagedResult<AdminOrderListItemDto> RecentOrders);

public interface IAdminCustomersService
{
    Task<AdminCustomerPageDto> ListAsync(CustomerDirectoryFilter filter, CancellationToken cancellationToken = default);
    Task<AdminCustomerDetailDto?> GetDetailAsync(string customerId, int ordersPage = 1, int ordersPageSize = 10, CancellationToken cancellationToken = default);
    Task<Result<AdminCustomerDetailDto>> SuspendAsync(string customerId, string reason, StaffActorContext actor, CancellationToken cancellationToken = default);
    Task<Result<AdminCustomerDetailDto>> ReactivateAsync(string customerId, string reason, StaffActorContext actor, CancellationToken cancellationToken = default);
}

internal sealed class AdminCustomersService(
    ICustomerDirectoryService customerDirectory,
    IOrdersReportingService ordersReporting,
    IPaymentsReportingService paymentsReporting) : IAdminCustomersService
{
    public async Task<AdminCustomerPageDto> ListAsync(
        CustomerDirectoryFilter filter,
        CancellationToken cancellationToken = default)
    {
        var page = await customerDirectory.SearchAsync(filter, cancellationToken);
        if (page.Items.Count == 0)
            return new AdminCustomerPageDto([], page.Page, page.PageSize, page.TotalCount);

        var ids = page.Items.Select(c => c.UserId).ToArray();
        var orderMetrics = await ordersReporting.GetCustomerMetricsAsync(ids, cancellationToken);
        var spendMetrics = await paymentsReporting.GetCustomerSpendingAsync(ids, cancellationToken);

        var items = page.Items.Select(c =>
        {
            orderMetrics.TryGetValue(c.UserId, out var om);
            spendMetrics.TryGetValue(c.UserId, out var sm);
            var gross = sm?.ConfirmedGrossSpend ?? om?.BookedSpend ?? 0m;
            var refunds = sm?.ConfirmedRefunds ?? 0m;
            var net = sm?.ConfirmedNetSpend ?? (gross - refunds);
            return new AdminCustomerListItemDto(
                c.UserId,
                c.Email,
                c.FullName,
                c.RegisteredAtUtc,
                c.IsRegistrationDateUnknown,
                c.Status,
                c.SuspendedAtUtc,
                c.SuspensionReason,
                om?.TotalOrderCount ?? 0,
                om?.PaidOrderCount ?? 0,
                gross,
                refunds,
                net,
                om?.LastOrderAtUtc);
        }).ToArray();

        return new AdminCustomerPageDto(items, page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<AdminCustomerDetailDto?> GetDetailAsync(
        string customerId,
        int ordersPage = 1,
        int ordersPageSize = 10,
        CancellationToken cancellationToken = default)
    {
        var record = await customerDirectory.GetByIdAsync(customerId, cancellationToken);
        if (record is null)
            return null;

        var orderMetrics = await ordersReporting.GetCustomerMetricsAsync([customerId], cancellationToken);
        var spendMetrics = await paymentsReporting.GetCustomerSpendingAsync([customerId], cancellationToken);
        var orders = await ordersReporting.ListForCustomerAsync(customerId, ordersPage, ordersPageSize, cancellationToken);

        orderMetrics.TryGetValue(customerId, out var om);
        spendMetrics.TryGetValue(customerId, out var sm);
        var gross = sm?.ConfirmedGrossSpend ?? om?.BookedSpend ?? 0m;
        var refunds = sm?.ConfirmedRefunds ?? 0m;
        var net = sm?.ConfirmedNetSpend ?? (gross - refunds);

        return new AdminCustomerDetailDto(
            record.UserId,
            record.Email,
            record.FullName,
            record.RegisteredAtUtc,
            record.IsRegistrationDateUnknown,
            record.Status,
            record.SuspendedAtUtc,
            record.SuspensionReason,
            om?.TotalOrderCount ?? 0,
            om?.PaidOrderCount ?? 0,
            gross,
            refunds,
            net,
            om?.LastOrderAtUtc,
            record.StatusHistory,
            orders);
    }

    public async Task<Result<AdminCustomerDetailDto>> SuspendAsync(
        string customerId,
        string reason,
        StaffActorContext actor,
        CancellationToken cancellationToken = default)
    {
        var result = await customerDirectory.SuspendAsync(customerId, reason, null, actor, cancellationToken);
        if (!result.IsSuccess)
            return Result<AdminCustomerDetailDto>.Failure(result.Errors);
        var detail = await GetDetailAsync(customerId, 1, 10, cancellationToken);
        return detail is null
            ? Result<AdminCustomerDetailDto>.Failure(new Error("customers.not_found", "Customer was not found.", ErrorKind.NotFound))
            : Result<AdminCustomerDetailDto>.Success(detail);
    }

    public async Task<Result<AdminCustomerDetailDto>> ReactivateAsync(
        string customerId,
        string reason,
        StaffActorContext actor,
        CancellationToken cancellationToken = default)
    {
        var result = await customerDirectory.ReactivateAsync(customerId, reason, null, actor, cancellationToken);
        if (!result.IsSuccess)
            return Result<AdminCustomerDetailDto>.Failure(result.Errors);
        var detail = await GetDetailAsync(customerId, 1, 10, cancellationToken);
        return detail is null
            ? Result<AdminCustomerDetailDto>.Failure(new Error("customers.not_found", "Customer was not found.", ErrorKind.NotFound))
            : Result<AdminCustomerDetailDto>.Success(detail);
    }
}
