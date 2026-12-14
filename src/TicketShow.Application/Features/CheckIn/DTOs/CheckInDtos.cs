namespace TicketShow.Application.Features.CheckIn.DTOs;

public record CheckInResultDto(
    string Status, // SUCCESS, ALREADY_USED, INVALID, WRONG_EVENT
    string Message,
    string? TicketCode,
    string? CustomerName,
    string? TierName,
    string? SeatLabel,
    DateTime? CheckedInAt
);

public record OfflineTicketManifestDto(
    string TicketCode,
    string QrCodeSignature,
    string TierName,
    string SeatLabel,
    string CustomerName,
    bool IsCheckedIn
);

public record OfflineCheckInItem(
    string TicketCode,
    DateTime ScannedAt,
    string? Notes = null
);

public record BatchSyncResultDto(
    int TotalSubmitted,
    int SuccessfullySynced,
    int AlreadyCheckedInCount,
    int NotFoundCount
);

public record CheckInStatsDto(
    int TotalTickets,
    int CheckedInCount,
    int RemainingCount,
    double CheckInRate
);
