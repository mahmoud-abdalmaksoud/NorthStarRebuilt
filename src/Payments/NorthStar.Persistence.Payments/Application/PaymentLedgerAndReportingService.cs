using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Payments.Abstractions;
using NorthStar.Application.Payments.Contracts;
using NorthStar.Domain.Payments;
using NorthStar.Domain.Payments.Enums;
using NorthStar.Persistence.Payments.Entities;

namespace NorthStar.Persistence.Payments.Application;

internal sealed class PaymentLedgerAndReportingService(
    PaymentsDbContext db,
    TimeProvider timeProvider) : IPaymentLedgerStore, IPaymentsReportingService
{
    public void StageTransaction(PaymentTransactionWrite record)
    {
        var alreadyStaged = db.ChangeTracker.Entries<PaymentTransaction>()
            .Any(e => string.Equals(e.Entity.ProviderTransactionId, record.ProviderTransactionId, StringComparison.Ordinal));
        if (alreadyStaged)
            return;

        db.PaymentTransactions.Add(new PaymentTransaction
        {
            Id = Guid.CreateVersion7(),
            PaymentId = record.PaymentId,
            OrderId = record.OrderId,
            CustomerId = record.CustomerId,
            TransactionType = record.TransactionType,
            IsPrimaryPayment = record.IsPrimaryPayment,
            Provider = record.Provider,
            ProviderTransactionId = record.ProviderTransactionId,
            Amount = decimal.Round(record.Amount, 2, MidpointRounding.ToEven),
            Currency = record.Currency.ToUpperInvariant(),
            IsPartialRefund = record.IsPartialRefund,
            IsExternallyInitiated = record.IsExternallyInitiated,
            IsLiveMode = record.IsLiveMode,
            Reason = record.Reason,
            ProviderOccurredAtUtc = DateTime.SpecifyKind(record.ProviderOccurredAtUtc, DateTimeKind.Utc),
            RecordedAtUtc = DateTime.SpecifyKind(record.RecordedAtUtc, DateTimeKind.Utc)
        });
    }

    public Task<bool> TransactionExistsAsync(string providerTransactionId, CancellationToken cancellationToken = default) =>
        db.PaymentTransactions.AsNoTracking()
            .AnyAsync(t => t.ProviderTransactionId == providerTransactionId, cancellationToken);

    public Task<bool> HasLocalRefundOperationForRefundIdAsync(string providerRefundId, CancellationToken cancellationToken = default) =>
        db.RefundOperations.AsNoTracking()
            .AnyAsync(r => r.ProviderRefundId == providerRefundId, cancellationToken);

    public async Task<RefundOperationState?> GetRefundOperationByKeyAsync(string idempotencyKey, CancellationToken cancellationToken = default)
    {
        var op = await db.RefundOperations.AsNoTracking()
            .SingleOrDefaultAsync(r => r.IdempotencyKey == idempotencyKey, cancellationToken);
        return op is null ? null : MapState(op);
    }

    public async Task<RefundOperationState> CreatePendingRefundOperationAsync(
        Guid paymentId,
        Guid orderId,
        string idempotencyKey,
        decimal amount,
        string currency,
        string reason,
        string? actorId,
        string? traceId,
        DateTime utcNow,
        CancellationToken cancellationToken = default)
    {
        var existing = await db.RefundOperations.AsNoTracking()
            .SingleOrDefaultAsync(r => r.IdempotencyKey == idempotencyKey, cancellationToken);
        if (existing is not null)
            return MapState(existing);

        var op = new RefundOperation
        {
            Id = Guid.CreateVersion7(),
            PaymentId = paymentId,
            OrderId = orderId,
            IdempotencyKey = idempotencyKey,
            Amount = decimal.Round(amount, 2, MidpointRounding.ToEven),
            Currency = currency.ToUpperInvariant(),
            Reason = reason,
            Status = "Pending",
            ActorId = actorId,
            TraceId = traceId,
            CreatedAtUtc = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc),
            UpdatedAtUtc = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc)
        };

        db.RefundOperations.Add(op);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return MapState(op);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            var raceWinner = await db.RefundOperations.AsNoTracking()
                .SingleAsync(r => r.IdempotencyKey == idempotencyKey, cancellationToken);
            return MapState(raceWinner);
        }
    }

    public async Task UpdateRefundOperationAsync(
        Guid operationId,
        string status,
        string? providerRefundId,
        string? errorCode,
        string? errorMessage,
        DateTime utcNow,
        CancellationToken cancellationToken = default)
    {
        var op = await db.RefundOperations.SingleOrDefaultAsync(r => r.Id == operationId, cancellationToken);
        if (op is null) return;

        op.Status = status;
        if (!string.IsNullOrWhiteSpace(providerRefundId))
            op.ProviderRefundId = providerRefundId;
        op.ErrorCode = errorCode;
        op.ErrorMessage = errorMessage;
        op.UpdatedAtUtc = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<OrderPaymentLedgerDto> GetOrderLedgerAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var payments = await db.Payments.AsNoTracking()
            .Where(p => p.OrderId == orderId)
            .OrderByDescending(p => p.CreatedAt)
            .ToListAsync(cancellationToken);
        var primary = payments.FirstOrDefault();

        var transactions = await db.PaymentTransactions.AsNoTracking()
            .Where(t => t.OrderId == orderId)
            .OrderBy(t => t.ProviderOccurredAtUtc)
            .ToListAsync(cancellationToken);

        var refundOps = await db.RefundOperations.AsNoTracking()
            .Where(r => r.OrderId == orderId)
            .OrderByDescending(r => r.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        var captured = transactions.Where(t => t.TransactionType == "Capture").Sum(t => t.Amount);
        var refunded = transactions.Where(t => t.TransactionType == "Refund").Sum(t => t.Amount);
        if (captured == 0m && primary is not null && primary.Status is PaymentStatus.Succeeded or PaymentStatus.Refunded)
            captured = primary.Amount.Amount;
        if (refunded == 0m && primary is not null && primary.Status == PaymentStatus.Refunded)
            refunded = primary.Amount.Amount;

        var hasExceptions = refundOps.Any(r => r.Status is "Ambiguous" or "Failed") ||
                            transactions.Any(t => t.TransactionType is "LateCapture" or "DuplicateCapture");

        return new OrderPaymentLedgerDto(
            orderId,
            primary?.Id.Value,
            primary?.Provider,
            primary?.Status.ToString(),
            primary?.ExternalPaymentIntentId,
            primary?.Amount.Amount,
            primary?.Currency.Code,
            captured,
            refunded,
            captured - refunded,
            hasExceptions,
            transactions.Select(MapTx).ToArray(),
            refundOps.Select(MapRefundOp).ToArray(),
            primary?.PaymentMethod.ToString());
    }

    public async Task<ConfirmedRevenueAnalyticsDto> GetConfirmedRevenueAnalyticsAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        TimeZoneInfo storeTimeZone,
        CancellationToken cancellationToken = default)
    {
        var fromDt = fromUtc.UtcDateTime;
        var toDt = toUtc.UtcDateTime;
        var prevFromDt = fromDt - (toDt - fromDt);

        var txs = await db.PaymentTransactions.AsNoTracking()
            .Where(t => t.ProviderOccurredAtUtc >= fromDt && t.ProviderOccurredAtUtc < toDt)
            .OrderByDescending(t => t.ProviderOccurredAtUtc)
            .ToListAsync(cancellationToken);

        var prevTxs = await db.PaymentTransactions.AsNoTracking()
            .Where(t => t.ProviderOccurredAtUtc >= prevFromDt && t.ProviderOccurredAtUtc < fromDt)
            .Select(t => new { t.TransactionType, t.Amount })
            .ToListAsync(cancellationToken);

        // Fallback to legacy settled Payments created before ledger rollout if they have no PaymentTransaction row.
        var txPaymentIds = txs.Select(t => t.PaymentId).ToHashSet();
        var legacySettled = await db.Payments.AsNoTracking()
            .Where(p => p.CompletedAt != null && p.CompletedAt >= fromDt && p.CompletedAt < toDt)
            .Select(p => new
            {
                Id = p.Id,
                p.OrderId,
                p.CustomerId,
                Amount = EF.Property<decimal>(p, Payment.AmountFieldName),
                p.Currency,
                p.CompletedAt,
                p.RefundedAt,
                p.Status,
                p.Provider,
                p.ExternalPaymentIntentId,
                p.ExternalRefundId
            })
            .ToListAsync(cancellationToken);

        var combined = new List<PaymentTransaction>(txs);
        foreach (var lp in legacySettled)
        {
            if (txPaymentIds.Contains(lp.Id.Value)) continue;
            combined.Add(new PaymentTransaction
            {
                Id = lp.Id.Value,
                PaymentId = lp.Id.Value,
                OrderId = lp.OrderId,
                CustomerId = lp.CustomerId,
                TransactionType = "Capture",
                IsPrimaryPayment = true,
                Provider = lp.Provider,
                ProviderTransactionId = lp.ExternalPaymentIntentId ?? $"legacy-cap-{lp.Id.Value:N}",
                Amount = lp.Amount,
                Currency = lp.Currency.Code,
                ProviderOccurredAtUtc = DateTime.SpecifyKind(lp.CompletedAt!.Value, DateTimeKind.Utc),
                RecordedAtUtc = DateTime.SpecifyKind(lp.CompletedAt.Value, DateTimeKind.Utc)
            });
            if (lp.Status == PaymentStatus.Refunded && lp.RefundedAt.HasValue && lp.RefundedAt.Value >= fromDt && lp.RefundedAt.Value < toDt)
            {
                combined.Add(new PaymentTransaction
                {
                    Id = Guid.CreateVersion7(),
                    PaymentId = lp.Id.Value,
                    OrderId = lp.OrderId,
                    CustomerId = lp.CustomerId,
                    TransactionType = "Refund",
                    IsPrimaryPayment = true,
                    Provider = lp.Provider,
                    ProviderTransactionId = lp.ExternalRefundId ?? $"legacy-ref-{lp.Id.Value:N}",
                    Amount = lp.Amount,
                    Currency = lp.Currency.Code,
                    Reason = "Legacy refunded payment",
                    ProviderOccurredAtUtc = DateTime.SpecifyKind(lp.RefundedAt.Value, DateTimeKind.Utc),
                    RecordedAtUtc = DateTime.SpecifyKind(lp.RefundedAt.Value, DateTimeKind.Utc)
                });
            }
        }

        var captures = combined.Where(t => t.TransactionType == "Capture").ToArray();
        var refunds = combined.Where(t => t.TransactionType == "Refund").ToArray();
        var lateOrDup = combined.Count(t => t.TransactionType is "LateCapture" or "DuplicateCapture");

        var gross = captures.Sum(t => t.Amount);
        var refundTotal = refunds.Sum(t => t.Amount);
        var net = gross - refundTotal;
        var aov = captures.Length > 0 ? decimal.Round(gross / captures.Length, 2, MidpointRounding.ToEven) : 0m;

        var prevGross = prevTxs.Where(t => t.TransactionType == "Capture").Sum(t => t.Amount);
        var prevRefunds = prevTxs.Where(t => t.TransactionType == "Refund").Sum(t => t.Amount);

        var dailyMap = new Dictionary<DateOnly, (decimal Gross, decimal Refunds, int Captures, int RefundsCount)>();
        var startLocal = TimeZoneInfo.ConvertTimeFromUtc(fromDt, storeTimeZone).Date;
        var endLocal = TimeZoneInfo.ConvertTimeFromUtc(toDt.AddTicks(-1), storeTimeZone).Date;
        for (var d = startLocal; d <= endLocal; d = d.AddDays(1))
            dailyMap[DateOnly.FromDateTime(d)] = (0m, 0m, 0, 0);

        foreach (var t in captures)
        {
            var local = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(t.ProviderOccurredAtUtc, DateTimeKind.Utc), storeTimeZone));
            var cur = dailyMap.GetValueOrDefault(local);
            dailyMap[local] = (cur.Gross + t.Amount, cur.Refunds, cur.Captures + 1, cur.RefundsCount);
        }
        foreach (var t in refunds)
        {
            var local = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(t.ProviderOccurredAtUtc, DateTimeKind.Utc), storeTimeZone));
            var cur = dailyMap.GetValueOrDefault(local);
            dailyMap[local] = (cur.Gross, cur.Refunds + t.Amount, cur.Captures, cur.RefundsCount + 1);
        }

        var dailySeries = dailyMap.OrderBy(kv => kv.Key)
            .Select(kv => new RevenueDailyPointDto(
                kv.Key.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                kv.Value.Gross,
                kv.Value.Refunds,
                kv.Value.Gross - kv.Value.Refunds,
                kv.Value.Captures,
                kv.Value.RefundsCount))
            .ToArray();

        var exceptions = await GetPaymentExceptionsAsync(1, cancellationToken);
        var currency = captures.FirstOrDefault()?.Currency ?? refunds.FirstOrDefault()?.Currency ?? "USD";

        return new ConfirmedRevenueAnalyticsDto(
            fromUtc,
            toUtc,
            currency,
            gross,
            refundTotal,
            net,
            captures.Length,
            refunds.Length,
            refunds.Count(r => r.IsPartialRefund),
            refunds.Count(r => r.IsExternallyInitiated),
            lateOrDup,
            aov,
            prevGross,
            prevGross - prevRefunds,
            dailySeries,
            refunds.Select(MapTx).ToArray(),
            exceptions.TotalExceptions,
            exceptions.LastReconciledAtUtc,
            exceptions.ReconciliationStatus);
    }

    public async Task<IReadOnlyDictionary<string, CustomerSpendingDto>> GetCustomerSpendingAsync(
        IReadOnlyCollection<string> customerIds,
        CancellationToken cancellationToken = default)
    {
        if (customerIds.Count == 0)
            return new Dictionary<string, CustomerSpendingDto>(StringComparer.Ordinal);

        var distinct = customerIds.Distinct(StringComparer.Ordinal).ToArray();
        var txs = await db.PaymentTransactions.AsNoTracking()
            .Where(t => distinct.Contains(t.CustomerId) && (t.TransactionType == "Capture" || t.TransactionType == "Refund"))
            .Select(t => new { t.CustomerId, t.TransactionType, t.Amount, t.ProviderOccurredAtUtc })
            .ToListAsync(cancellationToken);

        return txs
            .GroupBy(t => t.CustomerId, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var gross = g.Where(x => x.TransactionType == "Capture").Sum(x => x.Amount);
                    var refunds = g.Where(x => x.TransactionType == "Refund").Sum(x => x.Amount);
                    var captureCount = g.Count(x => x.TransactionType == "Capture");
                    var lastAt = g.Max(x => x.ProviderOccurredAtUtc);
                    return new CustomerSpendingDto(
                        g.Key, gross, refunds, gross - refunds, captureCount, DateTime.SpecifyKind(lastAt, DateTimeKind.Utc));
                },
                StringComparer.Ordinal);
    }

    public async Task<PaymentExceptionsSummaryDto> GetPaymentExceptionsAsync(int limit = 50, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var cap = Math.Clamp(limit, 1, 200);

        var badRefunds = await db.RefundOperations.AsNoTracking()
            .Where(r => r.Status == "Ambiguous" || r.Status == "Failed")
            .OrderByDescending(r => r.UpdatedAtUtc)
            .Take(cap)
            .ToListAsync(cancellationToken);

        var anomalousCaptures = await db.PaymentTransactions.AsNoTracking()
            .Where(t => t.TransactionType == "LateCapture" || t.TransactionType == "DuplicateCapture")
            .OrderByDescending(t => t.RecordedAtUtc)
            .Take(cap)
            .ToListAsync(cancellationToken);

        var unmatchedWebhooks = await db.ProcessedWebhookEvents.AsNoTracking()
            .Where(e => e.Outcome == "Unmatched")
            .OrderByDescending(e => e.ProcessedAt)
            .Take(cap)
            .ToListAsync(cancellationToken);

        var checkpoint = await db.ReconciliationCheckpoints.AsNoTracking()
            .OrderByDescending(c => c.LastReconciledAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        var items = new List<PaymentExceptionItemDto>();
        foreach (var r in badRefunds)
        {
            items.Add(new PaymentExceptionItemDto(
                r.Status == "Ambiguous" ? "AmbiguousRefund" : "FailedRefund",
                r.OrderId, r.PaymentId, r.IdempotencyKey, r.Amount, r.Currency,
                $"Refund operation {r.Status}: {r.ErrorMessage ?? r.Reason}",
                DateTime.SpecifyKind(r.UpdatedAtUtc, DateTimeKind.Utc)));
        }
        foreach (var c in anomalousCaptures)
        {
            items.Add(new PaymentExceptionItemDto(
                c.TransactionType, c.OrderId, c.PaymentId, c.ProviderTransactionId, c.Amount, c.Currency,
                c.Reason ?? $"{c.TransactionType} recorded for payment {c.PaymentId:D}.",
                DateTime.SpecifyKind(c.RecordedAtUtc, DateTimeKind.Utc)));
        }
        foreach (var w in unmatchedWebhooks)
        {
            items.Add(new PaymentExceptionItemDto(
                "UnmatchedWebhook", w.OrderId, w.PaymentId, w.ProviderEventId, null, null,
                $"Unmatched Stripe webhook '{w.EventType}' ({w.ProviderEventId}).",
                DateTime.SpecifyKind(w.ProcessedAt, DateTimeKind.Utc)));
        }

        var ordered = items.OrderByDescending(i => i.OccurredAtUtc).Take(cap).ToArray();
        var ambiguousCount = badRefunds.Count(r => r.Status == "Ambiguous");
        var failedCount = badRefunds.Count(r => r.Status == "Failed");
        var status = (ambiguousCount + failedCount + anomalousCaptures.Count) > 0
            ? "AttentionRequired"
            : (checkpoint?.Status ?? "Healthy");

        return new PaymentExceptionsSummaryDto(
            now,
            ambiguousCount + failedCount + anomalousCaptures.Count + unmatchedWebhooks.Count,
            ambiguousCount,
            failedCount,
            anomalousCaptures.Count,
            unmatchedWebhooks.Count,
            checkpoint is not null ? DateTime.SpecifyKind(checkpoint.LastReconciledAtUtc, DateTimeKind.Utc) : null,
            status,
            ordered);
    }

    public async Task RecordReconciliationCheckpointAsync(string provider, string status, string? notes, CancellationToken cancellationToken = default)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var existing = await db.ReconciliationCheckpoints.SingleOrDefaultAsync(c => c.Provider == provider, cancellationToken);
        if (existing is null)
        {
            db.ReconciliationCheckpoints.Add(new ReconciliationCheckpoint
            {
                Id = Guid.CreateVersion7(),
                Provider = provider,
                LastReconciledAtUtc = utcNow,
                Status = status,
                Notes = notes
            });
        }
        else
        {
            existing.LastReconciledAtUtc = utcNow;
            existing.Status = status;
            existing.Notes = notes;
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    private static RefundOperationState MapState(RefundOperation r) => new(
        r.Id, r.PaymentId, r.OrderId, r.IdempotencyKey, r.Amount, r.Currency, r.Reason,
        r.Status, r.ProviderRefundId, r.ErrorCode, r.ErrorMessage, r.ActorId,
        DateTime.SpecifyKind(r.CreatedAtUtc, DateTimeKind.Utc), DateTime.SpecifyKind(r.UpdatedAtUtc, DateTimeKind.Utc));

    private static PaymentTransactionDto MapTx(PaymentTransaction t) => new(
        t.Id, t.PaymentId, t.OrderId, t.CustomerId, t.TransactionType, t.IsPrimaryPayment, t.Provider,
        t.ProviderTransactionId, t.Amount, t.Currency, t.IsPartialRefund, t.IsExternallyInitiated, t.IsLiveMode,
        t.Reason, DateTime.SpecifyKind(t.ProviderOccurredAtUtc, DateTimeKind.Utc), DateTime.SpecifyKind(t.RecordedAtUtc, DateTimeKind.Utc));

    private static RefundOperationDto MapRefundOp(RefundOperation r) => new(
        r.Id, r.PaymentId, r.OrderId, r.IdempotencyKey, r.Amount, r.Currency, r.Reason, r.Status,
        r.ProviderRefundId, r.ErrorCode, r.ErrorMessage, r.ActorId, r.TraceId,
        DateTime.SpecifyKind(r.CreatedAtUtc, DateTimeKind.Utc), DateTime.SpecifyKind(r.UpdatedAtUtc, DateTimeKind.Utc));
}
