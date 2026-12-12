namespace NorthStar.Application.Payments;

public static class PaymentsErrors
{
    public static readonly Error OrderNotFound = new(
        "payments.order_not_found",
        "The requested order was not found.",
        ErrorKind.NotFound,
        "orderId");

    public static readonly Error OrderNotPayable = Error.Conflict(
        "payments.order_not_payable",
        "The order is not in a payable state.",
        "orderId");

    public static readonly Error PaymentNotFound = new(
        "payments.not_found",
        "The requested payment was not found.",
        ErrorKind.NotFound,
        "paymentId");

    public static readonly Error InvalidStatusTransition = Error.Conflict(
        "payments.invalid_status_transition",
        "The requested operation is not permitted for the payment's current status.",
        "status");

    public static readonly Error GatewayUnavailable = new(
        "payments.gateway_unavailable",
        "Unable to communicate with the payment provider. Please try again.",
        ErrorKind.Unavailable,
        "payment");

    public static Error GatewayFailed(string message) => new(
        "payments.gateway_error",
        message,
        ErrorKind.Unavailable,
        "payment");

    public static readonly Error InvalidWebhookSignature = new(
        "payments.invalid_webhook_signature",
        "The payment webhook signature is missing or invalid.",
        ErrorKind.Unauthorized,
        "signature");

    public static readonly Error InvalidWebhookPayload = new(
        "payments.invalid_webhook_payload",
        "The payment webhook payload is malformed or missing required fields.",
        ErrorKind.Validation,
        "payload");

    public static readonly Error PaymentAmountMismatch = Error.Conflict(
        "payments.amount_mismatch",
        "The confirmed payment amount or currency does not match the authoritative order total.",
        "amount");

    public static readonly Error DuplicateWebhookEvent = Error.Conflict(
        "payments.duplicate_webhook_event",
        "This payment webhook event has already been processed.",
        "eventId");

    public static readonly Error ConcurrentModification = Error.Conflict(
        "payments.concurrent_modification",
        "The payment record was modified concurrently. Please retry the operation.");

    public static readonly Error ActivePaymentAlreadyExists = Error.Conflict(
        "payments.active_payment_exists",
        "An active checkout payment already exists for this order.",
        "orderId");

    public static readonly Error RefundNotAllowed = Error.Conflict(
        "payments.refund_not_allowed",
        "Only a succeeded payment with a provider payment intent can be refunded.",
        "paymentId");

    public static readonly Error RefundFailed = new(
        "payments.refund_failed",
        "Unable to process the refund with the payment provider.",
        ErrorKind.Unavailable,
        "refund");

    public static readonly Error CodStripeNotAllowed = Error.Conflict(
        "payments.cod_stripe_not_allowed",
        "Cash on Delivery orders cannot enter online Stripe payment processing.",
        "paymentMethod");

    public static readonly Error CodPaymentRequired = Error.Conflict(
        "payments.cod_payment_required",
        "Cash collection confirmation is only supported for Cash on Delivery payments.",
        "paymentMethod");

    public static readonly Error PaymentAlreadyConfirmed = Error.Conflict(
        "payments.already_confirmed",
        "Payment has already been confirmed for this order.",
        "status");
}
