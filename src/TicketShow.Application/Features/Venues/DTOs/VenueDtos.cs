using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.Venues.DTOs;

public record VenueSummaryDto(
    Guid Id,
    string Name,
    string Slug,
    string? Description,
    string Address,
    string City,
    string? ImageUrl,
    int TotalCapacity,
    VenueStatus Status,
    Guid OwnerId,
    string OwnerName,
    VenueType VenueType = VenueType.SeatedOnly,
    int SeatedCapacity = 0,
    int StandingCapacity = 0
);

public record VenueDetailDto(
    Guid Id,
    string Name,
    string Slug,
    string? Description,
    string Address,
    string City,
    string? ImageUrl,
    int TotalCapacity,
    string MasterLayoutJson,
    VenueStatus Status,
    Guid OwnerId,
    string OwnerName,
    VenueType VenueType = VenueType.SeatedOnly,
    int SeatedCapacity = 0,
    int StandingCapacity = 0
);
