# Redis public-read cache

Optional cache-aside caching for existing public DTO responses. PostgreSQL remains authoritative. No migrations or frontend changes are needed.

| Endpoint | Absolute maximum lifetime |
| --- | --- |
| `GET /api/Business/{id}?hoursFrom=...&hoursTo=...` | 120 seconds |
| `GET /api/business/{businessId}/services` | 300 seconds |

Business discovery, dashboards, availability, authenticated reads, and write responses are not cached in this release.

## Configuration

Disabled by default in `appsettings.json`. Provision Redis on the API's private network and configure the API environment:

```text
RedisCache__Enabled=true
ConnectionStrings__Redis=<StackExchange.Redis connection string from your Redis provider>
```

For local development with an existing Redis server, a connection string can be `localhost:6379`. Use the provider's host, credentials, and TLS settings for deployment; do not commit them. Optional `RedisCache__KeyPrefix` defaults to `bookingsaas`.

Restart the API after changing cache configuration. Keys include the ASP.NET environment name and `v1` DTO schema namespace. Separate deployments that share Redis and an environment name must use distinct prefixes unless they intentionally share the same application database and contracts. Increment the namespace when cached DTO contracts change incompatibly.

Use Redis 6.2 or newer, with a bounded memory limit and an eviction policy such as `allkeys-lru`. Keep API and Redis clocks synchronized. The adapter uses `GET` and `SET` (including NX/expiry and absolute `PXAT` expiry), so the Redis account must permit those operations. No Lua scripts, key scans, or application-managed distributed locks are required.

## Behavior and invalidation

- Cached data contains the existing public DTO fields, not EF entities, JWTs, or private employee phone numbers.
- Business detail variants distinguish explicit/omitted `hoursFrom` and `hoursTo`. Omitted `hoursFrom` derives from the business-local date; its expiry is also capped at the next local midnight. This avoids an extra metadata query on cache hits. Equivalent explicit and implicit date ranges may occupy separate entries.
- Each business has a random generation token. Every relevant committed mutation replaces it; all previously cached variants become unreachable and expire naturally. Generation metadata expires after one day and is initialized atomically with a new random token, so eviction/expiry cannot resurrect an old namespace.
- A lookup captures the generation before querying PostgreSQL. A concurrent older read can only populate its captured generation, never a writer's new generation.
- Business create/register/update/delete, business image/gallery changes, services CRUD, employee add/remove, assignments/overrides, working hours CRUD, and employee name/avatar changes invalidate the business cache. This deliberately invalidates both service lists and details together for simplicity.
- Explicit employee transactions invalidate only after commit. Media updates invalidate after the database commit and before Cloudinary cleanup. Rolled-back writes do not invalidate.
- Only successful reads are stored. Service lists preserve their existing empty-list behavior, including unknown business IDs. Error responses and missing business details are not stored.
- Absolute deadlines are applied atomically in Redis, including if a command arrives after its intended expiry. Expiration starts before source queries, so slow in-flight queries cannot extend the staleness bound.
- One lazy shared Redis connection is reused. Connect/command timeouts are 500 ms, disconnected requests bypass Redis, queued command replay is disabled, and the connection reconnects automatically. Timeouts apply per Redis operation, not per HTTP request.
- Redis errors fall back to PostgreSQL. Failed invalidation never turns a committed write into an HTTP failure; a previously cached entry may remain stale until its original 120/300-second deadline. There is no transactional outbox or strict read-after-write guarantee.
- There is no local cache, prewarming, or stampede lock. Add further mechanisms only if measured concurrent misses justify them.

## Verification and operations

Enable debug logging for `Infrastructure.Services.RedisBusinessReadCache` to see hits, misses, and successful invalidations. Redis error messages/connection strings are not logged.

With a local test database and Redis, request the same endpoint twice and confirm the second request reports a hit and avoids the endpoint's source SQL. Change a service, employee name/avatar, assignment override, gallery image, or working hour and confirm the next request misses and reflects the update. Check that alternate date windows are also invalidated. Stop Redis and confirm reads and successful writes continue against PostgreSQL. Verify omitted-date details across business-local midnight.

Existing PostgreSQL integration tests explicitly disable Redis to preserve database-reset isolation. No new tests were added, following repository instructions.

Implementation verification: API build passed with the existing Microsoft.OpenApi NU1903 advisory. The 31 existing business integration checks failed during shared fixture initialization with `DockerUnavailableException`; no API assertions ran. Live Redis behavior has not been exercised in this environment.
