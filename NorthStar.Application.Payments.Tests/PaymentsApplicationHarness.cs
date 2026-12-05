using MediatR;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Payments.Abstractions;
using NorthStar.Application.Payments.Contracts;
using NorthStar.Domain.Payments;
using NorthStar.Domain.Payments.ValueObjects;

namespace NorthStar.Application.Payments.Tests;

internal sealed class PaymentsApplicationHarness : IAsyncDisposable
{
    private readonly ServiceProvider _provider;

    public PaymentsApplicationHarness(PaymentsOptions? options = null)
    {
        Time = new MutableTimeProvider(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));
        OrderInfo = new FakeOrderPaymentInfoProvider();
        Store = new InMemoryPaymentsStore();
        ProcessedEvents = new InMemoryProcessedWebhookEventStore(Store);
        Gateway = new FakePaymentGateway(Time);
        OutboxTrigger = new RecordingOutboxTrigger();

        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(Time);
        services.AddPaymentsApplication(options ?? new PaymentsOptions { Provider = PaymentsOptions.StripeProvider });
        services.AddSingleton<IOrderPaymentInfoProvider>(OrderInfo);
        services.AddSingleton<IPaymentRepository>(Store);
        services.AddSingleton<IPaymentReadRepository>(Store);
        services.AddSingleton<IPaymentsUnitOfWork>(Store);
        services.AddSingleton<IProcessedWebhookEventStore>(ProcessedEvents);
        services.AddSingleton<IPaymentGateway>(Gateway);
        services.AddSingleton<IPaymentsOutboxTrigger>(OutboxTrigger);

        _provider = services.BuildServiceProvider();
    }

    public MutableTimeProvider Time { get; }
    public FakeOrderPaymentInfoProvider OrderInfo { get; }
    public InMemoryPaymentsStore Store { get; }
    public InMemoryProcessedWebhookEventStore ProcessedEvents { get; }
    public FakePaymentGateway Gateway { get; }
    public RecordingOutboxTrigger OutboxTrigger { get; }

    public ISender Sender => _provider.GetRequiredService<ISender>();
    public IPaymentsService PaymentsService => _provider.GetRequiredService<IPaymentsService>();

    public OrderPaymentSnapshot SeedOrder(
        Guid? orderId = null,
        string customerId = "customer-1",
        bool isPayable = true,
        decimal subtotal = 160m,
        decimal discountAmount = 16m,
        decimal shippingCost = 0m,
        decimal taxAmount = 11.52m,
        string currency = "USD")
    {
        var id = orderId ?? Guid.NewGuid();
        var total = subtotal - discountAmount + shippingCost + taxAmount;
        var snapshot = new OrderPaymentSnapshot(
            id,
            $"ORD-20261202-{id.ToString("N")[..6].ToUpperInvariant()}",
            customerId,
            isPayable,
            subtotal,
            discountAmount,
            shippingCost,
            taxAmount,
            total,
            currency,
            discountAmount > 0 ? "WELCOME10" : null,
            "Standard Shipping",
            Time.GetUtcNow().UtcDateTime.AddMinutes(15),
            [new OrderPaymentLineItem("Alpine Parka", "Size M / Navy", 80m, 2)],
            $"{customerId}@example.test");

        OrderInfo.Orders[id] = snapshot;
        return snapshot;
    }

    public ValueTask DisposeAsync() => _provider.DisposeAsync();
}

internal sealed class MutableTimeProvider(DateTimeOffset initial) : TimeProvider
{
    private DateTimeOffset _now = initial;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan delta) => _now = _now.Add(delta);
}

internal sealed class FakeOrderPaymentInfoProvider : IOrderPaymentInfoProvider
{
    public Dictionary<Guid, OrderPaymentSnapshot> Orders { get; } = [];

    public Task<OrderPaymentSnapshot?> GetOrderForPaymentAsync(
        Guid orderId, string actorUserId, bool isAdmin, CancellationToken cancellationToken)
    {
        if (!Orders.TryGetValue(orderId, out var snapshot))
            return Task.FromResult<OrderPaymentSnapshot?>(null);

        if (!isAdmin && !string.Equals(snapshot.CustomerId, actorUserId, StringComparison.Ordinal))
            return Task.FromResult<OrderPaymentSnapshot?>(null);

        return Task.FromResult<OrderPaymentSnapshot?>(snapshot);
    }
}

