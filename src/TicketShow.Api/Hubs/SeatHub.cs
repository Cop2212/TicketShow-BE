using Microsoft.AspNetCore.SignalR;

namespace TicketShow.Api.Hubs;

public class SeatHub : Hub
{
    public async Task JoinEvent(string eventId)
    {
        if (Guid.TryParse(eventId, out var parsedId))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, $"event-{parsedId:D}");
        }
    }

    public async Task LeaveEvent(string eventId)
    {
        if (Guid.TryParse(eventId, out var parsedId))
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"event-{parsedId:D}");
        }
    }
}
