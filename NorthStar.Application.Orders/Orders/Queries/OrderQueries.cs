using FluentValidation;
using MediatR;
using NorthStar.Application.Orders.Abstractions;
using NorthStar.Application.Orders.Checkout;
using NorthStar.Domain.Orders.Enums;
using NorthStar.Domain.Orders.ValueObjects;

namespace NorthStar.Application.Orders.Queries;

// --- Get Order By Id (with ownership enforcement) ---

public sealed record GetOrderByIdQuery(Guid OrderId, string ActorUserId, bool IsAdmin)
    : OrdersRequest<OrderDetailsDto>;

public sealed class GetOrderByIdQueryValidator : AbstractValidator<GetOrderByIdQuery>
{
    public GetOrderByIdQueryValidator()
    {
        RuleFor(q => q.OrderId).NotEmpty();
        RuleFor(q => q.ActorUserId).CustomerIdRule();
    }
}

internal sealed class GetOrderByIdQueryHandler(IOrderReadRepository readRepository)
    : IRequestHandler<GetOrderByIdQuery, Result<OrderDetailsDto>>
{
    public async Task<Result<OrderDetailsDto>> Handle(GetOrderByIdQuery request, CancellationToken cancellationToken)
    {
        var order = await readRepository.GetByIdAsync(request.OrderId, cancellationToken);
        if (order is null)
            return Result<OrderDetailsDto>.Failure(OrdersErrors.OrderNotFound);

        if (!request.IsAdmin && !string.Equals(order.CustomerId, request.ActorUserId, StringComparison.Ordinal))
            return Result<OrderDetailsDto>.Failure(OrdersErrors.OrderNotFound);

        return Result<OrderDetailsDto>.Success(order);
    }
}

// --- Get Customer Orders (strictly isolated to authenticated customer) ---

public sealed record GetCustomerOrdersQuery(
    string CustomerId,
    int Page = 1,
    int PageSize = 20,
    OrderStatus? Status = null) : OrdersRequest<OrdersPagedResult<OrderSummaryDto>>;

public sealed class GetCustomerOrdersQueryValidator : AbstractValidator<GetCustomerOrdersQuery>
{
    public GetCustomerOrdersQueryValidator()
    {
        RuleFor(q => q.CustomerId).CustomerIdRule();
        RuleFor(q => q.Page).InclusiveBetween(1, int.MaxValue / 100);
        RuleFor(q => q.PageSize).InclusiveBetween(1, 100);
        RuleFor(q => q.Status).IsInEnum().When(q => q.Status.HasValue);
    }
}

internal sealed class GetCustomerOrdersQueryHandler(IOrderReadRepository readRepository)
    : IRequestHandler<GetCustomerOrdersQuery, Result<OrdersPagedResult<OrderSummaryDto>>>
{
    public async Task<Result<OrdersPagedResult<OrderSummaryDto>>> Handle(
        GetCustomerOrdersQuery request, CancellationToken cancellationToken)
    {
        var page = await readRepository.ListCustomerOrdersAsync(
            new CustomerOrderSearch(request.CustomerId, request.Page, request.PageSize, request.Status),
            cancellationToken);

        return Result<OrdersPagedResult<OrderSummaryDto>>.Success(page);
    }
}

// --- Get Admin Orders ---

public sealed record GetAdminOrdersQuery(AdminOrderSearch Search)
    : OrdersRequest<OrdersPagedResult<OrderSummaryDto>>;

public sealed class GetAdminOrdersQueryValidator : AbstractValidator<GetAdminOrdersQuery>
{
    public GetAdminOrdersQueryValidator()
    {
        RuleFor(q => q.Search).NotNull();
        RuleFor(q => q.Search.Page).InclusiveBetween(1, int.MaxValue / 100);
        RuleFor(q => q.Search.PageSize).InclusiveBetween(1, 100);
        RuleFor(q => q.Search.CustomerId).MaximumLength(CustomerId.MaxLength);
        RuleFor(q => q.Search.OrderNumber)
            .MaximumLength(OrderNumber.MaxLength)
            .Must(value => value!.Trim().All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-'))
            .When(q => !string.IsNullOrWhiteSpace(q.Search.OrderNumber))
            .WithMessage("OrderNumber may contain only ASCII letters, digits, and hyphens.");
        RuleFor(q => q.Search.Status).IsInEnum().When(q => q.Search.Status.HasValue);
        RuleFor(q => q.Search)
            .Must(s => !s.FromUtc.HasValue || !s.ToUtc.HasValue || s.FromUtc <= s.ToUtc)
            .WithMessage("FromUtc must be earlier than or equal to ToUtc.");
    }
}

internal sealed class GetAdminOrdersQueryHandler(IOrderReadRepository readRepository)
    : IRequestHandler<GetAdminOrdersQuery, Result<OrdersPagedResult<OrderSummaryDto>>>
{
    public async Task<Result<OrdersPagedResult<OrderSummaryDto>>> Handle(
        GetAdminOrdersQuery request, CancellationToken cancellationToken)
    {
        var page = await readRepository.ListAdminOrdersAsync(request.Search, cancellationToken);
        return Result<OrdersPagedResult<OrderSummaryDto>>.Success(page);
    }
}