internal sealed class InMemoryPaymentsStore : IPaymentRepository, IPaymentReadRepository, IPaymentsUnitOfWork
{
    private readonly List<Payment> _payments = [];
    private readonly List<Payment> _stagedAdds = [];
    public List<(string Provider, string EventId, string EventType, Guid? PaymentId, Guid? OrderId, string Outcome)> StagedEvents { get; } = [];
    public HashSet<(string Provider, string EventId)> CommittedEvents { get; } = [];
    public bool FailNextCommitWithDuplicateEvent { get; set; }
    private bool _inTransaction;

    public IReadOnlyList<Payment> AllPayments => _payments.AsReadOnly();

    public void Add(Payment payment)
    {
        if (_inTransaction)
            _stagedAdds.Add(payment);
        else
            _payments.Add(payment);
    }

    public Task<Payment?> GetByIdForUpdateAsync(PaymentId id, CancellationToken cancellationToken) =>
        Task.FromResult(_payments.Concat(_stagedAdds).FirstOrDefault(p => p.Id == id));

    public Task<Payment?> GetBySessionIdForUpdateAsync(string sessionId, CancellationToken cancellationToken) =>
        Task.FromResult(_payments.Concat(_stagedAdds).FirstOrDefault(p =>
            string.Equals(p.ExternalSessionId, sessionId, StringComparison.Ordinal)));

    public Task<Payment?> GetByPaymentIntentIdForUpdateAsync(string paymentIntentId, CancellationToken cancellationToken) =>
        Task.FromResult(_payments.Concat(_stagedAdds).FirstOrDefault(p =>
            string.Equals(p.ExternalPaymentIntentId, paymentIntentId, StringComparison.Ordinal)));

    public Task<Payment?> GetLatestByOrderIdForUpdateAsync(Guid orderId, CancellationToken cancellationToken) =>
        Task.FromResult(_payments.Concat(_stagedAdds)
            .Where(p => p.OrderId == orderId)
            .OrderByDescending(p => p.CreatedAt)
            .FirstOrDefault());

    public Task<Payment?> GetByIdAsync(PaymentId id, CancellationToken cancellationToken) =>
        GetByIdForUpdateAsync(id, cancellationToken);

    public Task<Payment?> GetBySessionIdAsync(string sessionId, CancellationToken cancellationToken) =>
        GetBySessionIdForUpdateAsync(sessionId, cancellationToken);

    public Task<Payment?> GetLatestByOrderIdAsync(Guid orderId, CancellationToken cancellationToken) =>
        GetLatestByOrderIdForUpdateAsync(orderId, cancellationToken);

    public Task<IReadOnlyList<Payment>> GetByOrderIdAsync(Guid orderId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Payment>>(_payments.Where(p => p.OrderId == orderId)
            .OrderByDescending(p => p.CreatedAt).ToArray());

    public Task BeginAsync(CancellationToken cancellationToken)
    {
        _inTransaction = true;
        _stagedAdds.Clear();
        StagedEvents.Clear();
        return Task.CompletedTask;
    }

    public Task CommitAsync(CancellationToken cancellationToken)
    {
        if (FailNextCommitWithDuplicateEvent)
        {
            FailNextCommitWithDuplicateEvent = false;
            throw new PaymentsUniqueConstraintException(
                PaymentsUniqueConstraintKind.ProcessedWebhookEvent,
                "Simulated concurrent duplicate event PK violation.");
        }

        foreach (var ev in StagedEvents)
        {
            if (!CommittedEvents.Add((ev.Provider, ev.EventId)))
            {
                throw new PaymentsUniqueConstraintException(
                    PaymentsUniqueConstraintKind.ProcessedWebhookEvent,
                    "Duplicate event.");
            }
        }

        _payments.AddRange(_stagedAdds);
        _stagedAdds.Clear();
        StagedEvents.Clear();
        _inTransaction = false;
        return Task.CompletedTask;
    }

    public Task RollbackAsync(CancellationToken cancellationToken)
    {
        _stagedAdds.Clear();
        StagedEvents.Clear();
        _inTransaction = false;
        return Task.CompletedTask;
    }
}

internal sealed class InMemoryProcessedWebhookEventStore(InMemoryPaymentsStore store) : IProcessedWebhookEventStore
{
    public Task<bool> ExistsAsync(string provider, string providerEventId, CancellationToken cancellationToken) =>
        Task.FromResult(store.CommittedEvents.Contains((provider, providerEventId)));

