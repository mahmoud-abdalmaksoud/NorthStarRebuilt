using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Payments.Abstractions;
using NorthStar.Domain.Payments;
using NorthStar.Domain.Payments.ValueObjects;

namespace NorthStar.Persistence.Payments.Application;

internal sealed class PaymentRepository(PaymentsDbContext context) : IPaymentRepository
{
    public void Add(Payment payment) => context.Payments.Add(payment);

    public Task<Payment?> GetByIdForUpdateAsync(PaymentId id, CancellationToken cancellationToken) =>
        context.Payments.FirstOrDefaultAsync(p => p.Id == id, cancellationToken);

    public Task<Payment?> GetBySessionIdForUpdateAsync(string sessionId, CancellationToken cancellationToken) =>
        context.Payments.FirstOrDefaultAsync(p => p.ExternalSessionId == sessionId, cancellationToken);

    public Task<Payment?> GetByPaymentIntentIdForUpdateAsync(string paymentIntentId, CancellationToken cancellationToken) =>
        context.Payments.FirstOrDefaultAsync(p => p.ExternalPaymentIntentId == paymentIntentId, cancellationToken);

    public Task<Payment?> GetLatestByOrderIdForUpdateAsync(Guid orderId, CancellationToken cancellationToken) =>
        context.Payments
            .Where(p => p.OrderId == orderId)
            .OrderByDescending(p => p.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
}

internal sealed class PaymentReadRepository(PaymentsDbContext context) : IPaymentReadRepository
{
    public Task<Payment?> GetByIdAsync(PaymentId id, CancellationToken cancellationToken) =>
        context.Payments.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, cancellationToken);

    public Task<Payment?> GetBySessionIdAsync(string sessionId, CancellationToken cancellationToken) =>
        context.Payments.AsNoTracking().FirstOrDefaultAsync(p => p.ExternalSessionId == sessionId, cancellationToken);

    public Task<Payment?> GetLatestByOrderIdAsync(Guid orderId, CancellationToken cancellationToken) =>
        context.Payments.AsNoTracking()
            .Where(p => p.OrderId == orderId)
            .OrderByDescending(p => p.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<Payment>> GetByOrderIdAsync(Guid orderId, CancellationToken cancellationToken) =>
        await context.Payments.AsNoTracking()
            .Where(p => p.OrderId == orderId)
            .OrderByDescending(p => p.CreatedAt)
            .ToArrayAsync(cancellationToken);
}
