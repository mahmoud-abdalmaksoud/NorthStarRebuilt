using NorthStar.Domain.Orders.Common;
using NorthStar.Domain.Orders.Enums;
using NorthStar.Domain.Orders.Events;
using NorthStar.Domain.Orders.ValueObjects;

namespace NorthStar.Domain.Orders;

/// <summary>
/// Aggregate root representing a customer purchase order, its immutable item snapshots,
/// monetary breakdown, and strictly enforced lifecycle transitions.
/// </summary>
public sealed class Order : OrdersAggregateRoot
{
    public const int CouponCodeMaxLength = 64;
    public const int PaymentProviderMaxLength = 64;
    public const int PaymentIntentIdMaxLength = 128;
    public const int ReasonMaxLength = 500;
    public const int ShippingCarrierMaxLength = 100;
    public const int ShippingTrackingNumberMaxLength = 128;

    public const string SubtotalFieldName = nameof(_subtotalAmount);
    public const string DiscountFieldName = nameof(_discountAmount);
    public const string ShippingCostFieldName = nameof(_shippingCostAmount);
    public const string TaxFieldName = nameof(_taxAmount);
    public const string TotalFieldName = nameof(_totalAmount);

    private readonly List<OrderItem> _items = [];

    private decimal _subtotalAmount;
    private decimal _discountAmount;
    private decimal _shippingCostAmount;
    private decimal _taxAmount;
    private decimal _totalAmount;

    private Order()
    {
        ShippingAddress = null!;
        ShippingMethodCode = null!;
        ShippingMethodName = null!;
    }

    private Order(
        OrderId id,
        OrderNumber orderNumber,
        CustomerId customerId,
        IReadOnlyCollection<OrderItemDraft> items,
        Address shippingAddress,
        Address? billingAddress,
        ShippingSelection shippingMethod,
        Money discountAmount,
        Money taxAmount,
        string? couponCode,
        DateTime utcNow,
        PaymentMethod paymentMethod = PaymentMethod.Stripe)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
            throw new ArgumentException("An order must contain at least one item.", nameof(items));
        ArgumentNullException.ThrowIfNull(shippingAddress);
        ArgumentNullException.ThrowIfNull(shippingMethod);
        if (!Enum.IsDefined(paymentMethod))
            throw new ArgumentOutOfRangeException(nameof(paymentMethod), "Unsupported payment method.");

        var validatedId = OrderId.From(id.Value);
        var validatedNumber = OrderNumber.From(orderNumber.Value);
        var validatedCustomerId = CustomerId.From(customerId.Value);
        var currency = Currency.From(shippingMethod.Cost.Currency.Code);
        var validatedShippingCost = Money.From(shippingMethod.Cost.Amount, currency);
        var validatedDiscount = ValidateCurrency(discountAmount, currency, nameof(discountAmount));
        var validatedTax = ValidateCurrency(taxAmount, currency, nameof(taxAmount));
        var normalizedCoupon = ValidateOptionalText(couponCode, CouponCodeMaxLength, nameof(couponCode))?.ToUpperInvariant();
        var normalizedNow = EnsureUtc(utcNow);

        var seenKeys = new HashSet<(Guid ProductId, Guid? VariantId)>();
        var subtotal = Money.Zero(currency);

        foreach (var draft in items)
        {
            ArgumentNullException.ThrowIfNull(draft);
            ArgumentNullException.ThrowIfNull(draft.Product);

            var lineCurrency = ValidateCurrency(draft.UnitPrice, currency, nameof(items));
            var key = (draft.Product.ProductId, draft.Product.ProductVariantId);
            if (!seenKeys.Add(key))
                throw new InvalidOperationException("An order cannot contain duplicate lines for the same product and variant.");

            var item = new OrderItem(OrderItemId.New(), validatedId, draft.Product, lineCurrency, draft.Quantity);
            _items.Add(item);
            subtotal += item.LineTotal;
        }

        if (validatedDiscount.Amount > subtotal.Amount)
            throw new InvalidOperationException("Order discount amount cannot exceed the subtotal.");

        var total = subtotal - validatedDiscount + validatedShippingCost + validatedTax;

        Id = validatedId;
        OrderNumber = validatedNumber;
        CustomerId = validatedCustomerId;
        Status = OrderStatus.PendingPayment;
        PaymentMethod = paymentMethod;
        PaymentStatus = PaymentStatus.Pending;
        ShippingAddress = shippingAddress;
        BillingAddress = billingAddress;
        ShippingMethodCode = shippingMethod.MethodCode;
        ShippingMethodName = shippingMethod.DisplayName;
        CouponCode = normalizedCoupon;
        Currency = currency;
        _subtotalAmount = subtotal.Amount;
        _discountAmount = validatedDiscount.Amount;
        _shippingCostAmount = validatedShippingCost.Amount;
        _taxAmount = validatedTax.Amount;
        _totalAmount = total.Amount;
        CreatedAt = normalizedNow;

