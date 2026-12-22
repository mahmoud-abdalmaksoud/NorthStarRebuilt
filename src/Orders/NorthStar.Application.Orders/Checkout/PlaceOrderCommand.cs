using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using NorthStar.Application.Cart.Contracts;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Application.Orders.Abstractions;
using NorthStar.Application.Orders.Commands;
using NorthStar.Application.Orders.Queries;
using NorthStar.Application.Payments.Abstractions;
using NorthStar.Application.Payments.Contracts;
using NorthStar.Domain.Orders;
using NorthStar.Domain.Orders.Enums;
using NorthStar.Domain.Orders.ValueObjects;
using PaymentsMethod = NorthStar.Domain.Payments.Enums.PaymentMethod;

namespace NorthStar.Application.Orders.Checkout;

public sealed record PlaceOrderCommand(
    string CustomerId,
    string IdempotencyKey,
    CheckoutAddressInput ShippingAddress,
    CheckoutAddressInput? BillingAddress,
    string ShippingMethodCode,
    string? CouponCode = null,
    decimal? ExpectedTotal = null,
    string? PaymentMethod = null) : OrdersRequest<PlaceOrderResultDto>;

public sealed class PlaceOrderCommandValidator : AbstractValidator<PlaceOrderCommand>
{
    public PlaceOrderCommandValidator()
    {
        RuleFor(c => c.CustomerId).CustomerIdRule();
        RuleFor(c => c.IdempotencyKey).IdempotencyKeyRule();
        RuleFor(c => c.ShippingAddress).NotNull().SetValidator(new CheckoutAddressInputValidator()!);
        RuleFor(c => c.BillingAddress).SetValidator(new CheckoutAddressInputValidator()!).When(c => c.BillingAddress is not null);
        RuleFor(c => c.ShippingMethodCode).NotEmpty().MaximumLength(ShippingSelection.MethodCodeMaxLength);
        RuleFor(c => c.CouponCode).MaximumLength(Order.CouponCodeMaxLength);
        RuleFor(c => c.ExpectedTotal).GreaterThanOrEqualTo(0m).When(c => c.ExpectedTotal.HasValue);
        RuleFor(c => c.PaymentMethod).PaymentMethodRule();
    }
}

