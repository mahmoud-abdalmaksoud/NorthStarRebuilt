using System.Net;
using System.Text;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Auth;
using NorthStar.Application.Payments;
using NorthStar.Application.Payments.Abstractions;
using NorthStar.Application.Payments.Commands;
using NorthStar.Domain.Payments;
using NorthStar.Domain.Payments.Enums;
using NorthStar.Domain.Payments.ValueObjects;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Security.Tests;

[Collection(DefaultSecurityApiCollection.Name)]
public sealed class PaymentsWebhookAndInputBoundsSecurityTests(DefaultSecurityApiFixture shared)
{
    [Fact]
    public async Task Payments_module_executes_fluent_validation_and_rejects_empty_guid_with_400()
    {
        var factory = shared.Factory;
        using var customer = factory.CreateAuthenticatedClient("customer-payments");

        using var response = await customer.PostAsync($"/api/payments/orders/{Guid.Empty}/checkout-session", content: null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("payments.validation", body);
    }

    [Fact]
    public async Task Stripe_webhook_rejects_forged_signature_with_401()
    {
        await using var factory = new SecurityTestApiFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Payments:Provider"] = "Stripe",
            ["Payments:Stripe:WebhookSecret"] = "whsec_security_test_secret_123456"
        });
        using var client = factory.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/payments/webhooks/stripe")
        {
            Content = new StringContent("{\"id\":\"evt_forged\",\"type\":\"checkout.session.completed\"}", Encoding.UTF8, "application/json")
        };
        request.Headers.Add("Stripe-Signature", "t=1700000000,v1=deadbeef");

        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Unbounded_pagination_page_overflow_and_invalid_order_number_return_400_not_500()
    {
        var factory = shared.Factory;
        using var customer = factory.CreateAuthenticatedClient("customer-page");
        using var admin = factory.CreateStaffClient("admin-page", NorthStar.Application.Common.Security.StaffRoles.SuperAdmin);

        using var overflowOrders = await customer.GetAsync("/api/orders?page=2147483647&pageSize=100");
        Assert.Equal(HttpStatusCode.BadRequest, overflowOrders.StatusCode);

        using var badOrderNumber = await admin.GetAsync("/api/admin/orders?orderNumber=INVALID!@%23");
        Assert.Equal(HttpStatusCode.BadRequest, badOrderNumber.StatusCode);

        using var overflowInventory = await admin.GetAsync("/api/inventory?page=2147483647&pageSize=100");
        Assert.Equal(HttpStatusCode.BadRequest, overflowInventory.StatusCode);
    }

    [Theory]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://127.0.0.1/internal.png")]
    [InlineData("https://localhost/admin.png")]
    [InlineData("http://10.0.0.1/secret.png")]
    [InlineData("http://192.168.1.50/router.png")]
    [InlineData("http://172.16.0.5/private.png")]
    [InlineData("http://[::1]/loopback.png")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///etc/passwd")]
    public void ProductImageUrl_rejects_ssrf_internal_and_non_http_schemes(string maliciousUrl)
    {
        Assert.Throws<ArgumentException>(() => ProductImageUrl.From(maliciousUrl));
    }

    [Fact]
    public async Task Partial_stripe_refund_does_not_mark_payment_fully_refunded()
    {
        var now = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        var payment = Payment.Create(
            PaymentId.New(), Guid.NewGuid(), "NS-20261206-PARTIAL1", "cust-1", "stripe",
            Money.From(100.00m, Currency.From("USD")), now);
        payment.AttachCheckoutSession("cs_partial_1", "https://checkout.stripe.com/c/pay/cs_partial_1", now.AddMinutes(30), "pi_partial_1", now);
        payment.MarkSucceeded("pi_partial_1", Money.From(100.00m, Currency.From("USD")), now);

        var gateway = new FakeWebhookGateway(new VerifiedWebhookEvent(
            "stripe", "evt_partial_refund", "charge.refunded", WebhookEventKind.ChargeRefunded,
            payment.Id.Value, payment.OrderId, null, "pi_partial_1", "re_partial_1", null,
            Amount: 25.00m, Currency: "USD", FailureCode: null, FailureReason: "Partial refund",
            OccurredAtUtc: now, IsFullRefund: false));

        var result = await SendWebhookAsync(payment, gateway);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.Processed);
        Assert.Equal(PaymentStatus.Succeeded, payment.Status);
    }

    [Fact]
    public async Task Late_payment_capture_on_cancelled_payment_triggers_automatic_refund()
    {
        var now = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        var payment = Payment.Create(
            PaymentId.New(), Guid.NewGuid(), "NS-20261206-LATE0001", "cust-1", "stripe",
            Money.From(50.00m, Currency.From("USD")), now);
        payment.AttachCheckoutSession("cs_late_1", "https://checkout.stripe.com/c/pay/cs_late_1", now.AddMinutes(30), null, now);
        payment.MarkCancelled("Reservation expired", now.AddMinutes(15));

        var gateway = new FakeWebhookGateway(new VerifiedWebhookEvent(
            "stripe", "evt_late_capture", "checkout.session.completed", WebhookEventKind.CheckoutSessionCompleted,
            payment.Id.Value, payment.OrderId, "cs_late_1", "pi_late_captured_1", null,
            SessionPaymentStatus: "paid", Amount: 50.00m, Currency: "USD",
            FailureCode: null, FailureReason: null, OccurredAtUtc: now.AddMinutes(20)));

        var result = await SendWebhookAsync(payment, gateway);

        Assert.True(result.IsSuccess);
        Assert.Equal(PaymentStatus.Cancelled, payment.Status);
        var refund = Assert.Single(gateway.RefundRequests);
        Assert.Equal("pi_late_captured_1", refund.PaymentIntentId);
        Assert.Equal(50.00m, refund.Amount.Amount);
        Assert.Equal($"late-refund-{payment.Id.Value:N}", refund.IdempotencyKey);
    }