    public void Stage(
        string provider, string providerEventId, string eventType,
        Guid? paymentId, Guid? orderId, string outcome, DateTime processedAtUtc) =>
        store.StagedEvents.Add((provider, providerEventId, eventType, paymentId, orderId, outcome));

    public Task<bool> TryRecordAsync(
        string provider, string providerEventId, string eventType,
        Guid? paymentId, Guid? orderId, string outcome, DateTime processedAtUtc,
        CancellationToken cancellationToken) =>
        Task.FromResult(store.CommittedEvents.Add((provider, providerEventId)));
}

internal sealed class FakePaymentGateway(TimeProvider timeProvider) : IPaymentGateway
{
    public string ProviderName => "stripe";
    public int CreateSessionCalls { get; private set; }
    public int ExpireSessionCalls { get; private set; }
    public int RefundCalls { get; private set; }
    public CreateCheckoutSessionRequest? LastCreateRequest { get; private set; }
    public Result<CheckoutSessionResult>? NextCreateSessionResult { get; set; }
    public Exception? NextCreateSessionException { get; set; }
    public Result<GatewayRefundResult>? NextRefundResult { get; set; }
    public Func<string, string?, Result<VerifiedWebhookEvent>>? WebhookVerifier { get; set; }

    public Task<Result<CheckoutSessionResult>> CreateCheckoutSessionAsync(
        CreateCheckoutSessionRequest request, CancellationToken cancellationToken)
    {
        CreateSessionCalls++;
        LastCreateRequest = request;

        if (NextCreateSessionException is not null)
        {
            var ex = NextCreateSessionException;
            NextCreateSessionException = null;
            throw ex;
        }

        if (NextCreateSessionResult is not null)
        {
            var res = NextCreateSessionResult;
            NextCreateSessionResult = null;
            return Task.FromResult(res);
        }

        var sessionId = $"cs_test_{request.PaymentId:N}"[..24];
        return Task.FromResult(Result<CheckoutSessionResult>.Success(new CheckoutSessionResult(
            ProviderName,
            sessionId,
            $"https://checkout.stripe.com/c/pay/{sessionId}",
            null,
            "open",
            timeProvider.GetUtcNow().UtcDateTime.AddMinutes(30))));
    }

    public Task<Result<bool>> ExpireCheckoutSessionAsync(string sessionId, CancellationToken cancellationToken)
    {
        ExpireSessionCalls++;
        return Task.FromResult(Result<bool>.Success(true));
    }

    public Task<Result<GatewayRefundResult>> RefundPaymentAsync(
        GatewayRefundRequest request, CancellationToken cancellationToken)
    {
        RefundCalls++;
        if (NextRefundResult is not null)
        {
            var res = NextRefundResult;
            NextRefundResult = null;
            return Task.FromResult(res);
        }

        return Task.FromResult(Result<GatewayRefundResult>.Success(
            new GatewayRefundResult(ProviderName, $"re_test_{request.PaymentId:N}"[..20], "succeeded")));
    }

    public Result<VerifiedWebhookEvent> VerifyAndParseWebhook(string rawPayload, string? signatureHeader)
    {
        if (WebhookVerifier is not null)
            return WebhookVerifier(rawPayload, signatureHeader);

        return Result<VerifiedWebhookEvent>.Failure(PaymentsErrors.InvalidWebhookSignature);
    }
}

internal sealed class RecordingOutboxTrigger : IPaymentsOutboxTrigger
{
    public int FlushCalls { get; private set; }

    public Task FlushBestEffortAsync(CancellationToken cancellationToken)
    {
        FlushCalls++;
        return Task.CompletedTask;
    }
}
