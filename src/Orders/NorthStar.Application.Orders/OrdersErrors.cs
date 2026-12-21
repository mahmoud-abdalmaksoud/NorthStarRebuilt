namespace NorthStar.Application.Orders;

public static class OrdersErrors
{
    public static readonly Error EmptyCart = Error.Conflict(
        "orders.empty_cart",
        "Your shopping cart is empty. Add items before checking out.",
        "cart");

    public static readonly Error ProductUnavailable = Error.Conflict(
        "orders.product_unavailable",
        "One or more products in your cart are no longer available.",
        "items");

    public static readonly Error InsufficientStock = Error.Conflict(
        "orders.insufficient_stock",
        "One or more items in your cart do not have sufficient available inventory.",
        "items");

    public static readonly Error InvalidShippingMethod = new(
        "orders.invalid_shipping_method",
        "The selected shipping method is not available.",
        ErrorKind.Validation,
        "shippingMethodCode");

    public static readonly Error InvalidCoupon = new(
        "orders.invalid_coupon",
        "The supplied coupon code is invalid or no longer active.",
        ErrorKind.Validation,
        "couponCode");

    public static readonly Error CouponExpired = new(
        "orders.coupon_expired",
        "The supplied coupon code has expired.",
        ErrorKind.Validation,
        "couponCode");

    public static Error CouponMinimumNotMet(decimal minimumSubtotal, string currency) => new(
        "orders.coupon_minimum_not_met",
        $"This coupon requires a minimum subtotal of {minimumSubtotal:0.00} {currency}.",
        ErrorKind.Validation,
        "couponCode");

    public static readonly Error PriceChanged = Error.Conflict(
        "orders.price_changed",
        "Order pricing has changed since your checkout summary was calculated. Review the updated summary before placing the order.",
        "expectedTotal");

    public static readonly Error IdempotencyKeyMismatch = Error.Conflict(
        "orders.idempotency_key_mismatch",
        "This idempotency key was already used with a different checkout payload.",
        "idempotencyKey");

    public static readonly Error CheckoutInProgress = Error.Conflict(
        "orders.checkout_in_progress",
        "A checkout request with this idempotency key is currently being processed. Please retry shortly.",
        "idempotencyKey");

    public static readonly Error OrderNotFound = new(
        "orders.not_found",
        "The requested order was not found.",
        ErrorKind.NotFound,
        "orderId");

    public static readonly Error InvalidStatusTransition = Error.Conflict(
        "orders.invalid_status_transition",
        "The requested operation is not permitted for the order's current status.",
        "status");

    public static readonly Error PaymentInitiationFailed = new(
        "orders.payment_initiation_failed",
        "Unable to initiate payment with the payment provider. Your inventory reservation has been released.",
        ErrorKind.Unavailable,
        "payment");

    public static readonly Error PaymentRefundFailed = new(
        "orders.payment_refund_failed",
        "Unable to process refund with the payment provider.",
        ErrorKind.Unavailable,
        "payment");

    public static readonly Error InvalidWebhookSignature = new(
        "orders.invalid_webhook_signature",
        "The payment webhook signature is missing or invalid.",
        ErrorKind.Unauthorized,
        "signature");

    public static readonly Error PaymentIntentMismatch = Error.Conflict(
        "orders.payment_intent_mismatch",
        "The payment event does not match the payment intent assigned to this order.",
        "paymentIntentId");

    public static readonly Error PaymentAmountMismatch = Error.Conflict(
        "orders.payment_amount_mismatch",
        "The confirmed payment amount or currency does not match the order total.",
        "amount");

    public static readonly Error DuplicatePaymentEvent = Error.Conflict(
        "orders.duplicate_payment_event",
        "This payment webhook event has already been processed.",
        "eventId");

    public static readonly Error DuplicateOrderNumber = Error.Conflict(
        "orders.duplicate_order_number",
        "An order with this order number already exists.");

    public static readonly Error ConcurrentModification = Error.Conflict(
        "orders.concurrent_modification",
        "The order was modified concurrently. Please retry the operation.");

    public static readonly Error InvalidPaymentMethod = new(
        "orders.invalid_payment_method",
        "The selected payment method is not supported. Supported methods are 'stripe' and 'cashOnDelivery'.",
        ErrorKind.Validation,
        "paymentMethod");

    public static readonly Error CodPaymentRequired = Error.Conflict(
        "orders.cod_payment_required",
        "Cash collection confirmation is only permitted for Cash on Delivery orders.",
        "paymentMethod");

    public static readonly Error PaymentAlreadyConfirmed = Error.Conflict(
        "orders.payment_already_confirmed",
        "Payment has already been confirmed for this order.",
        "paymentStatus");

    public static readonly Error CodRefundNotAllowed = Error.Conflict(
        "orders.cod_refund_not_allowed",
        "Online payment gateway refunds are not supported for Cash on Delivery orders.",
        "paymentMethod");
}