    [Fact]
    public async Task Checkout_session_completed_with_non_paid_status_fails_closed()
    {
        var now = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        var payment = Payment.Create(
            PaymentId.New(), Guid.NewGuid(), "NS-20261206-FAILCL01", "cust-1", "stripe",
            Money.From(75.00m, Currency.From("USD")), now);
        payment.AttachCheckoutSession("cs_failclosed_1", "https://checkout.stripe.com/c/pay/cs_failclosed_1", now.AddMinutes(30), null, now);

        var gateway = new FakeWebhookGateway(new VerifiedWebhookEvent(
            "stripe", "evt_non_paid", "checkout.session.completed", WebhookEventKind.CheckoutSessionCompleted,
            payment.Id.Value, payment.OrderId, "cs_failclosed_1", "pi_non_paid_1", null,
            SessionPaymentStatus: null, Amount: 75.00m, Currency: "USD",
            FailureCode: null, FailureReason: null, OccurredAtUtc: now));

        var result = await SendWebhookAsync(payment, gateway);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.Processed);
        Assert.Equal(PaymentStatus.Pending, payment.Status);
    }

    private static async Task<Result<StripeWebhookResultDto>> SendWebhookAsync(Payment payment, IPaymentGateway gateway)
    {
        var services = new ServiceCollection();
        services.AddPaymentsApplication();
        services.AddSingleton<IPaymentGateway>(gateway);
        services.AddSingleton<IPaymentRepository>(new InMemoryPaymentRepository(payment));
        services.AddSingleton<IProcessedWebhookEventStore>(new InMemoryProcessedWebhookStore());
        services.AddSingleton<IPaymentsUnitOfWork>(new NoOpPaymentsUnitOfWork());
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        return await sender.Send(new ProcessStripeWebhookCommand("{}", "sig"), CancellationToken.None);
    }

    private sealed class FakeWebhookGateway(VerifiedWebhookEvent evt) : IPaymentGateway
    {
        public List<GatewayRefundRequest> RefundRequests { get; } = [];
        public string ProviderName => "stripe";
        public Task<Result<CheckoutSessionResult>> CreateCheckoutSessionAsync(CreateCheckoutSessionRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<Result<bool>> ExpireCheckoutSessionAsync(string sessionId, CancellationToken cancellationToken) =>
            Task.FromResult(Result<bool>.Success(true));
        public Task<Result<GatewayRefundResult>> RefundPaymentAsync(GatewayRefundRequest request, CancellationToken cancellationToken)
        {
            RefundRequests.Add(request);
            return Task.FromResult(Result<GatewayRefundResult>.Success(new GatewayRefundResult("stripe", "re_auto_1", "succeeded")));
        }
        public Result<VerifiedWebhookEvent> VerifyAndParseWebhook(string rawPayload, string? signatureHeader) =>
            Result<VerifiedWebhookEvent>.Success(evt);
    }

    private sealed class InMemoryPaymentRepository(Payment payment) : IPaymentRepository
    {
        public void Add(Payment p) { }
        public Task<Payment?> GetByIdForUpdateAsync(PaymentId id, CancellationToken ct) => Task.FromResult(id == payment.Id ? payment : null);
        public Task<Payment?> GetBySessionIdForUpdateAsync(string sessionId, CancellationToken ct) => Task.FromResult(payment.ExternalSessionId == sessionId ? payment : null);
        public Task<Payment?> GetByPaymentIntentIdForUpdateAsync(string paymentIntentId, CancellationToken ct) => Task.FromResult(payment.ExternalPaymentIntentId == paymentIntentId ? payment : null);
        public Task<Payment?> GetLatestByOrderIdForUpdateAsync(Guid orderId, CancellationToken ct) => Task.FromResult(payment.OrderId == orderId ? payment : null);
    }

    private sealed class InMemoryProcessedWebhookStore : IProcessedWebhookEventStore
    {
        private readonly HashSet<string> _seen = [];
        public Task<bool> ExistsAsync(string provider, string providerEventId, CancellationToken ct) => Task.FromResult(_seen.Contains(providerEventId));
        public void Stage(string provider, string providerEventId, string eventType, Guid? paymentId, Guid? orderId, string outcome, DateTime processedAtUtc) => _seen.Add(providerEventId);
        public Task<bool> TryRecordAsync(string provider, string providerEventId, string eventType, Guid? paymentId, Guid? orderId, string outcome, DateTime processedAtUtc, CancellationToken ct) =>
            Task.FromResult(_seen.Add(providerEventId));
    }

    private sealed class NoOpPaymentsUnitOfWork : IPaymentsUnitOfWork
    {
        public Task BeginAsync(CancellationToken ct) => Task.CompletedTask;
        public Task CommitAsync(CancellationToken ct) => Task.CompletedTask;
        public Task RollbackAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
