namespace TicketShow.Application.Common.Interfaces;

public interface ISeatHubService
{
    Task NotifySeatsLockedAsync(Guid eventId, IEnumerable<Guid> seatIds, int remainingSeconds, CancellationToken cancellationToken = default);
    Task NotifySeatsReleasedAsync(Guid eventId, IEnumerable<Guid> seatIds, CancellationToken cancellationToken = default);
    Task NotifySeatsSoldAsync(Guid eventId, IEnumerable<Guid> seatIds, CancellationToken cancellationToken = default);
    Task NotifyStandingQuotaChangedAsync(Guid eventId, Guid ticketTierId, int remainingQuota, CancellationToken cancellationToken = default);
}
