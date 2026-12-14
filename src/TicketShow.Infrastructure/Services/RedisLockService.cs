using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using TicketShow.Application.Common.Interfaces;

namespace TicketShow.Infrastructure.Services;

public class RedisLockService : ILockService, IDisposable
{
    private const string AtomicReleaseLuaScript =
        "if redis.call('get', KEYS[1]) == ARGV[1] then return redis.call('del', KEYS[1]) else return 0 end";

    private readonly ILogger<RedisLockService> _logger;
    private readonly IConnectionMultiplexer? _redis;
    private readonly ConcurrentDictionary<string, (string Owner, DateTime ExpiresAt)> _memoryLocks = new();
    private bool _disposed;

    public RedisLockService(IConfiguration configuration, ILogger<RedisLockService> logger)
    {
        _logger = logger;
        var redisConn = configuration.GetConnectionString("Redis") ?? "localhost:6379";

        try
        {
            var options = ConfigurationOptions.Parse(redisConn);
            options.AbortOnConnectFail = false;
            options.ConnectTimeout = 1500;
            _redis = ConnectionMultiplexer.Connect(options);
            if (_redis.IsConnected)
            {
                _logger.LogInformation("Connected to Redis successfully for distributed locks.");
            }
            else
            {
                _logger.LogWarning("Redis is not reachable. Falling back to In-Memory Lock mode until connected.");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Failed to connect to Redis ({Message}). Using In-Memory Lock mode.", ex.Message);
        }
    }

    private bool IsRedisAvailable => !_disposed && _redis != null && _redis.IsConnected;

    public async Task<bool> LockSeatAsync(Guid eventId, Guid seatId, string lockOwnerId, TimeSpan? ttl = null)
    {
        var key = $"lock:event:{eventId}:seat:{seatId}";
        var expiry = ttl ?? TimeSpan.FromMinutes(5); // 300 seconds TTL per spec

        if (IsRedisAvailable)
        {
            try
            {
                var db = _redis!.GetDatabase();
                // SETNX with TTL (When.NotExists)
                return await db.StringSetAsync(key, lockOwnerId, expiry, When.NotExists);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Redis error during LockSeatAsync. Falling back to memory.");
            }
        }

        // In-memory fallback
        CleanExpiredMemoryLocks();
        var expiresAt = DateTime.UtcNow.Add(expiry);
        return _memoryLocks.TryAdd(key, (lockOwnerId, expiresAt));
    }

    public async Task<bool> ReleaseSeatLockAsync(Guid eventId, Guid seatId, string lockOwnerId)
    {
        var key = $"lock:event:{eventId}:seat:{seatId}";
        var released = false;

        if (IsRedisAvailable)
        {
            try
            {
                var db = _redis!.GetDatabase();
                var result = (int)await db.ScriptEvaluateAsync(
                    AtomicReleaseLuaScript,
                    new RedisKey[] { key },
                    new RedisValue[] { lockOwnerId });
                released = result == 1;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Redis error during ReleaseSeatLockAsync.");
            }
        }

        if (_memoryLocks.TryGetValue(key, out var lockInfo) && lockInfo.Owner == lockOwnerId)
        {
            var memRemoved = _memoryLocks.TryRemove(new KeyValuePair<string, (string Owner, DateTime ExpiresAt)>(key, lockInfo));
            released = released || memRemoved;
        }

        return released;
    }

    public async Task<bool> IsSeatLockedAsync(Guid eventId, Guid seatId)
    {
        var key = $"lock:event:{eventId}:seat:{seatId}";

        if (IsRedisAvailable)
        {
            try
            {
                var db = _redis!.GetDatabase();
                if (await db.KeyExistsAsync(key))
                    return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Redis error during IsSeatLockedAsync.");
            }
        }

        CleanExpiredMemoryLocks();
        return _memoryLocks.ContainsKey(key);
    }

    public async Task<HashSet<Guid>> GetLockedSeatIdsAsync(Guid eventId, IEnumerable<Guid> seatIds)
    {
        var idList = seatIds.Distinct().ToList();
        var lockedIds = new HashSet<Guid>();
        if (idList.Count == 0) return lockedIds;

        if (IsRedisAvailable)
        {
            try
            {
                var db = _redis!.GetDatabase();
                var keys = idList.Select(id => (RedisKey)$"lock:event:{eventId}:seat:{id}").ToArray();
                var values = await db.StringGetAsync(keys);
                for (int i = 0; i < idList.Count && i < values.Length; i++)
                {
                    if (!values[i].IsNullOrEmpty)
                    {
                        lockedIds.Add(idList[i]);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Redis error during GetLockedSeatIdsAsync.");
            }
        }

        // Single O(N) pass over requested keys on in-memory fallback
        var now = DateTime.UtcNow;
        foreach (var id in idList)
        {
            if (lockedIds.Contains(id)) continue;
            var key = $"lock:event:{eventId}:seat:{id}";
            if (_memoryLocks.TryGetValue(key, out var lockInfo))
            {
                if (lockInfo.ExpiresAt > now)
                {
                    lockedIds.Add(id);
                }
                else
                {
                    _memoryLocks.TryRemove(new KeyValuePair<string, (string Owner, DateTime ExpiresAt)>(key, lockInfo));
                }
            }
        }

        return lockedIds;
    }

    private void CleanExpiredMemoryLocks()
    {
        var now = DateTime.UtcNow;
        foreach (var kvp in _memoryLocks)
        {
            if (kvp.Value.ExpiresAt <= now)
            {
                _memoryLocks.TryRemove(kvp);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _redis?.Dispose();
    }
}
