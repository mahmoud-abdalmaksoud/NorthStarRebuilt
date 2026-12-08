namespace NorthStar.Application.Common.Contracts;

public readonly record struct AuthoritativeStockKey(Guid ProductId, Guid? ProductVariantId);

public sealed record AuthoritativeStockEntry(
    int TotalOnHand,
    int TotalReserved,
    int TotalAvailable,
    int FulfillableAvailable);

public interface IAuthoritativeStockReader
{
    bool IsAuthoritativeEnabled { get; }
    Task<IReadOnlyDictionary<AuthoritativeStockKey, AuthoritativeStockEntry>> GetFulfillableStockAsync(
        IReadOnlyCollection<Guid> productIds,
        CancellationToken cancellationToken = default);
}

public sealed class DisabledAuthoritativeStockReader : IAuthoritativeStockReader
{
    public static readonly DisabledAuthoritativeStockReader Instance = new();
    public bool IsAuthoritativeEnabled => false;

    public Task<IReadOnlyDictionary<AuthoritativeStockKey, AuthoritativeStockEntry>> GetFulfillableStockAsync(
        IReadOnlyCollection<Guid> productIds,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<AuthoritativeStockKey, AuthoritativeStockEntry>>(
            new Dictionary<AuthoritativeStockKey, AuthoritativeStockEntry>());
}
