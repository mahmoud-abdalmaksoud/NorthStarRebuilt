using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Application.Orders.Abstractions;
using NorthStar.Application.Orders.Checkout;
using NorthStar.Application.Orders.Queries;
using NorthStar.Domain.Orders;
using NorthStar.Domain.Orders.Enums;
using NorthStar.Domain.Orders.ValueObjects;

namespace NorthStar.Application.Orders.Commands;

public sealed record CancelOrderCommand(
    Guid OrderId,
    string ActorUserId,
    bool IsAdmin,
    string Reason) : OrdersRequest<OrderDetailsDto>;

public sealed class CancelOrderCommandValidator : AbstractValidator<CancelOrderCommand>
{
    public CancelOrderCommandValidator()
    {
        RuleFor(c => c.OrderId).NotEmpty();
        RuleFor(c => c.ActorUserId).CustomerIdRule();
        RuleFor(c => c.Reason).NotEmpty().MaximumLength(Order.ReasonMaxLength);
    }
}

internal sealed class CancelOrderCommandHandler(
    IOrderRepository orderRepository,
    OrdersCommandExecutor executor,
    IInventoryReservationService inventoryReservations,
    IPaymentGateway paymentGateway,
    TimeProvider timeProvider,
    ILogger<CancelOrderCommandHandler> logger)
    : IRequestHandler<CancelOrderCommand, Result<OrderDetailsDto>>
{
    public async Task<Result<OrderDetailsDto>> Handle(CancelOrderCommand request, CancellationToken cancellationToken)
    {
        Guid? reservationToRelease = null;
        string? paymentIntentToCancel = null;

        var result = await executor.ExecuteAsync(async ct =>
        {
            var order = await orderRepository.GetForUpdateAsync(OrderId.From(request.OrderId), ct);
            if (order is null)
                return Result<OrderDetailsDto>.Failure(OrdersErrors.OrderNotFound);

            if (!request.IsAdmin && !string.Equals(order.CustomerId.Value, request.ActorUserId, StringComparison.Ordinal))
                return Result<OrderDetailsDto>.Failure(OrdersErrors.OrderNotFound);

            if (order.Status != OrderStatus.PendingPayment)
                return Result<OrderDetailsDto>.Failure(OrdersErrors.InvalidStatusTransition);

            reservationToRelease = order.ReservationId;
            paymentIntentToCancel = order.PaymentIntentId;

            order.Cancel(request.Reason, timeProvider.GetUtcNow().UtcDateTime);
            return Result<OrderDetailsDto>.Success(OrderMapper.ToDetailsDto(order));
        }, cancellationToken);

        if (!result.IsSuccess)
        {
            logger.LogWarning("Order cancellation failed. OrderId={OrderId}, ActorUserId={ActorUserId}, IsAdmin={IsAdmin}, ErrorCodes={ErrorCodes}",
                request.OrderId, request.ActorUserId, request.IsAdmin, string.Join(",", result.Errors.Select(e => e.Code)));
            return result;
        }

        logger.LogInformation("Order cancelled. OrderId={OrderId}, ActorUserId={ActorUserId}, IsAdmin={IsAdmin}",
            request.OrderId, request.ActorUserId, request.IsAdmin);

        // Release inventory reservation and cancel payment intent outside the Orders DB transaction.
        if (reservationToRelease.HasValue)
        {
            try
            {
                var releaseResult = await inventoryReservations.ReleaseReservationAsync(
                    reservationToRelease.Value,
                    $"Order cancelled: {request.Reason}",
                    request.ActorUserId,
                    CancellationToken.None);

                if (!releaseResult.IsSuccess && !IsAlreadyInactiveReservation(releaseResult.Errors))
                {
                    logger.LogWarning("Order {OrderId} cancelled, but releasing reservation {ReservationId} failed: {Errors}",
                        request.OrderId, reservationToRelease.Value, string.Join("; ", releaseResult.Errors.Select(e => e.Code)));
                }
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Order {OrderId} cancelled, but releasing reservation {ReservationId} threw an exception.",
                    request.OrderId, reservationToRelease.Value);
            }
        }

        if (!string.IsNullOrWhiteSpace(paymentIntentToCancel))
        {
            try
            {
                await paymentGateway.CancelPaymentIntentAsync(request.OrderId, paymentIntentToCancel, CancellationToken.None);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Order {OrderId} cancelled, but cancelling payment intent {PaymentIntentId} failed.",
                    request.OrderId, paymentIntentToCancel);
            }
        }

        return result;
    }

    private static bool IsAlreadyInactiveReservation(IReadOnlyList<Error> errors) =>
        errors.Any(e => e.Code is "inventory.reservation_already_released" or "inventory.reservation_expired");
}
