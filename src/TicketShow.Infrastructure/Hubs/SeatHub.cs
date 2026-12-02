using Microsoft.AspNetCore.SignalR;

namespace TicketShow.Infrastructure.Hubs;

public class SeatHub : Hub
{
    public async Task JoinEvent(string eventId)
    {
        if (!string.IsNullOrWhiteSpace(eventId))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, $"event-{eventId.Trim().ToLowerInvariant()}");
        }
    }

    public async Task LeaveEvent(string eventId)
    {
        if (!string.IsNullOrWhiteSpace(eventId))
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"event-{eventId.Trim().ToLowerInvariant()}");
        }
    }
}
