namespace TicketShow.Application.Features.Orders.DTOs;

public record StandingHoldSnapshot(
    Guid TierId,
    string TierName,
    int Quantity,
    decimal UnitPrice
);
