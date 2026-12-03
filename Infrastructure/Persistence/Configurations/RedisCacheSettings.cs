namespace BookingSaas_backend.Infrastructure.Configuration;

public sealed class RedisCacheSettings
{
    public const string SectionName = "RedisCache";

    public bool Enabled { get; set; }
    public string KeyPrefix { get; set; } = "bookingsaas";
}