        RaiseDomainEvent(new OrderCreatedDomainEvent(Id, OrderNumber, CustomerId, TotalAmount, normalizedNow));
    }

    public OrderId Id { get; private set; }
    public OrderNumber OrderNumber { get; private set; }
    public CustomerId CustomerId { get; private set; }
    public OrderStatus Status { get; private set; }
    public PaymentMethod PaymentMethod { get; private set; }
    public PaymentStatus PaymentStatus { get; private set; }
    public Address ShippingAddress { get; private set; }
    public Address? BillingAddress { get; private set; }
    public string ShippingMethodCode { get; private set; }
    public string ShippingMethodName { get; private set; }
    public string? CouponCode { get; private set; }
    public Currency Currency { get; private set; }

    public Guid? ReservationId { get; private set; }
    public DateTime? ReservationExpiresAt { get; private set; }
    public string? PaymentProvider { get; private set; }
    public string? PaymentIntentId { get; private set; }
    public string? PaymentFailureReason { get; private set; }
    public string? CancellationReason { get; private set; }
    public string? RefundReason { get; private set; }
    public string? ShippingCarrier { get; private set; }
    public string? ShippingTrackingNumber { get; private set; }

    public DateTime? PaidAt { get; private set; }
    public DateTime? ProcessingStartedAt { get; private set; }
    public DateTime? ShippedAt { get; private set; }
    public DateTime? DeliveredAt { get; private set; }
    public DateTime? CancelledAt { get; private set; }
    public DateTime? RefundedAt { get; private set; }

    public IReadOnlyList<OrderItem> Items => _items.AsReadOnly();
    public Money Subtotal => Money.From(_subtotalAmount, Currency);
    public Money DiscountAmount => Money.From(_discountAmount, Currency);
    public Money ShippingCost => Money.From(_shippingCostAmount, Currency);
    public Money TaxAmount => Money.From(_taxAmount, Currency);
    public Money TotalAmount => Money.From(_totalAmount, Currency);
    public ShippingSelection ShippingMethod => ShippingSelection.Create(ShippingMethodCode, ShippingMethodName, ShippingCost);

    public static Order Create(
        OrderId id,
        OrderNumber orderNumber,
        CustomerId customerId,
        IReadOnlyCollection<OrderItemDraft> items,
        Address shippingAddress,
        Address? billingAddress,
        ShippingSelection shippingMethod,
        Money discountAmount,
        Money taxAmount,
        string? couponCode,
        DateTime utcNow,
        PaymentMethod paymentMethod = PaymentMethod.Stripe) =>
        new(id, orderNumber, customerId, items, shippingAddress, billingAddress,
            shippingMethod, discountAmount, taxAmount, couponCode, utcNow, paymentMethod);

    public void AttachReservation(Guid reservationId, DateTime expiresAt, DateTime utcNow)
    {
        EnsureStatus(OrderStatus.PendingPayment, "attach a stock reservation");
        if (reservationId == Guid.Empty)
            throw new ArgumentException("A reservation ID cannot be empty.", nameof(reservationId));

        var normalizedExpiresAt = EnsureUtc(expiresAt);
        var normalizedNow = EnsureUtc(utcNow);
        if (normalizedExpiresAt <= CreatedAt)
            throw new ArgumentOutOfRangeException(nameof(expiresAt), "Reservation expiration must be later than order creation time.");

        if (ReservationId.HasValue && ReservationId.Value != reservationId)
            throw new InvalidOperationException("A different stock reservation is already attached to this order.");

        ReservationId = reservationId;
        ReservationExpiresAt = normalizedExpiresAt;
        Touch(normalizedNow);
    }

    public void AttachPaymentIntent(string provider, string paymentIntentId, DateTime utcNow)
    {
        EnsureStatus(OrderStatus.PendingPayment, "attach a payment intent");
        var normalizedProvider = ValidateRequiredText(provider, PaymentProviderMaxLength, nameof(provider));
        var normalizedIntentId = ValidateRequiredText(paymentIntentId, PaymentIntentIdMaxLength, nameof(paymentIntentId));
        var normalizedNow = EnsureUtc(utcNow);

        if (PaymentIntentId is not null && !string.Equals(PaymentIntentId, normalizedIntentId, StringComparison.Ordinal))
            throw new InvalidOperationException("A different payment intent is already attached to this order.");
        if (PaymentProvider is not null && !string.Equals(PaymentProvider, normalizedProvider, StringComparison.Ordinal))
            throw new InvalidOperationException("A different payment provider is already attached to this order.");

        PaymentProvider = normalizedProvider;
        PaymentIntentId = normalizedIntentId;
        Touch(normalizedNow);
    }

    public bool MatchesPayableAmount(Money paidAmount)
    {
        var validated = Money.From(paidAmount.Amount, paidAmount.Currency);
        return validated.Currency == Currency && validated.Amount == TotalAmount.Amount;
    }

    public void MarkAsPaid(string paymentIntentId, DateTime utcNow) =>
        MarkAsPaid(paymentIntentId, TotalAmount, utcNow);

    public void MarkAsPaid(string paymentIntentId, Money paidAmount, DateTime utcNow)
    {
        if (PaymentMethod == PaymentMethod.CashOnDelivery)
            throw new InvalidOperationException("Cash on Delivery orders must be settled via cash collection confirmation after delivery.");

        EnsureStatus(OrderStatus.PendingPayment, "confirm payment");
        var normalizedIntentId = ValidateRequiredText(paymentIntentId, PaymentIntentIdMaxLength, nameof(paymentIntentId));
        if (PaymentIntentId is not null && !string.Equals(PaymentIntentId, normalizedIntentId, StringComparison.Ordinal))
            throw new InvalidOperationException("The confirmed payment intent does not match the payment intent assigned to this order.");

        var validatedPaidAmount = ValidateCurrency(paidAmount, Currency, nameof(paidAmount));
        if (validatedPaidAmount.Amount != TotalAmount.Amount)
            throw new InvalidOperationException(
                $"Confirmed payment amount '{validatedPaidAmount}' does not match order total '{TotalAmount}'.");

        var normalizedNow = EnsureUtc(utcNow);
        PaymentIntentId = normalizedIntentId;
        Status = OrderStatus.Paid;
        PaymentStatus = PaymentStatus.Captured;
        PaymentFailureReason = null;
        PaidAt = normalizedNow;
        Touch(normalizedNow);

        RaiseDomainEvent(new OrderPaidDomainEvent(Id, OrderNumber, CustomerId, normalizedIntentId, TotalAmount, normalizedNow));
    }

    public void ConfirmCashOnDeliveryPayment(string paymentReference, Money collectedAmount, DateTime utcNow)
    {
        if (PaymentMethod != PaymentMethod.CashOnDelivery)
            throw new InvalidOperationException("Cash collection confirmation is only permitted for Cash on Delivery orders.");

        EnsureStatus(OrderStatus.Delivered, "confirm cash collection");

        if (PaymentStatus == PaymentStatus.Captured)
            throw new InvalidOperationException("Cash payment has already been confirmed for this order.");
        if (PaymentStatus != PaymentStatus.Pending)
            throw new InvalidOperationException($"Cannot confirm cash collection when payment status is '{PaymentStatus}'.");

        var normalizedReference = ValidateRequiredText(paymentReference, PaymentIntentIdMaxLength, nameof(paymentReference));
        var validatedCollectedAmount = ValidateCurrency(collectedAmount, Currency, nameof(collectedAmount));
        if (validatedCollectedAmount.Amount != TotalAmount.Amount)
            throw new InvalidOperationException(
                $"Collected cash amount '{validatedCollectedAmount}' does not match order total '{TotalAmount}'.");

        var normalizedNow = EnsureUtc(utcNow);
        PaymentIntentId ??= normalizedReference;
        PaymentStatus = PaymentStatus.Captured;
        PaymentFailureReason = null;
        PaidAt = normalizedNow;
        Touch(normalizedNow);

        RaiseDomainEvent(new OrderPaidDomainEvent(Id, OrderNumber, CustomerId, PaymentIntentId, TotalAmount, normalizedNow));
    }

    public void MarkPaymentFailed(string reason, DateTime utcNow)
    {
        EnsureStatus(OrderStatus.PendingPayment, "record a payment failure");
        var normalizedReason = ValidateRequiredText(reason, ReasonMaxLength, nameof(reason));
        var normalizedNow = EnsureUtc(utcNow);

        Status = OrderStatus.PaymentFailed;
        PaymentStatus = PaymentStatus.Failed;
        PaymentFailureReason = normalizedReason;
        Touch(normalizedNow);

        RaiseDomainEvent(new OrderPaymentFailedDomainEvent(Id, OrderNumber, CustomerId, normalizedReason, normalizedNow));
    }

    public void StartProcessing(DateTime utcNow)
    {
        if (PaymentMethod == PaymentMethod.CashOnDelivery)
        {
            EnsureStatus(OrderStatus.PendingPayment, "start processing");
            if (PaymentStatus != PaymentStatus.Pending)
                throw new InvalidOperationException("A Cash on Delivery order can only enter processing while payment is pending.");
        }
        else
        {
            EnsureStatus(OrderStatus.Paid, "start processing");
            if (PaymentStatus != PaymentStatus.Captured)
                throw new InvalidOperationException("An order can only enter processing after payment has been captured.");
        }

        var normalizedNow = EnsureUtc(utcNow);
        Status = OrderStatus.Processing;
        ProcessingStartedAt = normalizedNow;
        Touch(normalizedNow);

        RaiseDomainEvent(new OrderProcessingStartedDomainEvent(Id, OrderNumber, normalizedNow));
    }

    public void MarkAsShipped(string? carrier, string? trackingNumber, DateTime utcNow)
    {
        EnsureStatus(OrderStatus.Processing, "mark as shipped");
        var normalizedCarrier = ValidateOptionalText(carrier, ShippingCarrierMaxLength, nameof(carrier));
        var normalizedTracking = ValidateOptionalText(trackingNumber, ShippingTrackingNumberMaxLength, nameof(trackingNumber));
        var normalizedNow = EnsureUtc(utcNow);

        Status = OrderStatus.Shipped;
        ShippingCarrier = normalizedCarrier;
        ShippingTrackingNumber = normalizedTracking;
        ShippedAt = normalizedNow;
        Touch(normalizedNow);

        RaiseDomainEvent(new OrderShippedDomainEvent(Id, OrderNumber, normalizedCarrier, normalizedTracking, normalizedNow));
    }

    public void MarkAsDelivered(DateTime utcNow)
    {
        EnsureStatus(OrderStatus.Shipped, "mark as delivered");
        var normalizedNow = EnsureUtc(utcNow);

        Status = OrderStatus.Delivered;
        DeliveredAt = normalizedNow;
        Touch(normalizedNow);

        RaiseDomainEvent(new OrderDeliveredDomainEvent(Id, OrderNumber, normalizedNow));
    }

    public void Cancel(string reason, DateTime utcNow)
    {
        var canCancelCodProcessing =
            PaymentMethod == PaymentMethod.CashOnDelivery &&
            Status == OrderStatus.Processing &&
            PaymentStatus == PaymentStatus.Pending;

        if (!canCancelCodProcessing)
            EnsureStatus(OrderStatus.PendingPayment, "cancel");

        var normalizedReason = ValidateRequiredText(reason, ReasonMaxLength, nameof(reason));
        var normalizedNow = EnsureUtc(utcNow);

        Status = OrderStatus.Cancelled;
        PaymentStatus = PaymentStatus.Cancelled;
        CancellationReason = normalizedReason;
        CancelledAt = normalizedNow;
        Touch(normalizedNow);

        RaiseDomainEvent(new OrderCancelledDomainEvent(Id, OrderNumber, CustomerId, ReservationId, normalizedReason, normalizedNow));
    }

    public void MarkAsRefunded(string reason, DateTime utcNow)
    {
        if (Status is not (OrderStatus.Paid or OrderStatus.Processing or OrderStatus.Shipped or OrderStatus.Delivered))
            throw new InvalidOperationException($"Cannot refund an order in status '{Status}'.");
        if (PaymentStatus != PaymentStatus.Captured)
            throw new InvalidOperationException("Only an order with captured payment can be refunded.");

        var normalizedReason = ValidateRequiredText(reason, ReasonMaxLength, nameof(reason));
        var normalizedNow = EnsureUtc(utcNow);

        Status = OrderStatus.Refunded;
        PaymentStatus = PaymentStatus.Refunded;
        RefundReason = normalizedReason;
        RefundedAt = normalizedNow;
        Touch(normalizedNow);

        RaiseDomainEvent(new OrderRefundedDomainEvent(Id, OrderNumber, CustomerId, TotalAmount, normalizedReason, normalizedNow));
    }

    private void EnsureStatus(OrderStatus requiredStatus, string operation)
    {
        if (Status != requiredStatus)
            throw new InvalidOperationException(
                $"Cannot {operation} for an order in status '{Status}'. Expected status '{requiredStatus}'.");
    }

    private static Money ValidateCurrency(Money money, Currency expectedCurrency, string paramName)
    {
        var validated = Money.From(money.Amount, money.Currency);
        if (validated.Currency != expectedCurrency)
            throw new ArgumentException(
                $"Monetary currency '{validated.Currency}' does not match order currency '{expectedCurrency}'.",
                paramName);

        return validated;
    }
}
