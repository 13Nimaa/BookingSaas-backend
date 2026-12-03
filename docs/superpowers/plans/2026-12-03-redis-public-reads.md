# Redis Public Reads Implementation Plan

> **For agentic workers:** Use superpowers:executing-plans to implement this plan task-by-task. Track completed steps below.

**Goal:** Cache public service lists and business details without changing HTTP contracts or booking correctness.

**Architecture:** Cache-aside DTO reads through an application port and a singleton Redis adapter. Per-business random generation tokens invalidate every variant after committed writes; absolute expirations bound staleness. Capture the generation before database reads. Redis is optional and failures bypass the cache.

**Tech Stack:** .NET 10, EF Core/PostgreSQL, StackExchange.Redis.

**Spec:** The Redis proposal approved in this conversation: first release = service lists (300 seconds) and business details (120 seconds).

## Global Constraints

- Preserve existing routes, DTOs, validation, authorization, and PostgreSQL booking enforcement.
- No schema changes, migration application, or production configuration changes.
- Repository instructions prohibit adding tests unless explicitly requested; run existing verification instead.
- Changes remain reviewable in the user's shared checkout; do not commit, push, or deploy.
- Only Redis-specific failures are swallowed; database failures and request cancellation retain their behavior.

## Review Focus

- A read started before an invalidation must never populate the new generation.
- Null/default date windows must expire at business-local midnight.
- Failed/rolled-back writes must not invalidate; committed media changes invalidate before cleanup.
- Employee name/avatar changes invalidate their business even through Identity APIs.
- Redis disabled or unavailable preserves database-backed behavior.

### Task 1: Redis adapter and configuration

Files: `Application/Interfaces/IBusinessReadCache.cs`, `Infrastructure/Services/RedisBusinessReadCache.cs`, `Infrastructure/Persistence/Configurations/RedisCacheSettings.cs`, project file, `Program.cs`, `appsettings.json`.

- [x] Add cache lookup/read/write/invalidate contract and optional Redis implementation with bounded operation timeouts, shared connection, JSON serialization, random generation tokens, and absolute expiry.
- [x] Wire disabled-by-default configuration with environment-specific key prefixes; credentials supplied externally.
- [x] Build and inspect failures without exposing configuration secrets.

### Task 2: Public reads and mutation invalidation

Files: Business, Service, Employee, EmployeeServices, WorkingHour, Profile controllers.

- [x] Cache service DTO lists and business detail DTOs, reading the generation before any source queries; cap implicit date windows at local midnight.
- [x] Invalidate after every relevant database commit, including employee transactions and Identity profile updates.
- [x] Preserve unsuccessful request behavior and invalidate media mutations before external cleanup.

### Task 3: Verification and documentation

Files: repository context suite and Redis deployment notes.

- [x] Run build and existing focused integration checks where infrastructure permits.
- [x] Review the complete diff for dependency gaps, races, configuration, and HTTP compatibility.
- [x] Document configuration, staleness limits, operational verification, and actual verification results.

## Execution notes

- Baseline `dotnet build --no-restore --verbosity quiet` passes with the existing Microsoft.OpenApi NU1903 warning.
- Docker daemon is unavailable in this environment; Testcontainers integration checks may be blocked.
- Use StackExchange.Redis directly for the small adapter: atomic generation initialization needs Redis primitives beyond IDistributedCache; avoids maintaining two cache access paths.

- Reviewer identified relative-expiry drift around local midnight; fixed with single-command absolute SET PXAT expiration (Redis 6.2+).
- Profile image actions load employee membership with the user query, avoiding a post-commit database query for invalidation.
- Final API and test-project compilation succeeds with existing Microsoft.OpenApi and test-only SSH.NET advisories. git diff --check passes.
- The 31 business checks fail at fixture setup because Docker is unavailable; a focused public-detail check confirms DockerUnavailableException before API execution. Live Redis verification remains outstanding.
