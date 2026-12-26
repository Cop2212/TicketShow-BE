using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Domain.Enums;

namespace TicketShow.Infrastructure.BackgroundServices;

/// <summary>
/// Worker chạy ngầm tự động đóng cổng bán vé khi sự kiện chạm mốc SalesEndTime.
/// (Việc giải phóng ghế hết hạn được phụ trách duy nhất bởi SeatHoldExpirationWorker để tránh xung đột.)
/// </summary>
public class EventSalesAutoCloserWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<EventSalesAutoCloserWorker> _logger;
    private readonly IAiCatalogCacheService? _aiCatalogCache;

    public EventSalesAutoCloserWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<EventSalesAutoCloserWorker> logger,
        IAiCatalogCacheService? aiCatalogCache = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _aiCatalogCache = aiCatalogCache;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("EventSalesAutoCloserWorker đã khởi động (Quét mỗi 60s).");

        // Quét lượt đầu sau 5 giây khởi động
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            await AutoCloseExpiredEventSalesAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi xảy ra trong lượt quét ban đầu khi tự động đóng cổng bán vé.");
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await AutoCloseExpiredEventSalesAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Lỗi xảy ra khi tự động đóng cổng bán vé sự kiện.");
            }
        }
    }

    private async Task AutoCloseExpiredEventSalesAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

        var now = DateTime.UtcNow;
        var minSentinelUtc = new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        var eventsToClose = await context.Events
            .Where(e => e.Status == EventStatus.Published &&
                        ((e.SalesEndTime > minSentinelUtc && e.SalesEndTime <= now) ||
                         (e.SalesEndTime <= minSentinelUtc && e.StartTime <= now.AddDays(1))))
            .ToListAsync(cancellationToken);

        if (eventsToClose.Count == 0) return;

        foreach (var ev in eventsToClose)
        {
            ev.Status = EventStatus.Closed;
            _logger.LogInformation("Đã tự động đóng cổng bán vé sự kiện {EventTitle} (Id: {EventId})", ev.Title, ev.Id);
        }

        await context.SaveChangesAsync(cancellationToken);
        _aiCatalogCache?.Invalidate();
    }
}
