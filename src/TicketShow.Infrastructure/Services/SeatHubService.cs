using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Infrastructure.Hubs;

namespace TicketShow.Infrastructure.Services;

public class SeatHubService : ISeatHubService
{
    private readonly IHubContext<SeatHub> _hubContext;
    private readonly ILogger<SeatHubService> _logger;

    public SeatHubService(IHubContext<SeatHub> hubContext, ILogger<SeatHubService> logger)
    {
        _hubContext = hubContext;
        _logger = logger;
    }

    public async Task NotifySeatsLockedAsync(Guid eventId, IEnumerable<Guid> seatIds, int remainingSeconds, CancellationToken cancellationToken = default)
    {
        var ids = seatIds.Select(id => id.ToString()).ToList();
        if (ids.Count == 0) return;

        var groupName = GetGroupName(eventId);
        _logger.LogInformation("Broadcasting SeatsLocked to group {Group} for {Count} seats", groupName, ids.Count);

        await _hubContext.Clients.Group(groupName).SendAsync("SeatStatusChanged", new
        {
            EventId = eventId,
            SeatIds = ids,
            Status = "Locked",
            RemainingSeconds = remainingSeconds
        }, cancellationToken);
    }

    public async Task NotifySeatsReleasedAsync(Guid eventId, IEnumerable<Guid> seatIds, CancellationToken cancellationToken = default)
    {
        var ids = seatIds.Select(id => id.ToString()).ToList();
        if (ids.Count == 0) return;

        var groupName = GetGroupName(eventId);
        _logger.LogInformation("Broadcasting SeatsReleased to group {Group} for {Count} seats", groupName, ids.Count);

        await _hubContext.Clients.Group(groupName).SendAsync("SeatStatusChanged", new
        {
            EventId = eventId,
            SeatIds = ids,
            Status = "Available",
            RemainingSeconds = 0
        }, cancellationToken);
    }

    public async Task NotifySeatsSoldAsync(Guid eventId, IEnumerable<Guid> seatIds, CancellationToken cancellationToken = default)
    {
        var ids = seatIds.Select(id => id.ToString()).ToList();
        if (ids.Count == 0) return;

        var groupName = GetGroupName(eventId);
        _logger.LogInformation("Broadcasting SeatsSold to group {Group} for {Count} seats", groupName, ids.Count);

        await _hubContext.Clients.Group(groupName).SendAsync("SeatStatusChanged", new
        {
            EventId = eventId,
            SeatIds = ids,
            Status = "Sold",
            RemainingSeconds = 0
        }, cancellationToken);
    }

    public async Task NotifyStandingQuotaChangedAsync(Guid eventId, Guid ticketTierId, int remainingQuota, CancellationToken cancellationToken = default)
    {
        var groupName = GetGroupName(eventId);
        _logger.LogInformation("Broadcasting StandingQuotaChanged to group {Group} for tier {TierId}: {Quota}", groupName, ticketTierId, remainingQuota);

        await _hubContext.Clients.Group(groupName).SendAsync("StandingQuotaChanged", new
        {
            EventId = eventId,
            TicketTierId = ticketTierId,
            RemainingQuota = remainingQuota
        }, cancellationToken);
    }

    private static string GetGroupName(Guid eventId) => $"event-{eventId.ToString().ToLowerInvariant()}";
}
