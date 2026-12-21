using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Orders.Abstractions;
using NorthStar.Application.Orders.Checkout;
using NorthStar.Application.Orders.Queries;
using NorthStar.Domain.Orders;
using NorthStar.Domain.Orders.Enums;
using NorthStar.Domain.Orders.ValueObjects;

namespace NorthStar.Application.Orders.Commands;

// --- Start Processing (Paid -> Processing) ---

public sealed record StartOrderProcessingCommand(Guid OrderId, string ActorUserId) : OrdersRequest<OrderDetailsDto>;

public sealed class StartOrderProcessingCommandValidator : AbstractValidator<StartOrderProcessingCommand>
{
    public StartOrderProcessingCommandValidator()
    {
        RuleFor(c => c.OrderId).NotEmpty();
        RuleFor(c => c.ActorUserId).CustomerIdRule();
    }
}

internal sealed class StartOrderProcessingCommandHandler(
    IOrderRepository orderRepository,
    OrdersCommandExecutor executor,
    TimeProvider timeProvider,
    ILogger<StartOrderProcessingCommandHandler>? logger = null)
    : IRequestHandler<StartOrderProcessingCommand, Result<OrderDetailsDto>>
{
    private readonly ILogger<StartOrderProcessingCommandHandler> _logger = logger ?? NullLogger<StartOrderProcessingCommandHandler>.Instance;

    public async Task<Result<OrderDetailsDto>> Handle(StartOrderProcessingCommand request, CancellationToken cancellationToken)
    {
        var result = await executor.ExecuteAsync(async ct =>
        {
            var order = await orderRepository.GetForUpdateAsync(OrderId.From(request.OrderId), ct);
            if (order is null)
                return Result<OrderDetailsDto>.Failure(OrdersErrors.OrderNotFound);

            var canStartProcessing =
                (order.Status == OrderStatus.Paid && order.PaymentStatus == PaymentStatus.Captured) ||
                (order.PaymentMethod == PaymentMethod.CashOnDelivery &&
                 order.Status == OrderStatus.PendingPayment &&
                 order.PaymentStatus == PaymentStatus.Pending);

            if (!canStartProcessing)
                return Result<OrderDetailsDto>.Failure(OrdersErrors.InvalidStatusTransition);

            order.StartProcessing(timeProvider.GetUtcNow().UtcDateTime);
            return Result<OrderDetailsDto>.Success(OrderMapper.ToDetailsDto(order));
        }, cancellationToken);

        if (result.IsSuccess)
        {
            _logger.LogInformation("Order moved to Processing. OrderId={OrderId}, ActorUserId={ActorUserId}", request.OrderId, request.ActorUserId);
        }
        else
        {
            _logger.LogWarning("Start order processing failed. OrderId={OrderId}, ActorUserId={ActorUserId}, ErrorCodes={ErrorCodes}",
                request.OrderId, request.ActorUserId, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}

// --- Ship Order (Processing -> Shipped) ---

public sealed record ShipOrderCommand(
    Guid OrderId,
    string? Carrier,
    string? TrackingNumber,
    string ActorUserId) : OrdersRequest<OrderDetailsDto>;

public sealed class ShipOrderCommandValidator : AbstractValidator<ShipOrderCommand>
{
    public ShipOrderCommandValidator()
    {
        RuleFor(c => c.OrderId).NotEmpty();
        RuleFor(c => c.Carrier).MaximumLength(Order.ShippingCarrierMaxLength);
        RuleFor(c => c.TrackingNumber).MaximumLength(Order.ShippingTrackingNumberMaxLength);
        RuleFor(c => c.ActorUserId).CustomerIdRule();
    }
}

internal sealed class ShipOrderCommandHandler(
    IOrderRepository orderRepository,
    OrdersCommandExecutor executor,
    TimeProvider timeProvider,
    ILogger<ShipOrderCommandHandler>? logger = null)
    : IRequestHandler<ShipOrderCommand, Result<OrderDetailsDto>>
{
    private readonly ILogger<ShipOrderCommandHandler> _logger = logger ?? NullLogger<ShipOrderCommandHandler>.Instance;

    public async Task<Result<OrderDetailsDto>> Handle(ShipOrderCommand request, CancellationToken cancellationToken)
    {
        var result = await executor.ExecuteAsync(async ct =>
        {
            var order = await orderRepository.GetForUpdateAsync(OrderId.From(request.OrderId), ct);
            if (order is null)
                return Result<OrderDetailsDto>.Failure(OrdersErrors.OrderNotFound);

            if (order.Status != OrderStatus.Processing)
                return Result<OrderDetailsDto>.Failure(OrdersErrors.InvalidStatusTransition);

            order.MarkAsShipped(request.Carrier, request.TrackingNumber, timeProvider.GetUtcNow().UtcDateTime);
            return Result<OrderDetailsDto>.Success(OrderMapper.ToDetailsDto(order));
        }, cancellationToken);

        if (result.IsSuccess)
        {
            _logger.LogInformation("Order shipped. OrderId={OrderId}, Carrier={Carrier}, ActorUserId={ActorUserId}",
                request.OrderId, request.Carrier, request.ActorUserId);
        }
        else
        {
            _logger.LogWarning("Ship order failed. OrderId={OrderId}, ActorUserId={ActorUserId}, ErrorCodes={ErrorCodes}",
                request.OrderId, request.ActorUserId, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}

// --- Deliver Order (Shipped -> Delivered) ---

public sealed record DeliverOrderCommand(Guid OrderId, string ActorUserId) : OrdersRequest<OrderDetailsDto>;

public sealed class DeliverOrderCommandValidator : AbstractValidator<DeliverOrderCommand>
{
    public DeliverOrderCommandValidator()
    {
        RuleFor(c => c.OrderId).NotEmpty();
        RuleFor(c => c.ActorUserId).CustomerIdRule();
    }
}

internal sealed class DeliverOrderCommandHandler(
    IOrderRepository orderRepository,
    OrdersCommandExecutor executor,
    TimeProvider timeProvider,
    ILogger<DeliverOrderCommandHandler>? logger = null)
    : IRequestHandler<DeliverOrderCommand, Result<OrderDetailsDto>>
{
    private readonly ILogger<DeliverOrderCommandHandler> _logger = logger ?? NullLogger<DeliverOrderCommandHandler>.Instance;

    public async Task<Result<OrderDetailsDto>> Handle(DeliverOrderCommand request, CancellationToken cancellationToken)
    {
        var result = await executor.ExecuteAsync(async ct =>
        {
            var order = await orderRepository.GetForUpdateAsync(OrderId.From(request.OrderId), ct);
            if (order is null)
                return Result<OrderDetailsDto>.Failure(OrdersErrors.OrderNotFound);

            if (order.Status != OrderStatus.Shipped)
                return Result<OrderDetailsDto>.Failure(OrdersErrors.InvalidStatusTransition);

            order.MarkAsDelivered(timeProvider.GetUtcNow().UtcDateTime);
            return Result<OrderDetailsDto>.Success(OrderMapper.ToDetailsDto(order));
        }, cancellationToken);

        if (result.IsSuccess)
        {
            _logger.LogInformation("Order delivered. OrderId={OrderId}, ActorUserId={ActorUserId}", request.OrderId, request.ActorUserId);
        }
        else
        {
            _logger.LogWarning("Deliver order failed. OrderId={OrderId}, ActorUserId={ActorUserId}, ErrorCodes={ErrorCodes}",
                request.OrderId, request.ActorUserId, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}

// --- Refund Order (Paid | Processing | Shipped | Delivered -> Refunded) ---

public sealed record RefundOrderCommand(
    Guid OrderId,
    string Reason,
    string ActorUserId) : OrdersRequest<OrderDetailsDto>;

public sealed class RefundOrderCommandValidator : AbstractValidator<RefundOrderCommand>
{
    public RefundOrderCommandValidator()
    {
        RuleFor(c => c.OrderId).NotEmpty();
        RuleFor(c => c.Reason).NotEmpty().MaximumLength(Order.ReasonMaxLength);
        RuleFor(c => c.ActorUserId).CustomerIdRule();
    }
}

internal sealed class RefundOrderCommandHandler(
    IOrderReadRepository readRepository,
    IOrderRepository orderRepository,
    OrdersCommandExecutor executor,
    IPaymentGateway paymentGateway,
    TimeProvider timeProvider,
    ILogger<RefundOrderCommandHandler> logger)
    : IRequestHandler<RefundOrderCommand, Result<OrderDetailsDto>>
{
    public async Task<Result<OrderDetailsDto>> Handle(RefundOrderCommand request, CancellationToken cancellationToken)
    {
        // Step 1: Read order outside DB transaction to verify refund eligibility before calling external gateway.
        var snapshot = await readRepository.GetByIdAsync(request.OrderId, cancellationToken);
        if (snapshot is null)
            return Result<OrderDetailsDto>.Failure(OrdersErrors.OrderNotFound);

        if (snapshot.PaymentMethod == PaymentMethod.CashOnDelivery)
            return Result<OrderDetailsDto>.Failure(OrdersErrors.CodRefundNotAllowed);

        if (!IsRefundableStatus(snapshot.Status) || snapshot.PaymentStatus != PaymentStatus.Captured ||
            string.IsNullOrWhiteSpace(snapshot.PaymentIntentId))
        {
            return Result<OrderDetailsDto>.Failure(OrdersErrors.InvalidStatusTransition);
        }

        // Step 2: Execute payment refund OUTSIDE any DB transaction with deterministic idempotency key.
        var amount = Money.From(snapshot.TotalAmount, Currency.From(snapshot.Currency));
        Result<RefundPaymentResult> refundResult;
        try
        {
            refundResult = await paymentGateway.RefundAsync(
                new RefundPaymentRequest(
                    snapshot.Id,
                    snapshot.PaymentIntentId,
                    amount,
                    request.Reason,
                    $"refund-{snapshot.Id:N}"),
                cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Payment gateway refund threw an exception for order {OrderId}.", request.OrderId);
            return Result<OrderDetailsDto>.Failure(OrdersErrors.PaymentRefundFailed);
        }

        if (!refundResult.IsSuccess)
        {
            logger.LogWarning("Payment gateway refund failed for order {OrderId}. ErrorCodes={ErrorCodes}",
                request.OrderId, string.Join(",", refundResult.Errors.Select(e => e.Code)));
            return Result<OrderDetailsDto>.Failure(OrdersErrors.PaymentRefundFailed);
        }

        // Step 3: Transition order state atomically in OrdersDbContext.
        var orderResult = await executor.ExecuteAsync(async ct =>
        {
            var order = await orderRepository.GetForUpdateAsync(OrderId.From(request.OrderId), ct);
            if (order is null)
                return Result<OrderDetailsDto>.Failure(OrdersErrors.OrderNotFound);

            if (order.Status == OrderStatus.Refunded)
                return Result<OrderDetailsDto>.Success(OrderMapper.ToDetailsDto(order));

            if (!IsRefundableStatus(order.Status) || order.PaymentStatus != PaymentStatus.Captured)
                return Result<OrderDetailsDto>.Failure(OrdersErrors.InvalidStatusTransition);

            order.MarkAsRefunded(request.Reason, timeProvider.GetUtcNow().UtcDateTime);
            return Result<OrderDetailsDto>.Success(OrderMapper.ToDetailsDto(order));
        }, cancellationToken);

        if (orderResult.IsSuccess)
        {
            logger.LogInformation("Order refunded. OrderId={OrderId}, Amount={Amount}, Currency={Currency}, ActorUserId={ActorUserId}",
                request.OrderId, snapshot.TotalAmount, snapshot.Currency, request.ActorUserId);
        }
        else
        {
            logger.LogWarning("Order refund state transition failed. OrderId={OrderId}, ActorUserId={ActorUserId}, ErrorCodes={ErrorCodes}",
                request.OrderId, request.ActorUserId, string.Join(",", orderResult.Errors.Select(e => e.Code)));
        }

        return orderResult;
    }

    private static bool IsRefundableStatus(OrderStatus status) =>
        status is OrderStatus.Paid or OrderStatus.Processing or OrderStatus.Shipped or OrderStatus.Delivered;
}
