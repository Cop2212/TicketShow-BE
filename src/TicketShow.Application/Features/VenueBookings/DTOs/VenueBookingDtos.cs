using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.VenueBookings.DTOs;

public record VenueBookingSummaryDto(
    Guid Id,
    string BookingCode,
    Guid VenueId,
    string VenueName,
    string VenueAddress,
    string VenueCity,
    Guid OrganizerId,
    string OrganizerName,
    DateTime StartTime,
    DateTime EndTime,
    decimal PriceQuote,
    string? Note,
    string? RejectionReason,
    VenueBookingStatus Status,
    Guid? EventId,
    string? EventTitle
);

public record SlotAvailabilityResultDto(
    bool IsAvailable,
    string Message,
    DateTime StartTime,
    DateTime EndTime,
    string? ConflictingBookingCode = null
);
