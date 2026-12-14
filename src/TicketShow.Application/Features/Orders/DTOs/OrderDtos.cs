namespace TicketShow.Application.Features.Orders.DTOs;

public record OrderListItemDto(
    Guid Id,
    string OrderCode,
    string CustomerName,
    string CustomerEmail,
    string? CustomerPhone,
    decimal TotalAmount,
    string PaymentStatus,
    string? PaymentGateway,
    string? TransactionId,
    DateTime ExpiresAt,
    DateTime CreatedAt,
    int TicketsCount,
    string? EventTitle,
    List<string> Seats
);

public record OrderDetailTicketDto(
    Guid Id,
    string TicketCode,
    string? EventTitle,
    string? VenueName,
    DateTime? StartTime,
    string? TierName,
    string SeatLabel,
    string Status,
    string QrCodeImage
);

public record OrderDetailDto(
    Guid Id,
    string OrderCode,
    string CustomerName,
    string CustomerEmail,
    decimal TotalAmount,
    string PaymentStatus,
    DateTime ExpiresAt,
    List<OrderDetailTicketDto> Tickets,
    int RemainingSeconds = 0,
    string? PaymentQrCodeImage = null
);

public record UserTicketDto(
    Guid Id,
    string TicketCode,
    Guid EventId,
    string EventTitle,
    string VenueName,
    DateTime StartTime,
    DateTime EndTime,
    string TierName,
    decimal Price,
    string SeatLabel,
    string Status,
    DateTime? CheckedInAt,
    string QrData,
    string QrCodeImage
);

public record ReservationResultDto(
    Guid OrderId,
    string OrderCode,
    decimal TotalAmount,
    DateTime ExpiresAt,
    int RemainingSeconds,
    List<ReservedSeatItemDto> Seats,
    string? AccessToken = null
);

public record ReservedSeatItemDto(
    Guid SeatId,
    string Label,
    string TierName,
    decimal Price
);