internal sealed class PlaceOrderCommandHandler(
    CheckoutPricingService pricingService,
    ICheckoutIdempotencyStore idempotencyStore,
    IInventoryReservationService inventoryReservations,
    IOrderRepository orderRepository,
    OrdersCommandExecutor executor,
    Abstractions.IPaymentGateway paymentGateway,
    ICartCheckoutService cartService,
    OrdersOptions options,
    TimeProvider timeProvider,
    ILogger<PlaceOrderCommandHandler> logger,
    IPaymentsService? paymentsService = null,
    IInventoryReturnService? inventoryReturns = null)
    : IRequestHandler<PlaceOrderCommand, Result<PlaceOrderResultDto>>
{
    private const string SystemActor = "system:orders";
    private const string CashOnDeliveryProvider = "cash_on_delivery";

    public async Task<Result<PlaceOrderResultDto>> Handle(PlaceOrderCommand request, CancellationToken cancellationToken)
    {
        if (!CheckoutValidation.TryParsePaymentMethod(request.PaymentMethod, out var paymentMethod))
            return Result<PlaceOrderResultDto>.Failure(OrdersErrors.InvalidPaymentMethod);

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var requestHash = ComputeRequestHash(request);
        var staleInProgressBeforeUtc = now.AddMinutes(-options.IdempotencyLeaseTimeoutMinutes);
        var expiresAt = now.AddHours(options.IdempotencyRetentionHours);

        var claim = await idempotencyStore.TryAcquireAsync(
            request.CustomerId, request.IdempotencyKey, requestHash, now, staleInProgressBeforeUtc, expiresAt, cancellationToken);

        switch (claim.Outcome)
        {
            case IdempotencyClaimOutcome.HashMismatch:
                logger.LogWarning("Checkout rejected due to idempotency key payload mismatch. CustomerId={CustomerId}", request.CustomerId);
                return Result<PlaceOrderResultDto>.Failure(OrdersErrors.IdempotencyKeyMismatch);

            case IdempotencyClaimOutcome.InProgress:
                logger.LogWarning("Checkout rejected because a request with the same idempotency key is already in progress. CustomerId={CustomerId}", request.CustomerId);
                return Result<PlaceOrderResultDto>.Failure(OrdersErrors.CheckoutInProgress);

            case IdempotencyClaimOutcome.Completed:
                if (!string.IsNullOrWhiteSpace(claim.ExistingRecord?.ResponsePayload))
                {
                    var cached = JsonSerializer.Deserialize<PlaceOrderResultDto>(claim.ExistingRecord.ResponsePayload);
                    if (cached is not null)
                    {
                        logger.LogInformation("Checkout replayed completed idempotent response. CustomerId={CustomerId}, OrderId={OrderId}",
                            request.CustomerId, cached.Order.Id);
                        return Result<PlaceOrderResultDto>.Success(cached);
                    }
                }
                logger.LogWarning("Checkout idempotency record marked completed without cached payload. CustomerId={CustomerId}", request.CustomerId);
                return Result<PlaceOrderResultDto>.Failure(OrdersErrors.ConcurrentModification);
        }

        Guid? reservedId = null;
        var codReservationFulfilled = false;
        OrderId? persistedOrderId = null;
        string? createdPaymentIntentId = null;
        var createdCodPayment = false;
        var orderFinalized = false;

        try
        {
            // Step 1: Authoritative server-side cart, catalog, stock, coupon, shipping, and tax calculation.
            var evaluated = await pricingService.EvaluateAsync(
                request.CustomerId,
                request.ShippingMethodCode,
                request.CouponCode,
                request.ShippingAddress.Country,
                request.ShippingAddress.StateOrProvince,
                request.ExpectedTotal,
                requireAllItemsAvailable: true,
                cancellationToken);

            if (!evaluated.IsSuccess)
            {
                logger.LogWarning("Checkout evaluation failed for customer {CustomerId}. ErrorCodes={ErrorCodes}",
                    request.CustomerId, string.Join(",", evaluated.Errors.Select(e => e.Code)));
                await MarkIdempotencyFailedSafeAsync(request.CustomerId, request.IdempotencyKey);
                return Result<PlaceOrderResultDto>.Failure(evaluated.Errors);
            }

            var checkout = evaluated.Value;
            var shippingAddress = ToDomainAddress(request.ShippingAddress);
            var billingAddress = request.BillingAddress is null ? null : ToDomainAddress(request.BillingAddress);

            var orderId = OrderId.New();
            var orderNumber = OrderNumber.Generate(now, orderId.Value);

            // Step 2: Atomically reserve inventory in Inventory module (separate transaction boundary).
            var reserveItems = checkout.OrderItemDrafts
                .Select(d => new ReserveOrderStockItemRequest(d.Product.ProductId, d.Product.ProductVariantId, d.Quantity))
                .ToArray();

            var reserveResult = await inventoryReservations.ReserveForOrderAsync(
                new ReserveOrderStockRequest(
                    orderId.Value,
                    reserveItems,
                    request.CustomerId,
                    TimeSpan.FromMinutes(options.ReservationTtlMinutes)),
                cancellationToken);

            if (!reserveResult.IsSuccess)
            {
                logger.LogWarning("Checkout inventory reservation failed. CustomerId={CustomerId}, OrderId={OrderId}, ItemCount={ItemCount}, ErrorCodes={ErrorCodes}",
                    request.CustomerId, orderId.Value, reserveItems.Length, string.Join(",", reserveResult.Errors.Select(e => e.Code)));
                await MarkIdempotencyFailedSafeAsync(request.CustomerId, request.IdempotencyKey);
                return Result<PlaceOrderResultDto>.Failure(MapInventoryReservationErrors(reserveResult.Errors));
            }

            var reservation = reserveResult.Value;
            reservedId = reservation.Id;

            // Step 3: Persist Order aggregate (PendingPayment) + OrderCreated outbox event in OrdersDbContext.
            var createOrderResult = await executor.ExecuteAsync(ct =>
            {
                var createdAt = timeProvider.GetUtcNow().UtcDateTime;
                var order = Order.Create(
                    orderId,
                    orderNumber,
                    CustomerId.From(request.CustomerId),
                    checkout.OrderItemDrafts,
                    shippingAddress,
                    billingAddress,
                    checkout.ShippingSelection,
                    checkout.DiscountAmount,
                    checkout.TaxAmount,
                    checkout.NormalizedCouponCode,
                    createdAt,
                    paymentMethod);

                order.AttachReservation(reservation.Id, reservation.ExpiresAt, createdAt);
                orderRepository.Add(order);
                return Task.FromResult(Result<OrderDetailsDto>.Success(OrderMapper.ToDetailsDto(order)));
            }, cancellationToken);

            if (!createOrderResult.IsSuccess)
            {
                logger.LogWarning("Order persistence failed during checkout; compensating reservation. CustomerId={CustomerId}, OrderId={OrderId}, ReservationId={ReservationId}, ErrorCodes={ErrorCodes}",
                    request.CustomerId, orderId.Value, reservation.Id, string.Join(",", createOrderResult.Errors.Select(e => e.Code)));
                await ReleaseReservationBestEffortAsync(reservation.Id, "Order persistence failed.");
                await MarkIdempotencyFailedSafeAsync(request.CustomerId, request.IdempotencyKey);
                return Result<PlaceOrderResultDto>.Failure(createOrderResult.Errors);
            }

            persistedOrderId = orderId;

            // Step 4: Initiate payment OUTSIDE any database transaction.
            // Stripe flows call the online payment gateway; COD creates a local pending payment record without calling Stripe.
            var paymentOrderSnapshot = new OrderPaymentSnapshot(
                orderId.Value,
                orderNumber.Value,
                request.CustomerId,
                IsPayable: true,
                checkout.Subtotal.Amount,
                checkout.DiscountAmount.Amount,
                checkout.ShippingSelection.Cost.Amount,
                checkout.TaxAmount.Amount,
                checkout.TotalAmount.Amount,
                checkout.TotalAmount.Currency.Code,
                checkout.NormalizedCouponCode,
                checkout.ShippingSelection.DisplayName,
                reservation.ExpiresAt,
                checkout.OrderItemDrafts.Select(d => new OrderPaymentLineItem(
                    d.Product.ProductName,
                    BuildItemDescription(d.Product),
                    d.UnitPrice.Amount,
                    d.Quantity)).ToArray(),
                PaymentMethod: paymentMethod == Domain.Orders.Enums.PaymentMethod.CashOnDelivery
                    ? PaymentsMethod.CashOnDelivery
                    : PaymentsMethod.Stripe);

            Result<PaymentIntentResult> paymentResult;
            if (paymentMethod == Domain.Orders.Enums.PaymentMethod.CashOnDelivery)
            {
                paymentResult = await InitiateCashOnDeliveryPaymentAsync(
                    orderId.Value,
                    paymentOrderSnapshot,
                    cancellationToken);

                if (paymentResult.IsSuccess)
                {
                    createdCodPayment = true;
                    createdPaymentIntentId = paymentResult.Value.PaymentIntentId;

                    // Commit stock allocation immediately for COD so the 15-minute online-payment hold timeout does not auto-cancel the order.
                    var fulfillResult = await inventoryReservations.FulfillReservationAsync(
                        reservation.Id,
                        SystemActor,
                        cancellationToken);

                    if (!fulfillResult.IsSuccess &&
                        !fulfillResult.Errors.Any(e => e.Code == "inventory.reservation_already_fulfilled"))
                    {
                        var reason = string.Join("; ", fulfillResult.Errors.Select(e => e.Message));
                        logger.LogWarning("COD inventory reservation fulfillment failed for order {OrderId}: {Reason}", orderId.Value, reason);
                        await CancelCodPaymentBestEffortAsync(orderId.Value, createdPaymentIntentId, $"Inventory fulfillment failed: {reason}");
                        await MarkOrderPaymentFailedBestEffortAsync(orderId, $"Inventory fulfillment failed: {reason}");
                        await ReleaseReservationBestEffortAsync(reservation.Id, $"Inventory fulfillment failed: {reason}");
                        await MarkIdempotencyFailedSafeAsync(request.CustomerId, request.IdempotencyKey);
                        return Result<PlaceOrderResultDto>.Failure(MapInventoryReservationErrors(fulfillResult.Errors));
                    }

                    codReservationFulfilled = true;
                }
            }
            else
            {
                try
                {
                    paymentResult = await paymentGateway.CreatePaymentIntentAsync(
                        new CreatePaymentIntentRequest(
                            orderId.Value,
                            orderNumber.Value,
                            request.CustomerId,
                            checkout.TotalAmount,
                            $"order-{orderId.Value:N}",
                            paymentOrderSnapshot),
                        cancellationToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogError(exception, "Payment provider threw an exception while initiating payment for order {OrderId}.", orderId.Value);
                    paymentResult = Result<PaymentIntentResult>.Failure(OrdersErrors.PaymentInitiationFailed);
                }
            }

            if (!paymentResult.IsSuccess)
            {
                // Compensate: mark order PaymentFailed and release inventory reservation; keep customer cart intact.
                var failureReason = string.Join("; ", paymentResult.Errors.Select(e => e.Message));
                logger.LogWarning("Payment initiation failed for order {OrderId} ({OrderNumber}). ErrorCodes={ErrorCodes}",
                    orderId.Value, orderNumber.Value, string.Join(",", paymentResult.Errors.Select(e => e.Code)));
                await MarkOrderPaymentFailedBestEffortAsync(orderId, failureReason);
                await ReleaseReservationBestEffortAsync(reservation.Id, $"Payment initiation failed: {failureReason}");
                await MarkIdempotencyFailedSafeAsync(request.CustomerId, request.IdempotencyKey);
                return Result<PlaceOrderResultDto>.Failure(OrdersErrors.PaymentInitiationFailed);
            }

            var paymentIntent = paymentResult.Value;
            createdPaymentIntentId = paymentIntent.PaymentIntentId;

            // Step 5: Atomically attach payment reference to Order AND complete the checkout idempotency record
            // in a single OrdersDbContext transaction so both succeed or fail together.
            var paymentInitiationDto = new PaymentInitiationDto(
                paymentIntent.Provider,
                paymentIntent.PaymentIntentId,
                paymentIntent.ClientSecret,
                paymentIntent.Status,
                paymentIntent.CheckoutUrl,
                paymentIntent.SessionId,
                paymentIntent.ExpiresAtUtc,
                paymentMethod);

            var finalizeResult = await executor.ExecuteAsync(async ct =>
            {
                var order = await orderRepository.GetForUpdateAsync(orderId, ct);
                if (order is null)
                    return Result<PlaceOrderResultDto>.Failure(OrdersErrors.OrderNotFound);

                var finalizedAt = timeProvider.GetUtcNow().UtcDateTime;
                order.AttachPaymentIntent(paymentIntent.Provider, paymentIntent.PaymentIntentId, finalizedAt);

                var response = new PlaceOrderResultDto(OrderMapper.ToDetailsDto(order), paymentInitiationDto);
                var serializedResponse = JsonSerializer.Serialize(response);

                await idempotencyStore.StageCompletedAsync(
                    request.CustomerId,
                    request.IdempotencyKey,
                    orderId.Value,
                    serializedResponse,
                    finalizedAt,
                    ct);

                return Result<PlaceOrderResultDto>.Success(response);
            }, cancellationToken);

            if (!finalizeResult.IsSuccess)
            {
                logger.LogWarning("Order finalization failed after payment intent creation; executing full compensation. CustomerId={CustomerId}, OrderId={OrderId}, PaymentIntentId={PaymentIntentId}, ErrorCodes={ErrorCodes}",
                    request.CustomerId, orderId.Value, paymentIntent.PaymentIntentId, string.Join(",", finalizeResult.Errors.Select(e => e.Code)));
                // Compensate completely: cancel the live payment, mark order PaymentFailed,
                // release or restock inventory, and release the idempotency lock.
                if (createdCodPayment)
                    await CancelCodPaymentBestEffortAsync(orderId.Value, paymentIntent.PaymentIntentId, "Failed to finalize Cash on Delivery order.");
                else
                    await CancelPaymentIntentBestEffortAsync(paymentIntent.PaymentIntentId, orderId.Value);
                await MarkOrderPaymentFailedBestEffortAsync(orderId, "Failed to finalize payment intent on order.");
                if (codReservationFulfilled)
                    await RestockFulfilledReservationBestEffortAsync(orderId.Value, "Failed to finalize Cash on Delivery order.");
                else
                    await ReleaseReservationBestEffortAsync(reservation.Id, "Failed to finalize payment intent on order.");
                await MarkIdempotencyFailedSafeAsync(request.CustomerId, request.IdempotencyKey);
                return Result<PlaceOrderResultDto>.Failure(finalizeResult.Errors);
            }

            orderFinalized = true;

            logger.LogInformation(
                "Order placed and payment initiated. OrderId={OrderId}, OrderNumber={OrderNumber}, CustomerId={CustomerId}, ItemCount={ItemCount}, TotalAmount={TotalAmount}, Currency={Currency}, OrderStatus={OrderStatus}, PaymentProvider={PaymentProvider}, PaymentIntentId={PaymentIntentId}",
                orderId.Value, orderNumber.Value, request.CustomerId, checkout.OrderItemDrafts.Count,
                checkout.TotalAmount.Amount, checkout.TotalAmount.Currency.Code, finalizeResult.Value.Order.Status,
                paymentIntent.Provider, paymentIntent.PaymentIntentId);

            // Step 6: Clear cart only after order persistence, payment intent attachment, and idempotency commit succeed (best-effort).
            await ClearCartBestEffortAsync(request.CustomerId, orderId.Value);

            return Result<PlaceOrderResultDto>.Success(finalizeResult.Value);
        }
        catch (Exception)
        {
            if (!orderFinalized)
            {
                if (!string.IsNullOrWhiteSpace(createdPaymentIntentId))
                {
                    if (createdCodPayment)
                        await CancelCodPaymentBestEffortAsync(persistedOrderId?.Value ?? Guid.Empty, createdPaymentIntentId, "Checkout aborted unexpectedly before completion.");
                    else
                        await CancelPaymentIntentBestEffortAsync(createdPaymentIntentId, persistedOrderId?.Value ?? Guid.Empty);
                }
                if (persistedOrderId.HasValue)
                {
                    await MarkOrderPaymentFailedBestEffortAsync(persistedOrderId.Value, "Checkout aborted unexpectedly before completion.");
                }
                if (codReservationFulfilled && persistedOrderId.HasValue)
                {
                    await RestockFulfilledReservationBestEffortAsync(persistedOrderId.Value.Value, "Checkout aborted unexpectedly.");
                }
                else if (reservedId.HasValue)
                {
                    await ReleaseReservationBestEffortAsync(reservedId.Value, "Checkout aborted unexpectedly.");
                }
                await MarkIdempotencyFailedSafeAsync(request.CustomerId, request.IdempotencyKey);
            }
            throw;
        }
    }

    private async Task<Result<PaymentIntentResult>> InitiateCashOnDeliveryPaymentAsync(
        Guid orderId,
        OrderPaymentSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        if (paymentsService is null)
        {
            return Result<PaymentIntentResult>.Success(new PaymentIntentResult(
                CashOnDeliveryProvider,
                $"cod-{orderId:N}",
                ClientSecret: null,
                Status: "pending",
                CheckoutUrl: null,
                SessionId: null,
                ExpiresAtUtc: null));
        }

        try
        {
            var result = await paymentsService.CreateCashOnDeliveryPaymentAsync(
                snapshot,
                $"cod-order-{orderId:N}",
                cancellationToken);

            if (!result.IsSuccess)
                return Result<PaymentIntentResult>.Failure(result.Errors);

            var cod = result.Value;
            return Result<PaymentIntentResult>.Success(new PaymentIntentResult(
                cod.Provider,
                cod.PaymentReference,
                ClientSecret: null,
                cod.Status,
                CheckoutUrl: null,
                SessionId: null,
                ExpiresAtUtc: null));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Failed to create Cash on Delivery payment record for order {OrderId}.", orderId);
            return Result<PaymentIntentResult>.Failure(OrdersErrors.PaymentInitiationFailed);
        }
    }

    private async Task CancelCodPaymentBestEffortAsync(Guid orderId, string paymentReference, string reason)
    {
        if (paymentsService is null)
            return;

        try
        {
            var result = await paymentsService.CancelOrderPaymentAsync(orderId, paymentReference, reason, CancellationToken.None);
            if (!result.IsSuccess)
            {
                logger.LogWarning("Compensation failed to cancel COD payment {PaymentReference} for order {OrderId}: {Errors}",
                    paymentReference, orderId, string.Join("; ", result.Errors.Select(e => e.Code)));
            }
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Exception while cancelling COD payment {PaymentReference} during compensation for order {OrderId}.",
                paymentReference, orderId);
        }
    }

    private async Task RestockFulfilledReservationBestEffortAsync(Guid orderId, string reason)
    {
        if (inventoryReturns is null)
            return;

        try
        {
            var res = await inventoryReservations.GetReservationsByOrderAsync(orderId, CancellationToken.None);
            if (!res.IsSuccess) return;
            var fulfilled = res.Value.FirstOrDefault(r => r.FulfilledAt.HasValue) ?? (res.Value.Count > 0 ? res.Value[0] : null);
            if (fulfilled is null) return;

            foreach (var item in fulfilled.Items)
            {
                await inventoryReturns.RestockReturnedLineAsync(
                    new RestockReturnLineRequest(
                        ReturnOperationId: item.Id,
                        OrderId: orderId,
                        ProductId: item.ProductId,
                        ProductVariantId: item.ProductVariantId,
                        DestinationWarehouseId: item.WarehouseId,
                        SellableQuantity: item.Quantity,
                        Reason: reason.Length > 500 ? reason[..500] : reason,
                        ActorId: SystemActor),
                    CancellationToken.None);
            }
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Exception while restocking fulfilled COD reservation for order {OrderId}.", orderId);
        }
    }

    private static string? BuildItemDescription(ProductSnapshot product)
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(product.Size)) parts.Add($"Size {product.Size}");
        if (!string.IsNullOrWhiteSpace(product.Color)) parts.Add(product.Color);
        if (!string.IsNullOrWhiteSpace(product.EffectiveSku)) parts.Add($"SKU {product.EffectiveSku}");
        return parts.Count > 0 ? string.Join(" / ", parts) : null;
    }

    private static Address ToDomainAddress(CheckoutAddressInput input) => Address.Create(
        input.RecipientName,
        input.Line1,
        input.City,
        input.PostalCode,
        input.Country,
        input.Line2,
        input.StateOrProvince,
        input.Phone);

    private static IReadOnlyList<Error> MapInventoryReservationErrors(IReadOnlyList<Error> inventoryErrors) =>
        inventoryErrors.Any(e => e.Code == "inventory.insufficient_stock")
            ? [OrdersErrors.InsufficientStock]
            : inventoryErrors;

    private async Task CancelPaymentIntentBestEffortAsync(string paymentIntentId, Guid orderId)
    {
        try
        {
            var result = await paymentGateway.CancelPaymentIntentAsync(paymentIntentId, CancellationToken.None);
            if (!result.IsSuccess)
            {
                logger.LogWarning("Compensation failed to cancel payment intent {PaymentIntentId} for order {OrderId}: {Errors}",
                    paymentIntentId, orderId, string.Join("; ", result.Errors.Select(e => e.Code)));
            }
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Exception while cancelling payment intent {PaymentIntentId} during compensation for order {OrderId}.",
                paymentIntentId, orderId);
        }
    }

    private async Task MarkOrderPaymentFailedBestEffortAsync(OrderId orderId, string reason)
    {
        try
        {
            await executor.ExecuteAsync(async ct =>
            {
                var order = await orderRepository.GetForUpdateAsync(orderId, ct);
                if (order is null || order.Status != Domain.Orders.Enums.OrderStatus.PendingPayment)
                    return Result<bool>.Success(false);

                order.MarkPaymentFailed(reason.Length > Order.ReasonMaxLength ? reason[..Order.ReasonMaxLength] : reason,
                    timeProvider.GetUtcNow().UtcDateTime);
                return Result<bool>.Success(true);
            }, CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to mark order {OrderId} as PaymentFailed during checkout compensation.", orderId.Value);
        }
    }

    private async Task ReleaseReservationBestEffortAsync(Guid reservationId, string reason)
    {
        try
        {
            var normalizedReason = reason.Length > 500 ? reason[..500] : reason;
            var result = await inventoryReservations.ReleaseReservationAsync(
                reservationId, normalizedReason, SystemActor, CancellationToken.None);

            if (!result.IsSuccess)
            {
                logger.LogWarning("Compensation failed to release reservation {ReservationId}: {Errors}",
                    reservationId, string.Join("; ", result.Errors.Select(e => e.Code)));
            }
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Exception while compensating reservation {ReservationId}.", reservationId);
        }
    }

    private async Task MarkIdempotencyFailedSafeAsync(string customerId, string idempotencyKey)
    {
        try
        {
            await idempotencyStore.MarkFailedAsync(customerId, idempotencyKey, timeProvider.GetUtcNow().UtcDateTime, CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to update checkout idempotency record '{Key}' to Failed.", idempotencyKey);
        }
    }

    private async Task ClearCartBestEffortAsync(string customerId, Guid orderId)
    {
        try
        {
            var result = await cartService.ClearCartAsync(customerId, CancellationToken.None);
            if (!result.IsSuccess)
            {
                logger.LogWarning("Order {OrderId} was placed, but clearing cart for customer {CustomerId} returned errors: {Errors}",
                    orderId, customerId, string.Join("; ", result.Errors.Select(e => e.Code)));
            }
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Order {OrderId} was placed, but clearing cart for customer {CustomerId} threw an exception.",
                orderId, customerId);
        }
    }

    internal static string ComputeRequestHash(PlaceOrderCommand request)
    {
        var normalizedMethod = CheckoutValidation.TryParsePaymentMethod(request.PaymentMethod, out var parsedMethod)
            ? parsedMethod.ToString()
            : request.PaymentMethod?.Trim() ?? string.Empty;

        var canonical = JsonSerializer.Serialize(new
        {
            request.CustomerId,
            Shipping = NormalizeAddress(request.ShippingAddress),
            Billing = request.BillingAddress is null ? null : NormalizeAddress(request.BillingAddress),
            ShippingMethodCode = request.ShippingMethodCode.Trim().ToLowerInvariant(),
            CouponCode = string.IsNullOrWhiteSpace(request.CouponCode) ? null : request.CouponCode.Trim().ToUpperInvariant(),
            ExpectedTotal = request.ExpectedTotal.HasValue ? decimal.Round(request.ExpectedTotal.Value, 2, MidpointRounding.ToEven) : (decimal?)null,
            PaymentMethod = normalizedMethod
        });

        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexString(hashBytes);
    }

    private static object NormalizeAddress(CheckoutAddressInput address) => new
    {
        RecipientName = address.RecipientName.Trim(),
        Line1 = address.Line1.Trim(),
        Line2 = string.IsNullOrWhiteSpace(address.Line2) ? null : address.Line2.Trim(),
        City = address.City.Trim(),
        StateOrProvince = string.IsNullOrWhiteSpace(address.StateOrProvince) ? null : address.StateOrProvince.Trim(),
        PostalCode = address.PostalCode.Trim(),
        Country = address.Country.Trim(),
        Phone = string.IsNullOrWhiteSpace(address.Phone) ? null : address.Phone.Trim()
    };
}
