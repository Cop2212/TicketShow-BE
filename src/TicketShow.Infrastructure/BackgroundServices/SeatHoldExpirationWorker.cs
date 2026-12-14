using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Domain.Entities;
using TicketShow.Domain.Enums;

namespace TicketShow.Infrastructure.BackgroundServices;

/// <summary>
/// Worker chạy ngầm định kỳ quét các đơn đặt vé hết hạn thanh toán (5 phút),
/// tự động giải phóng ghế ngồi, hoàn trả số lượng vé đứng và gỡ khóa phân tán trên Redis.
/// </summary>
public class SeatHoldExpirationWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<SeatHoldExpirationWorker> _logger;
    private readonly Dictionary<Guid, DateTime> _quarantinedUntilUtc = new();

    public SeatHoldExpirationWorker(IServiceScopeFactory scopeFactory, ILogger<SeatHoldExpirationWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("SeatHoldExpirationWorker đã khởi động thành công (Quét định kỳ mỗi 20s).");

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20));
        while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await SweepExpiredSeatHoldsAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Lỗi xảy ra trong quá trình quét giải phóng ghế hết hạn.");
            }
        }
    }

    private async Task SweepExpiredSeatHoldsAsync(CancellationToken cancellationToken)
    {
        List<Guid> expiredOrderIds;
        using (var queryScope = _scopeFactory.CreateScope())
        {
            var queryContext = queryScope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var now = DateTime.UtcNow;

            var activeQuarantine = _quarantinedUntilUtc
                .Where(kvp => kvp.Value > now)
                .Select(kvp => kvp.Key)
                .ToList();

            foreach (var expiredKey in _quarantinedUntilUtc.Where(kvp => kvp.Value <= now).Select(k => k.Key).ToList())
            {
                _quarantinedUntilUtc.Remove(expiredKey);
            }

            var query = queryContext.Orders
                .AsNoTracking()
                .Where(o => o.PaymentStatus == PaymentStatus.Pending && o.ExpiresAt <= now);

            if (activeQuarantine.Count > 0)
            {
                query = query.Where(o => !activeQuarantine.Contains(o.Id));
            }

            expiredOrderIds = await query
                .OrderBy(o => o.ExpiresAt)
                .Select(o => o.Id)
                .Take(50)
                .ToListAsync(cancellationToken);
        }

        if (expiredOrderIds.Count == 0)
        {
            return;
        }

        _logger.LogInformation("Phát hiện {Count} đơn hàng giữ chỗ đã hết hạn cần giải phóng.", expiredOrderIds.Count);

        foreach (var orderId in expiredOrderIds)
        {
            using var orderScope = _scopeFactory.CreateScope();
            var context = orderScope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var lockService = orderScope.ServiceProvider.GetRequiredService<ILockService>();
            var seatHubService = orderScope.ServiceProvider.GetRequiredService<ISeatHubService>();
            var standingHoldService = orderScope.ServiceProvider.GetRequiredService<IStandingHoldService>();

            Order order;
            List<Seat> lockedSeats;
            List<TicketTier> updatedStandingTiers;

            using (var transaction = await context.BeginTransactionAsync(cancellationToken: cancellationToken))
            {
                try
                {
                    // Atomic CAS: chỉ duy nhất 1 worker/cancel được giải phóng đơn này
                    var transitioned = await context.TryTransitionOrderStatusAsync(
                        orderId, PaymentStatus.Pending, PaymentStatus.Failed, cancellationToken);

                    if (!transitioned)
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                        continue;
                    }

                    order = await context.Orders.FirstAsync(o => o.Id == orderId, cancellationToken);

                    lockedSeats = await context.Seats
                        .Where(s => s.LockedBySessionId == order.OrderCode && s.Status == SeatStatus.Locked)
                        .ToListAsync(cancellationToken);

                    foreach (var seat in lockedSeats)
                    {
                        seat.Status = SeatStatus.Available;
                        seat.LockedUntil = null;
                        seat.LockedBySessionId = null;
                        seat.LockedByUserId = null;
                    }

                    updatedStandingTiers = await standingHoldService.RevertStandingHoldsAsync(order, cancellationToken);
                    await context.SaveChangesAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                }
                catch (Exception ex)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    _quarantinedUntilUtc[orderId] = DateTime.UtcNow.AddMinutes(5);
                    _logger.LogError(ex, "Lỗi khi xử lý giải phóng đơn hàng hết hạn: {OrderId} (tạm cách ly 5 phút để không chặn lô sau)", orderId);
                    continue;
                }
            }

            foreach (var seat in lockedSeats)
            {
                try
                {
                    await lockService.ReleaseSeatLockAsync(seat.EventId, seat.Id, order.OrderCode);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Lỗi gỡ khóa Redis cho ghế {SeatId} của đơn hết hạn {OrderCode}", seat.Id, order.OrderCode);
                }
            }

            var eventId = order.EventId ?? lockedSeats.FirstOrDefault()?.EventId ?? Guid.Empty;
            if (eventId != Guid.Empty)
            {
                if (lockedSeats.Count > 0)
                {
                    try
                    {
                        await seatHubService.NotifySeatsReleasedAsync(eventId, lockedSeats.Select(s => s.Id), cancellationToken);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Lỗi phát sóng SignalR giải phóng ghế cho đơn hết hạn {OrderCode}", order.OrderCode);
                    }
                }

                if (updatedStandingTiers.Count > 0)
                {
                    await standingHoldService.BroadcastStandingQuotasAsync(eventId, updatedStandingTiers, cancellationToken);
                }
            }

            _logger.LogInformation("Đã tự động giải phóng đơn hàng hết hạn: {OrderCode} ({SeatCount} ghế ngồi)",
                order.OrderCode, lockedSeats.Count);
        }
    }
}
