using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.Events.DTOs;

public record TicketTierDto(
    Guid Id,
    string Name,
    decimal Price,
    int TotalQuantity,
    int SoldQuantity,
    string ColorHex,
    bool IsStanding = false,
    int HoldQuantity = 0
);

public record SeatDto(
    Guid Id,
    Guid TicketTierId,
    string TierName,
    string RowName,
    string SeatNumber,
    string Status, // Available, Locked, Sold
    decimal Price,
    string ColorHex
);

public record EventSummaryDto(
    Guid Id,
    string Title,
    string Slug,
    string? Description,
    string? BannerUrl,
    string VenueName,
    string? VenueAddress,
    DateTime StartTime,
    DateTime EndTime,
    DateTime SalesStartTime,
    DateTime SalesEndTime,
    EventStatus Status,
    List<TicketTierDto> TicketTiers,
    Guid? VenueId = null,
    Guid? VenueBookingId = null,
    bool IsSeated = true,
    TicketingMode TicketingMode = TicketingMode.SeatedOnly,
    Guid OrganizerId = default,
    string OrganizerName = "N/A"
);

public record EventDetailDto(
    Guid Id,
    string Title,
    string Slug,
    string? Description,
    string? BannerUrl,
    string VenueName,
    string? VenueAddress,
    DateTime StartTime,
    DateTime EndTime,
    DateTime SalesStartTime,
    DateTime SalesEndTime,
    EventStatus Status,
    List<TicketTierDto> TicketTiers,
    List<SeatDto> Seats,
    Guid? VenueId = null,
    Guid? VenueBookingId = null,
    bool IsSeated = true,
    TicketingMode TicketingMode = TicketingMode.SeatedOnly,
    Guid OrganizerId = default,
    string OrganizerName = "N/A"
);

public record CreateTicketTierInput(
    string Name,
    decimal Price,
    int TotalQuantity,
    string ColorHex,
    bool IsStanding = false
);

public record ZonePricingInput(
    string ZoneName,
    decimal Price,
    string? ColorHex = null
);

internal class VenueLayoutModel
{
    public List<string> Rows { get; set; } = new();
    public int SeatsPerRow { get; set; }
    public List<VenueZoneModel> Zones { get; set; } = new();
    public List<VenueSeatItemModel> Seats { get; set; } = new();
}

internal class VenueSeatItemModel
{
    public string Id { get; set; } = string.Empty;
    public string Row { get; set; } = string.Empty;
    public string Number { get; set; } = string.Empty;
    public string Zone { get; set; } = string.Empty;
}

internal class VenueZoneModel
{
    public string Name { get; set; } = string.Empty;
    public List<string> Rows { get; set; } = new();
    public string? ColorHex { get; set; }
}
