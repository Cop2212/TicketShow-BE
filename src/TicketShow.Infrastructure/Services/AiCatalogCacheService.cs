using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Domain.Enums;

namespace TicketShow.Infrastructure.Services;

/// <summary>
/// Singleton cache cho danh sách Top 18 sự kiện Published phục vụ Trợ lý AI (TTL 60s + khóa chống stampede).
/// Giúp hàng nghìn lượt hỏi AI đồng thời không làm cạn Connection Pool PostgreSQL.
/// </summary>
public sealed class AiCatalogCacheService : IAiCatalogCacheService
{
    private const string CacheKey = "ai:published_catalog:v1";
    private const int MaxCatalogEvents = 18;
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(60);

    private readonly IMemoryCache _memoryCache;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    public AiCatalogCacheService(IMemoryCache memoryCache, IServiceScopeFactory scopeFactory)
    {
        _memoryCache = memoryCache;
        _scopeFactory = scopeFactory;
    }

    public async Task<IReadOnlyList<AiCatalogEventInfo>> GetPublishedCatalogAsync(CancellationToken cancellationToken = default)
    {
        if (_memoryCache.TryGetValue(CacheKey, out IReadOnlyList<AiCatalogEventInfo>? cached) && cached != null)
        {
            return cached;
        }

        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            if (_memoryCache.TryGetValue(CacheKey, out cached) && cached != null)
            {
                return cached;
            }

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var nowUtc = DateTime.UtcNow;

            var events = await db.Events
                .AsNoTracking()
                .Where(e => e.Status == EventStatus.Published)
                .OrderByDescending(e => e.EndTime >= nowUtc)
                .ThenBy(e => e.StartTime)
                .Take(MaxCatalogEvents)
                .Select(e => new AiCatalogEventInfo(
                    e.Id,
                    e.Title,
                    e.Slug,
                    e.VenueName,
                    e.VenueAddress ?? string.Empty,
                    e.StartTime,
                    e.EndTime,
                    e.TicketTiers.Any() ? e.TicketTiers.Min(t => t.Price) : 0m,
                    e.TicketTiers.Any() ? e.TicketTiers.Max(t => t.Price) : 0m,
                    e.TicketTiers.Sum(t => t.TotalQuantity - t.SoldQuantity - t.HoldQuantity > 0
                        ? t.TotalQuantity - t.SoldQuantity - t.HoldQuantity
                        : 0),
                    e.BannerUrl,
                    e.TicketingMode,
                    e.TicketTiers
                        .OrderBy(t => t.Price)
                        .Select(t => new AiCatalogTierInfo(
                            t.Name,
                            t.Price,
                            t.TotalQuantity - t.SoldQuantity - t.HoldQuantity > 0
                                ? t.TotalQuantity - t.SoldQuantity - t.HoldQuantity
                                : 0,
                            t.IsStanding))
                        .ToList()))
                .ToListAsync(cancellationToken);

            _memoryCache.Set(CacheKey, (IReadOnlyList<AiCatalogEventInfo>)events, CacheDuration);
            return events;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public void Invalidate()
    {
        _memoryCache.Remove(CacheKey);
    }
}
