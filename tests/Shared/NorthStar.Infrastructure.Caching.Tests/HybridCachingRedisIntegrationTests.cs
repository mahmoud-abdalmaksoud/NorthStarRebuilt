using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using NorthStar.Application.Common;
using NorthStar.Application.Common.Caching;
using NorthStar.Infrastructure.Caching.Diagnostics;
using NorthStar.Infrastructure.Caching.HealthChecks;
using StackExchange.Redis;
using Xunit;
using Xunit.Abstractions;

namespace NorthStar.Infrastructure.Caching.Tests;

[Collection(RedisContainerCollection.Name)]
public sealed class HybridCachingRedisIntegrationTests(RedisTestContainerFixture redis, ITestOutputHelper output)
{
    private sealed record TestPayload(Guid Id, string Name, int Version);

    [Fact]
    public async Task Cold_cache_hits_origin_then_L1_then_cross_instance_L2_and_repopulates_L1()
    {
        var ns = $"test:{Guid.NewGuid():N}:";
        var key = $"catalog:product:v1:{Guid.NewGuid():D}";
        var id = Guid.NewGuid();
        var originCallsInstance1 = 0;
        var originCallsInstance2 = 0;

        var logs1 = new CapturingLoggerProvider();
        var logs2 = new CapturingLoggerProvider();

        await using var instance1 = redis.BuildCacheServiceProvider(ns, logs1);
        await using var instance2 = redis.BuildCacheServiceProvider(ns, logs2);

        var cache1 = instance1.GetRequiredService<IApplicationCache>();
        var cache2 = instance2.GetRequiredService<IApplicationCache>();
        var metrics1 = instance1.GetRequiredService<CacheMetrics>();
        var metrics2 = instance2.GetRequiredService<CacheMetrics>();

        var context = new CacheExecutionContext("Catalog", "GetProduct", "Catalog.ProductDetails", key, [$"catalog:product:{id:D}"]);

        // 1. Cold cache on Instance 1 -> origin executes, populates L1 and L2 Redis.
        var first = await cache1.GetOrCreateResultAsync(context, _ =>
        {
            Interlocked.Increment(ref originCallsInstance1);
            return Task.FromResult(Result<TestPayload>.Success(new TestPayload(id, "Alpine Parka", 1)));
        }, CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.Equal("Alpine Parka", first.Value.Name);
        Assert.Equal(1, originCallsInstance1);

        Assert.Contains(logs1.Entries, e =>
            e.GetString("CacheOutcome") == CacheOutcomes.CacheMiss &&
            e.GetString("CacheKey") == key);
        Assert.Contains(logs1.Entries, e =>
            e.GetString("CacheOutcome") == CacheOutcomes.DatabaseFetch &&
            e.GetString("CacheSource") == CacheSources.SqlServer &&
            e.GetString("CacheKey") == key);

        // 2. Repeated request on Instance 1 -> L1 memory hit (0 additional origin calls).
        logs1.Clear();
        var second = await cache1.GetOrCreateResultAsync(context, _ =>
        {
            Interlocked.Increment(ref originCallsInstance1);
            return Task.FromResult(Result<TestPayload>.Success(new TestPayload(id, "ShouldNotRun", 99)));
        }, CancellationToken.None);

        Assert.True(second.IsSuccess);
        Assert.Equal("Alpine Parka", second.Value.Name);
        Assert.Equal(1, originCallsInstance1);

        Assert.Contains(logs1.Entries, e =>
            e.GetString("CacheOutcome") == CacheOutcomes.L1Hit &&
            e.GetString("CacheSource") == CacheSources.L1Memory &&
            e.GetString("CacheLevel") == CacheLevels.L1 &&
            e.GetString("CacheKey") == key);
        Assert.DoesNotContain(logs1.Entries, e => e.GetString("CacheOutcome") == CacheOutcomes.L2Hit);

        var snap1 = metrics1.GetSnapshot();
        Assert.Equal(2, snap1.TotalRequests);
        Assert.Equal(1, snap1.Misses);
        Assert.Equal(1, snap1.OriginExecutions);
        Assert.Equal(1, snap1.L1Hits);
        Assert.Equal(0, snap1.L2Hits);

        // 3. Separate application Instance 2 (empty L1, same Redis L2) -> L2 Redis hit (0 origin calls).
        var fromInstance2 = await cache2.GetOrCreateResultAsync(context, _ =>
        {
            Interlocked.Increment(ref originCallsInstance2);
            return Task.FromResult(Result<TestPayload>.Success(new TestPayload(id, "ShouldNotRunOnInstance2", 99)));
        }, CancellationToken.None);

        Assert.True(fromInstance2.IsSuccess);
        Assert.Equal("Alpine Parka", fromInstance2.Value.Name);
        Assert.Equal(0, originCallsInstance2);

        Assert.Contains(logs2.Entries, e =>
            e.GetString("CacheOutcome") == CacheOutcomes.L2Hit &&
            e.GetString("CacheSource") == CacheSources.L2Redis &&
            e.GetString("CacheLevel") == CacheLevels.L2 &&
            e.GetString("CacheKey") == key);

        var snap2AfterL2 = metrics2.GetSnapshot();
        Assert.Equal(1, snap2AfterL2.TotalRequests);
        Assert.Equal(0, snap2AfterL2.OriginExecutions);
        Assert.Equal(1, snap2AfterL2.L2Hits);
        Assert.Equal(0, snap2AfterL2.L1Hits);

        // 4. Subsequent request on Instance 2 -> L2 hit repopulated L1, so now it is an L1_HIT!
        logs2.Clear();
        var secondOnInstance2 = await cache2.GetOrCreateResultAsync(context, _ =>
        {
            Interlocked.Increment(ref originCallsInstance2);
            return Task.FromResult(Result<TestPayload>.Success(new TestPayload(id, "ShouldNotRunOnInstance2", 99)));
        }, CancellationToken.None);

        Assert.True(secondOnInstance2.IsSuccess);
        Assert.Equal("Alpine Parka", secondOnInstance2.Value.Name);
        Assert.Equal(0, originCallsInstance2);

        Assert.Contains(logs2.Entries, e =>
            e.GetString("CacheOutcome") == CacheOutcomes.L1Hit &&
            e.GetString("CacheSource") == CacheSources.L1Memory &&
            e.GetString("CacheLevel") == CacheLevels.L1 &&
            e.GetString("CacheKey") == key);

        var snap2AfterL1 = metrics2.GetSnapshot();
        Assert.Equal(2, snap2AfterL1.TotalRequests);
        Assert.Equal(1, snap2AfterL1.L2Hits);
        Assert.Equal(1, snap2AfterL1.L1Hits);
        Assert.Equal(0, snap2AfterL1.OriginExecutions);
        // Verify EventSource directly confirmed L2 DistributedCacheHit on Instance 2!
        Assert.True(snap2AfterL1.EventSourceDistributedHits >= 1);
        Assert.True(snap2AfterL1.EventSourceLocalHits >= 1);

        foreach (var entry in logs2.Entries)
        {
            output.WriteLine($"[{entry.Level}] {entry.Message}");
        }
    }

    [Fact]
    public async Task Expired_L1_and_L2_retrieve_fresh_data_from_origin()
    {
        var ns = $"test:{Guid.NewGuid():N}:";
        var key = $"catalog:product:v1:{Guid.NewGuid():D}";
        var id = Guid.NewGuid();
        var originCalls = 0;

        var logs = new CapturingLoggerProvider();
        await using var provider = redis.BuildCacheServiceProvider(ns, logs, overrides: new()
        {
            ["Caching:Policies:ShortLived:LocalExpiration"] = "00:00:00.200",
            ["Caching:Policies:ShortLived:DistributedExpiration"] = "00:00:01.000"
        });

        var cache = provider.GetRequiredService<IApplicationCache>();
        var context = new CacheExecutionContext("Catalog", "GetProduct", "ShortLived", key, []);

        // Cold miss -> v1
        var v1 = await cache.GetOrCreateResultAsync(context, _ =>
        {
            var n = Interlocked.Increment(ref originCalls);
            return Task.FromResult(Result<TestPayload>.Success(new TestPayload(id, $"Version-{n}", n)));
        }, CancellationToken.None);
        Assert.Equal("Version-1", v1.Value.Name);

        // Wait past L1 (200ms) but before L2 (1000ms) -> should hit L2 Redis!
        await Task.Delay(TimeSpan.FromMilliseconds(350));
        logs.Clear();
        var afterL1Expiry = await cache.GetOrCreateResultAsync(context, _ =>
        {
            var n = Interlocked.Increment(ref originCalls);
            return Task.FromResult(Result<TestPayload>.Success(new TestPayload(id, $"Version-{n}", n)));
        }, CancellationToken.None);
        Assert.Equal("Version-1", afterL1Expiry.Value.Name);
        Assert.Equal(1, originCalls);
        Assert.Contains(logs.Entries, e => e.GetString("CacheOutcome") == CacheOutcomes.L2Hit);

        // Wait past L2 (1000ms from original set) + L1 (200ms) -> both L1 & L2 expired -> origin runs again!
        await Task.Delay(TimeSpan.FromMilliseconds(1200));
        logs.Clear();
        var v2 = await cache.GetOrCreateResultAsync(context, _ =>
        {
            var n = Interlocked.Increment(ref originCalls);
            return Task.FromResult(Result<TestPayload>.Success(new TestPayload(id, $"Version-{n}", n)));
        }, CancellationToken.None);
        Assert.Equal("Version-2", v2.Value.Name);
        Assert.Equal(2, originCalls);
        Assert.Contains(logs.Entries, e => e.GetString("CacheOutcome") == CacheOutcomes.CacheMiss);
        Assert.Contains(logs.Entries, e => e.GetString("CacheOutcome") == CacheOutcomes.DatabaseFetch);
    }

    [Fact]
    public async Task Corrupted_redis_entry_rejected_by_HybridCache_is_not_logged_as_L2_hit()
    {
        var ns = $"test:{Guid.NewGuid():N}:";
        var key = $"catalog:product:v1:{Guid.NewGuid():D}";
        var id = Guid.NewGuid();
        var originCalls = 0;

        // Write invalid/corrupt payload directly into Redis under the exact HybridCache key.
        await using (var mux = await ConnectionMultiplexer.ConnectAsync(redis.ConnectionString))
        {
            var db = mux.GetDatabase();
            await db.HashSetAsync($"{ns}{key}", [new HashEntry("data", "not-a-valid-hybridcache-envelope")]);
        }

        var logs = new CapturingLoggerProvider();
        await using var provider = redis.BuildCacheServiceProvider(ns, logs);
        var cache = provider.GetRequiredService<IApplicationCache>();

        var context = new CacheExecutionContext("Catalog", "GetProduct", "Catalog.ProductDetails", key, []);
        var result = await cache.GetOrCreateResultAsync(context, _ =>
        {
            Interlocked.Increment(ref originCalls);
            return Task.FromResult(Result<TestPayload>.Success(new TestPayload(id, "RecoveredFromOrigin", 1)));
        }, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("RecoveredFromOrigin", result.Value.Name);
        Assert.Equal(1, originCalls);

        // Must NOT be falsely reported as L2_HIT even though Redis returned bytes!
        Assert.DoesNotContain(logs.Entries, e => e.GetString("CacheOutcome") == CacheOutcomes.L2Hit);
        Assert.Contains(logs.Entries, e => e.GetString("CacheOutcome") == CacheOutcomes.CacheMiss);
        Assert.Contains(logs.Entries, e => e.GetString("CacheOutcome") == CacheOutcomes.DatabaseFetch);
    }

    [Fact]
    public async Task Concurrent_requests_benefit_from_stampede_protection_and_log_accurate_outcomes()
    {
        var ns = $"test:{Guid.NewGuid():N}:";
        var key = $"catalog:product:v1:{Guid.NewGuid():D}";
        var id = Guid.NewGuid();
        var originCalls = 0;

        var factoryEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFactory = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var logs = new CapturingLoggerProvider();
        await using var provider = redis.BuildCacheServiceProvider(ns, logs);
        var cache = provider.GetRequiredService<IApplicationCache>();
        var metrics = provider.GetRequiredService<CacheMetrics>();

        var context = new CacheExecutionContext("Catalog", "GetProduct", "Catalog.ProductDetails", key, []);
        const int concurrency = 12;

        // Start leader task first and wait until it enters the origin factory deterministically.
        var leaderTask = cache.GetOrCreateResultAsync(context, async ct =>
        {
            Interlocked.Increment(ref originCalls);
            factoryEntered.TrySetResult();
            await releaseFactory.Task.WaitAsync(ct);
            return Result<TestPayload>.Success(new TestPayload(id, "CoalescedProduct", 1));
        }, CancellationToken.None);

        await factoryEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Launch concurrent waiters while the leader is in-flight.
        var waiterTasks = Enumerable.Range(0, concurrency - 1)
            .Select(_ => cache.GetOrCreateResultAsync(context, async ct =>
            {
                Interlocked.Increment(ref originCalls);
                await releaseFactory.Task.WaitAsync(ct);
                return Result<TestPayload>.Success(new TestPayload(id, "ShouldNeverExecute", 2));
            }, CancellationToken.None))
            .ToArray();

        // Give waiters a brief moment to join the in-flight stampede state before releasing.
        await Task.Delay(TimeSpan.FromMilliseconds(100));
        releaseFactory.TrySetResult();

        var results = await Task.WhenAll(waiterTasks.Prepend(leaderTask));

        Assert.Equal(1, originCalls);
        Assert.All(results, r =>
        {
            Assert.True(r.IsSuccess);
            Assert.Equal("CoalescedProduct", r.Value.Name);
        });

        var missLogs = logs.Entries.Where(e => e.GetString("CacheOutcome") == CacheOutcomes.CacheMiss).ToArray();
        var dbLogs = logs.Entries.Where(e => e.GetString("CacheOutcome") == CacheOutcomes.DatabaseFetch).ToArray();
        var joinLogs = logs.Entries.Where(e => e.GetString("CacheOutcome") == CacheOutcomes.StampedeJoin).ToArray();

        Assert.Single(missLogs);
        Assert.Single(dbLogs);
        Assert.True(joinLogs.Length >= 1, $"Expected concurrent waiters to log STAMPEDE_JOIN, saw {joinLogs.Length}.");

        var snapshot = metrics.GetSnapshot();
        Assert.Equal(concurrency, snapshot.TotalRequests);
        Assert.Equal(1, snapshot.OriginExecutions);
        Assert.Equal(1, snapshot.Misses);
        Assert.Equal(joinLogs.Length, snapshot.StampedeJoins);
    }

    [Fact]
    public async Task Concurrent_mixed_requests_do_not_cross_contaminate_cache_source_logs()
    {
        var ns = $"test:{Guid.NewGuid():N}:";
        var l1Key = $"catalog:product:v1:{Guid.NewGuid():D}";
        var l2Key = $"catalog:product:v1:{Guid.NewGuid():D}";
        var missKey = $"catalog:product:v1:{Guid.NewGuid():D}";

        var seedLogs = new CapturingLoggerProvider();
        var activeLogs = new CapturingLoggerProvider();

        await using var seeder = redis.BuildCacheServiceProvider(ns, seedLogs);
        await using var active = redis.BuildCacheServiceProvider(ns, activeLogs);

        var seederCache = seeder.GetRequiredService<IApplicationCache>();
        var activeCache = active.GetRequiredService<IApplicationCache>();

        // Pre-populate l2Key only on seeder (so active has it in Redis L2 only, NOT L1).
        await seederCache.GetOrCreateResultAsync(
            new CacheExecutionContext("Catalog", "GetProduct", "Catalog.ProductDetails", l2Key, []),
            _ => Task.FromResult(Result<TestPayload>.Success(new TestPayload(Guid.NewGuid(), "FromL2", 1))),
            CancellationToken.None);

        // Pre-populate l1Key on active (so active has it hot in L1).
        await activeCache.GetOrCreateResultAsync(
            new CacheExecutionContext("Catalog", "GetProduct", "Catalog.ProductDetails", l1Key, []),
            _ => Task.FromResult(Result<TestPayload>.Success(new TestPayload(Guid.NewGuid(), "FromL1", 1))),
            CancellationToken.None);

        activeLogs.Clear();

        var missGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var missOriginCalls = 0;
        var l1OriginCalls = 0;
        var l2OriginCalls = 0;

        // Run L1 hit, L2 hit, and cold DB miss concurrently on the same instance.
        var missTask = activeCache.GetOrCreateResultAsync(
            new CacheExecutionContext("Catalog", "GetProduct", "Catalog.ProductDetails", missKey, []),
            async ct =>
            {
                Interlocked.Increment(ref missOriginCalls);
                await missGate.Task.WaitAsync(ct);
                return Result<TestPayload>.Success(new TestPayload(Guid.NewGuid(), "FromSql", 1));
            },
            CancellationToken.None);

        var l1Tasks = Enumerable.Range(0, 5).Select(_ => activeCache.GetOrCreateResultAsync(
            new CacheExecutionContext("Catalog", "GetProduct", "Catalog.ProductDetails", l1Key, []),
            _ =>
            {
                Interlocked.Increment(ref l1OriginCalls);
                return Task.FromResult(Result<TestPayload>.Success(new TestPayload(Guid.NewGuid(), "Unexpected", 0)));
            },
            CancellationToken.None)).ToArray();

        var l2Task = activeCache.GetOrCreateResultAsync(
            new CacheExecutionContext("Catalog", "GetProduct", "Catalog.ProductDetails", l2Key, []),
            _ =>
            {
                Interlocked.Increment(ref l2OriginCalls);
                return Task.FromResult(Result<TestPayload>.Success(new TestPayload(Guid.NewGuid(), "Unexpected", 0)));
            },
            CancellationToken.None);

        await Task.WhenAll(l1Tasks.Append(l2Task));
        missGate.TrySetResult();
        await missTask;

        Assert.Equal(0, l1OriginCalls);
        Assert.Equal(0, l2OriginCalls);
        Assert.Equal(1, missOriginCalls);

        // Verify per-key attribution has ZERO cross-contamination.
        var l1Outcomes = activeLogs.Entries
            .Where(e => e.GetString("CacheKey") == l1Key && e.GetString("CacheOutcome") is not null)
            .Select(e => e.GetString("CacheOutcome"))
            .ToArray();
        Assert.Equal(5, l1Outcomes.Length);
        Assert.All(l1Outcomes, o => Assert.Equal(CacheOutcomes.L1Hit, o));

        var l2Outcomes = activeLogs.Entries
            .Where(e => e.GetString("CacheKey") == l2Key && e.GetString("CacheOutcome") is not null)
            .Select(e => e.GetString("CacheOutcome"))
            .ToArray();
        Assert.Single(l2Outcomes);
        Assert.Equal(CacheOutcomes.L2Hit, l2Outcomes[0]);

        var missOutcomes = activeLogs.Entries
            .Where(e => e.GetString("CacheKey") == missKey && e.GetString("CacheOutcome") is not null)
            .Select(e => e.GetString("CacheOutcome"))
            .ToArray();
        Assert.Contains(CacheOutcomes.CacheMiss, missOutcomes);
        Assert.Contains(CacheOutcomes.DatabaseFetch, missOutcomes);
        Assert.DoesNotContain(CacheOutcomes.L1Hit, missOutcomes);
        Assert.DoesNotContain(CacheOutcomes.L2Hit, missOutcomes);
    }

    [Fact]
    public async Task Redis_unavailability_falls_back_to_origin_once_logs_warning_and_reports_degraded_health()
    {
        var ns = $"test:{Guid.NewGuid():N}:";
        var key = $"catalog:product:v1:{Guid.NewGuid():D}";
        var id = Guid.NewGuid();
        var originCalls = 0;

        var logs = new CapturingLoggerProvider();
        // Point to an unreachable loopback port with short timeouts so the test is fast and deterministic.
        await using var provider = redis.BuildCacheServiceProvider(ns, logs, overrides: new()
        {
            ["ConnectionStrings:Redis"] = "127.0.0.1:1,password=super-secret-redis-pass",
            ["Caching:Redis:ConnectTimeoutMilliseconds"] = "300",
            ["Caching:Redis:SyncTimeoutMilliseconds"] = "300",
            ["Caching:Redis:AsyncTimeoutMilliseconds"] = "300",
            ["Caching:Redis:ConnectRetry"] = "0",
            ["Caching:Redis:AbortOnConnectFail"] = "false",
            ["Caching:Redis:HealthCheckTimeoutMilliseconds"] = "400"
        });

        var cache = provider.GetRequiredService<IApplicationCache>();
        var availability = provider.GetRequiredService<IRedisAvailabilityTracker>();
        var healthChecks = provider.GetRequiredService<HealthCheckService>();

        var context = new CacheExecutionContext("Catalog", "GetProduct", "Catalog.ProductDetails", key, []);

        // 1. Read still succeeds via origin fallback and MUST execute origin EXACTLY ONCE (never twice).
        var result = await cache.GetOrCreateResultAsync(context, _ =>
        {
            Interlocked.Increment(ref originCalls);
            return Task.FromResult(Result<TestPayload>.Success(new TestPayload(id, "FallbackProduct", 1)));
        }, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("FallbackProduct", result.Value.Name);
        Assert.Equal(1, originCalls);

        // 2. Warning logged for Redis unavailability, availability marked unavailable.
        Assert.False(availability.IsAvailable);
        Assert.Contains(logs.Entries, e =>
            e.Level == LogLevel.Warning &&
            e.GetString("CacheOutcome") == CacheOutcomes.CacheError);

        // 3. Redis health check reports Degraded (NOT Unhealthy) and never leaks password or host IP.
        var report = await healthChecks.CheckHealthAsync(r => r.Name == DependencyInjection.RedisHealthCheckName);
        var redisEntry = report.Entries[DependencyInjection.RedisHealthCheckName];
        Assert.Equal(HealthStatus.Degraded, redisEntry.Status);
        Assert.Equal(RedisHealthCheck.DegradedDescription, redisEntry.Description);
        Assert.DoesNotContain("super-secret-redis-pass", redisEntry.Description ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("127.0.0.1", redisEntry.Description ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        // 4. Subsequent read hits L1 memory even while Redis remains down!
        var l1Result = await cache.GetOrCreateResultAsync(context, _ =>
        {
            Interlocked.Increment(ref originCalls);
            return Task.FromResult(Result<TestPayload>.Success(new TestPayload(id, "ShouldNotRun", 2)));
        }, CancellationToken.None);
        Assert.True(l1Result.IsSuccess);
        Assert.Equal("FallbackProduct", l1Result.Value.Name);
        Assert.Equal(1, originCalls);

        // 5. Post-commit invalidation does not throw when Redis is down.
        await cache.RemoveAsync(key, "Catalog", "ProductUpdated", CancellationToken.None);
    }

    [Fact]
    public async Task Cancellation_propagates_cleanly_without_logging_cache_error()
    {
        var ns = $"test:{Guid.NewGuid():N}:";
        var key = $"catalog:product:v1:{Guid.NewGuid():D}";

        var logs = new CapturingLoggerProvider();
        await using var provider = redis.BuildCacheServiceProvider(ns, logs);
        var cache = provider.GetRequiredService<IApplicationCache>();

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var context = new CacheExecutionContext("Catalog", "GetProduct", "Catalog.ProductDetails", key, []);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cache.GetOrCreateResultAsync(context, ct =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(Result<TestPayload>.Success(new TestPayload(Guid.NewGuid(), "Never", 1)));
            }, cts.Token));

        Assert.DoesNotContain(logs.Entries, e => e.GetString("CacheOutcome") == CacheOutcomes.CacheError);
    }

    [Fact]
    public async Task Global_disable_and_query_bypass_skip_cache_and_log_CACHE_BYPASS()
    {
        var ns = $"test:{Guid.NewGuid():N}:";
        var key = $"catalog:product:v1:{Guid.NewGuid():D}";
        var originCalls = 0;

        var logs = new CapturingLoggerProvider();
        await using var provider = redis.BuildCacheServiceProvider(ns, logs, overrides: new()
        {
            ["Caching:Enabled"] = "false"
        });

        var cache = provider.GetRequiredService<IApplicationCache>();
        var context = new CacheExecutionContext("Catalog", "GetProduct", "Catalog.ProductDetails", key, []);

        for (var i = 0; i < 2; i++)
        {
            await cache.GetOrCreateResultAsync(context, _ =>
            {
                var n = Interlocked.Increment(ref originCalls);
                return Task.FromResult(Result<TestPayload>.Success(new TestPayload(Guid.NewGuid(), $"Call-{n}", n)));
            }, CancellationToken.None);
        }

        Assert.Equal(2, originCalls);
        Assert.Equal(2, logs.Entries.Count(e => e.GetString("CacheOutcome") == CacheOutcomes.CacheBypass));
    }

    [Fact]
    public async Task Redis_health_check_reports_healthy_when_redis_container_is_reachable()
    {
        var ns = $"test:{Guid.NewGuid():N}:";
        var logs = new CapturingLoggerProvider();
        await using var provider = redis.BuildCacheServiceProvider(ns, logs);

        var healthChecks = provider.GetRequiredService<HealthCheckService>();
        var report = await healthChecks.CheckHealthAsync(r => r.Name == DependencyInjection.RedisHealthCheckName);

        Assert.Equal(HealthStatus.Healthy, report.Status);
        var entry = report.Entries[DependencyInjection.RedisHealthCheckName];
        Assert.Equal(HealthStatus.Healthy, entry.Status);
        Assert.Equal(RedisHealthCheck.HealthyDescription, entry.Description);
    }
}
