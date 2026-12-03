namespace Application.Interfaces;

public sealed record BusinessCacheLookup<T>(string? Key, T? Value) where T : class;

public interface IBusinessReadCache
{
    Task<BusinessCacheLookup<T>> ReadAsync<T>(
        int businessId, string variant, CancellationToken cancellationToken = default) where T : class;

    Task WriteAsync<T>(
        BusinessCacheLookup<T> lookup, T value, DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default) where T : class;

    // Called after commit, independently of request cancellation.
    Task InvalidateAsync(int businessId);
}
