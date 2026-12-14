using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Helpers;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Features.Orders.DTOs;
using TicketShow.Domain.Entities;

namespace TicketShow.Application.Common.Services;

public class StandingHoldService : IStandingHoldService
{
    private readonly IAppDbContext _context;
    private readonly ISeatHubService _seatHubService;
    private readonly ILogger<StandingHoldService> _logger;

    public StandingHoldService(
        IAppDbContext context,
        ISeatHubService seatHubService,
        ILogger<StandingHoldService> logger)
    {
        _context = context;
        _seatHubService = seatHubService;
        _logger = logger;
    }

    public List<StandingHoldSnapshot> DeserializeHolds(string? reservedItemsJson)
    {
        if (string.IsNullOrWhiteSpace(reservedItemsJson))
        {
            return new List<StandingHoldSnapshot>();
        }

        try
        {
            return JsonSerializer.Deserialize<List<StandingHoldSnapshot>>(reservedItemsJson, JsonDefaults.CaseInsensitive)
                   ?? new List<StandingHoldSnapshot>();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Không thể giải mã ReservedItemsJson.");
            return new List<StandingHoldSnapshot>();
        }
    }

    public async Task<List<TicketTier>> RevertStandingHoldsAsync(Order order, CancellationToken cancellationToken = default)
    {
        var holds = DeserializeHolds(order.ReservedItemsJson)
            .OrderBy(h => h.TierId)
            .ToList();
        if (holds.Count == 0)
        {
            return new List<TicketTier>();
        }

        foreach (var hold in holds)
        {
            var reverted = await _context.TryRevertStandingTierHoldAsync(hold.TierId, hold.Quantity, cancellationToken);
            if (!reverted)
            {
                _logger.LogError("Bất biến HoldQuantity bị vi phạm khi hoàn giữ chỗ cho Tier {TierId}: Needed={Need}",
                    hold.TierId, hold.Quantity);
                throw new AppException("Trạng thái giữ chỗ hạng vé đứng không đồng bộ.", 409);
            }
        }

        var tierIds = holds.Select(h => h.TierId).Distinct().ToList();
        var tiers = await _context.TicketTiers
            .AsNoTracking()
            .Where(t => tierIds.Contains(t.Id))
            .ToListAsync(cancellationToken);

        order.ReservedItemsJson = null;
        return tiers;
    }

    public async Task<(List<StandingHoldSnapshot> Holds, List<TicketTier> UpdatedTiers)> CommitStandingHoldsToSoldAsync(
        Order order,
        CancellationToken cancellationToken = default)
    {
        var holds = DeserializeHolds(order.ReservedItemsJson)
            .OrderBy(h => h.TierId)
            .ToList();
        if (holds.Count == 0)
        {
            return (holds, new List<TicketTier>());
        }

        foreach (var hold in holds)
        {
            var committed = await _context.TryCommitStandingTierHoldAsync(hold.TierId, hold.Quantity, cancellationToken);
            if (!committed)
            {
                _logger.LogError("Bất biến HoldQuantity/SoldQuantity bị vi phạm khi xuất vé cho Tier {TierId} ({TierName}): Needed={Need}",
                    hold.TierId, hold.TierName, hold.Quantity);
                throw new AppException($"Hạng vé '{hold.TierName}' không đủ tồn kho hoặc trạng thái giữ chỗ đã hết hạn.", 409);
            }
        }

        var tierIds = holds.Select(h => h.TierId).Distinct().ToList();
        var tiers = await _context.TicketTiers
            .AsNoTracking()
            .Where(t => tierIds.Contains(t.Id))
            .ToListAsync(cancellationToken);

        order.ReservedItemsJson = null;
        return (holds, tiers);
    }

    public async Task BroadcastStandingQuotasAsync(Guid eventId, IEnumerable<TicketTier> updatedTiers, CancellationToken cancellationToken = default)
    {
        if (eventId == Guid.Empty) return;

        var tierIds = updatedTiers.Select(t => t.Id).Distinct().ToList();
        if (tierIds.Count == 0) return;

        try
        {
            // Re-query fresh post-commit values from DB because ExecuteUpdateAsync bypasses in-memory EF entities
            var freshTiers = await _context.TicketTiers
                .AsNoTracking()
                .Where(t => tierIds.Contains(t.Id))
                .Select(t => new { t.Id, t.TotalQuantity, t.SoldQuantity, t.HoldQuantity })
                .ToListAsync(cancellationToken);

            foreach (var tier in freshTiers)
            {
                try
                {
                    var remainingQuota = Math.Max(0, tier.TotalQuantity - (tier.SoldQuantity + tier.HoldQuantity));
                    await _seatHubService.NotifyStandingQuotaChangedAsync(eventId, tier.Id, remainingQuota, cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Lỗi phát sóng SignalR StandingQuotaChanged cho hạng vé {TierId} thuộc sự kiện {EventId}", tier.Id, eventId);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Không thể đọc lại tồn kho vé đứng sau commit để phát sóng SignalR cho sự kiện {EventId}", eventId);
        }
    }
}
