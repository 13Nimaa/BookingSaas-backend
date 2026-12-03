using System.Text.Json;
using Application.Interfaces;
using BookingSaas_backend.Infrastructure.Configuration;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Infrastructure.Services;

public sealed class RedisBusinessReadCache : IBusinessReadCache, IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan GenerationLifetime = TimeSpan.FromDays(1);
    private readonly Lazy<Task<ConnectionMultiplexer>>? _connection;
    private readonly string _prefix;
    private readonly ILogger<RedisBusinessReadCache> _logger;

    public RedisBusinessReadCache(
        IOptions<RedisCacheSettings> options,
        IConfiguration configuration,
        IHostEnvironment environment,
        ILogger<RedisBusinessReadCache> logger)
    {
        _logger = logger;
        _prefix = $"{options.Value.KeyPrefix}:{environment.EnvironmentName}:v1:";
        if (!options.Value.Enabled)
            return;

        var connectionString = configuration.GetConnectionString("Redis");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException(
                "Redis caching is enabled but ConnectionStrings:Redis is missing.");

        var redisOptions = ConfigurationOptions.Parse(connectionString);
        redisOptions.AbortOnConnectFail = false;
        redisOptions.ConnectRetry = 0;
        redisOptions.ConnectTimeout = 500;
        redisOptions.AsyncTimeout = 500;
        redisOptions.SyncTimeout = 500;
        // Do not queue cache commands for later replay during an outage.
        redisOptions.BacklogPolicy = BacklogPolicy.FailFast;
        _connection = new(() => ConnectionMultiplexer.ConnectAsync(redisOptions));
    }

    public async Task<BusinessCacheLookup<T>> ReadAsync<T>(
        int businessId, string variant, CancellationToken cancellationToken = default) where T : class
    {
        try
        {
            var db = await GetDatabaseAsync(cancellationToken);
            if (db is null)
                return new(null, null);

            var generationKey = GenerationKey(businessId);
            var generation = await db.StringGetAsync(generationKey).WaitAsync(cancellationToken);
            if (generation.IsNullOrEmpty)
            {
                // NX prevents a concurrent miss from overwriting a writer's invalidation.
                await db.StringSetAsync(generationKey, Guid.NewGuid().ToString("N"),
                    GenerationLifetime, When.NotExists).WaitAsync(cancellationToken);
                generation = await db.StringGetAsync(generationKey).WaitAsync(cancellationToken);
                if (generation.IsNullOrEmpty)
                    return new(null, null);
            }

            var key = $"{_prefix}business:{businessId}:{generation}:{variant}";
            var json = await db.StringGetAsync(key).WaitAsync(cancellationToken);
            if (json.IsNullOrEmpty)
            {
                _logger.LogDebug("Redis business cache miss for business {BusinessId}", businessId);
                return new(key, null);
            }

            try
            {
                var value = JsonSerializer.Deserialize<T>((string)json!, JsonOptions);
                _logger.LogDebug("Redis business cache {Outcome} for business {BusinessId}",
                    value is null ? "miss" : "hit", businessId);
                return new(key, value);
            }
            catch (JsonException)
            {
                // A corrupt entry is a miss; the next successful read replaces it.
                _logger.LogWarning("Ignoring an invalid Redis business cache entry");
                return new(key, null);
            }
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            LogUnavailable();
            return new(null, null);
        }
    }

    public async Task WriteAsync<T>(
        BusinessCacheLookup<T> lookup, T value, DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default) where T : class
    {
        if (lookup.Key is null)
            return;

        try
        {
            var db = await GetDatabaseAsync(cancellationToken);
            if (db is null || expiresAt <= DateTimeOffset.UtcNow)
                return;

            // Keep the generation captured BEFORE the database query, even if a writer invalidated it.
            // Apply the absolute deadline atomically so network delays cannot extend local-date validity.
            await db.ExecuteAsync("SET", (RedisKey)lookup.Key,
                JsonSerializer.Serialize(value, JsonOptions), "PXAT", expiresAt.ToUnixTimeMilliseconds())
                .WaitAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            LogUnavailable();
        }
    }

    public async Task InvalidateAsync(int businessId)
    {
        try
        {
            var db = await GetDatabaseAsync(CancellationToken.None);
            if (db is not null)
            {
                await db.StringSetAsync(GenerationKey(businessId),
                    Guid.NewGuid().ToString("N"), GenerationLifetime);
                _logger.LogDebug("Invalidated Redis business cache for business {BusinessId}", businessId);
            }
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            // The database commit remains successful; existing entries have bounded lifetimes.
            LogUnavailable();
        }
    }

    private async Task<IDatabase?> GetDatabaseAsync(CancellationToken cancellationToken)
    {
        if (_connection is null)
            return null;

        var connection = await _connection.Value.WaitAsync(cancellationToken);
        return connection.IsConnected ? connection.GetDatabase() : null;
    }

    private string GenerationKey(int businessId) => $"{_prefix}business:{businessId}:generation";

    // Redis exceptions can include endpoint/configuration details; do not log their messages.
    private void LogUnavailable() =>
        _logger.LogWarning("Redis business cache unavailable; using PostgreSQL");

    public async ValueTask DisposeAsync()
    {
        if (_connection?.IsValueCreated != true)
            return;

        try
        {
            var connection = await _connection.Value;
            await connection.DisposeAsync();
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            LogUnavailable();
        }
    }
}
