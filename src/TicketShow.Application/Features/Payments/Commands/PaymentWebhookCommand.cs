using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.Orders.Commands;
using TicketShow.Domain.Entities;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.Payments.Commands;

public record PaymentWebhookCommand : IRequest<ApiResponse<PaymentProcessResultDto>>
{
    public Guid? OrderId { get; init; }
    public string? OrderCode { get; init; }
    public string TransactionId { get; init; } = string.Empty;
    public string? PaymentGateway { get; init; } = "QRPAY";
    public string Status { get; init; } = "SUCCESS"; // SUCCESS, FAILED
}

public record PaymentProcessResultDto(
    string OrderCode,
    string Status,
    string TransactionId,
    List<GeneratedTicketDto> Tickets
);

public record GeneratedTicketDto(
    Guid TicketId,
    string TicketCode,
    string TierName,
    string SeatLabel,
    string QrData,
    string QrCodeBase64Image
);

public class PaymentWebhookCommandHandler : IRequestHandler<PaymentWebhookCommand, ApiResponse<PaymentProcessResultDto>>
{
    private readonly IAppDbContext _context;
    private readonly IQrSignatureService _qrService;
    private readonly ILockService _lockService;
    private readonly IEmailService _emailService;
    private readonly ISeatHubService _seatHubService;

    public PaymentWebhookCommandHandler(
        IAppDbContext context,
        IQrSignatureService qrService,
        ILockService lockService,
        IEmailService emailService,
        ISeatHubService seatHubService)
    {
        _context = context;
        _qrService = qrService;
        _lockService = lockService;
        _emailService = emailService;
        _seatHubService = seatHubService;
    }

    public async Task<ApiResponse<PaymentProcessResultDto>> Handle(PaymentWebhookCommand request, CancellationToken cancellationToken)
    {
        var query = _context.Orders
            .Include(o => o.Tickets)
                .ThenInclude(t => t.Seat)
            .Include(o => o.Tickets)
                .ThenInclude(t => t.TicketTier)
            .AsQueryable();

        Order? order = null;
        if (request.OrderId.HasValue)
        {
            order = await query.FirstOrDefaultAsync(o => o.Id == request.OrderId.Value, cancellationToken);
        }
        else if (!string.IsNullOrWhiteSpace(request.OrderCode))
        {
            order = await query.FirstOrDefaultAsync(o => o.OrderCode == request.OrderCode, cancellationToken);
        }

        if (order == null)
        {
            throw new NotFoundException("Đơn hàng", request.OrderId?.ToString() ?? request.OrderCode ?? "Unknown");
        }

        // Idempotency: If already paid, return existing tickets without re-issuing
        if (order.PaymentStatus == PaymentStatus.Paid)
        {
            var existingTickets = order.Tickets.Select(t => new GeneratedTicketDto(
                t.Id,
                t.TicketCode,
                t.TicketTier?.Name ?? "General",
                t.Seat != null ? $"{t.Seat.RowName}{t.Seat.SeatNumber}" : "GA",
                t.QrCodeSignature,
                _qrService.GenerateQrBase64Image(t.QrCodeSignature)
            )).ToList();

            return ApiResponse<PaymentProcessResultDto>.Ok(
                new PaymentProcessResultDto(order.OrderCode, "PAID", order.TransactionId ?? string.Empty, existingTickets),
                "Đơn hàng đã được xác nhận thanh toán trước đó (Idempotent)."
            );
        }

        var isSuccess = request.Status.Equals("SUCCESS", StringComparison.OrdinalIgnoreCase) ||
                        request.Status.Equals("PAID", StringComparison.OrdinalIgnoreCase);

        if (!isSuccess)
        {
            order.PaymentStatus = PaymentStatus.Failed;

            // Revert locked seats
            var seatsToRevert = await _context.Seats
                .Where(s => s.LockedBySessionId == order.OrderCode && s.Status == SeatStatus.Locked)
                .ToListAsync(cancellationToken);

            foreach (var seat in seatsToRevert)
            {
                seat.Status = SeatStatus.Available;
                seat.LockedUntil = null;
                seat.LockedBySessionId = null;
                await _lockService.ReleaseSeatLockAsync(seat.EventId, seat.Id, order.OrderCode);
            }

            // Revert standing ticket holds
            if (!string.IsNullOrWhiteSpace(order.ReservedItemsJson))
            {
                try
                {
                    var standingHolds = JsonSerializer.Deserialize<List<StandingHoldSnapshot>>(order.ReservedItemsJson, new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true
                    });

                    if (standingHolds != null && standingHolds.Count > 0)
                    {
                        var tierIds = standingHolds.Select(h => h.TierId).Distinct().ToList();
                        var tiers = await _context.TicketTiers.Where(t => tierIds.Contains(t.Id)).ToListAsync(cancellationToken);
                        foreach (var hold in standingHolds)
                        {
                            var tier = tiers.FirstOrDefault(t => t.Id == hold.TierId);
                            if (tier != null)
                            {
                                tier.HoldQuantity = Math.Max(0, tier.HoldQuantity - hold.Quantity);
                            }
                        }
                    }
                }
                catch
                {
                    // ignore
                }
            }

            await _context.SaveChangesAsync(cancellationToken);

            // SignalR broadcast real-time release on failed payment
            var failedEventId = order.EventId ?? seatsToRevert.FirstOrDefault()?.EventId ?? Guid.Empty;
            if (failedEventId != Guid.Empty)
            {
                if (seatsToRevert.Count > 0)
                {
                    await _seatHubService.NotifySeatsReleasedAsync(failedEventId, seatsToRevert.Select(s => s.Id), cancellationToken);
                }

                if (!string.IsNullOrWhiteSpace(order.ReservedItemsJson))
                {
                    try
                    {
                        var standingHolds = JsonSerializer.Deserialize<List<StandingHoldSnapshot>>(order.ReservedItemsJson, new JsonSerializerOptions
                        {
                            PropertyNameCaseInsensitive = true
                        });
                        if (standingHolds != null && standingHolds.Count > 0)
                        {
                            var tierIds = standingHolds.Select(h => h.TierId).Distinct().ToList();
                            var tiers = await _context.TicketTiers.Where(t => tierIds.Contains(t.Id)).ToListAsync(cancellationToken);
                            foreach (var tier in tiers)
                            {
                                var remainingQuota = Math.Max(0, tier.TotalQuantity - (tier.SoldQuantity + tier.HoldQuantity));
                                await _seatHubService.NotifyStandingQuotaChangedAsync(failedEventId, tier.Id, remainingQuota, cancellationToken);
                            }
                        }
                    }
                    catch
                    {
                        // ignore
                    }
                }
            }

            return ApiResponse<PaymentProcessResultDto>.Ok(
                new PaymentProcessResultDto(order.OrderCode, "FAILED", request.TransactionId, new()),
                "Đã ghi nhận giao dịch thất bại và giải phóng ghế đã giữ."
            );
        }

        // Process successful payment inside transaction
        using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            order.PaymentStatus = PaymentStatus.Paid;
            order.TransactionId = string.IsNullOrWhiteSpace(request.TransactionId) ? $"TXN-{DateTime.UtcNow:yyyyMMddHHmmss}" : request.TransactionId;
            order.PaymentGateway = request.PaymentGateway ?? "QRPAY";

            // Find locked seats for this order session
            var lockedSeats = await _context.Seats
                .Include(s => s.TicketTier)
                .Include(s => s.Event)
                .Where(s => s.LockedBySessionId == order.OrderCode)
                .ToListAsync(cancellationToken);

            var generatedTickets = new List<GeneratedTicketDto>();

            foreach (var seat in lockedSeats)
            {
                seat.Status = SeatStatus.Sold;
                seat.LockedUntil = null;

                var ticketCode = $"TICK-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}-{Random.Shared.Next(100, 999)}";
                var qrSignedData = _qrService.GenerateQRSignedData(ticketCode, seat.EventId, order.CustomerEmail);

                var ticket = new Ticket
                {
                    OrderId = order.Id,
                    EventId = seat.EventId,
                    TicketTierId = seat.TicketTierId,
                    SeatId = seat.Id,
                    TicketCode = ticketCode,
                    QrCodeSignature = qrSignedData,
                    Status = TicketStatus.Valid
                };

                _context.Tickets.Add(ticket);

                if (seat.TicketTier != null)
                {
                    seat.TicketTier.SoldQuantity += 1;
                }

                // Generate Base64 QR image
                var qrBase64 = _qrService.GenerateQrBase64Image(qrSignedData);

                generatedTickets.Add(new GeneratedTicketDto(
                    ticket.Id,
                    ticket.TicketCode,
                    seat.TicketTier?.Name ?? "General",
                    $"{seat.RowName}{seat.SeatNumber}",
                    qrSignedData,
                    qrBase64
                ));
            }

            // Process standing tickets from order.ReservedItemsJson (General Admission)
            if (!string.IsNullOrWhiteSpace(order.ReservedItemsJson))
            {
                var standingHolds = JsonSerializer.Deserialize<List<StandingHoldSnapshot>>(order.ReservedItemsJson, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

                if (standingHolds != null)
                {
                    var eventId = order.EventId ?? lockedSeats.FirstOrDefault()?.EventId ?? Guid.Empty;
                    var tierIds = standingHolds.Select(h => h.TierId).Distinct().ToList();
                    var tiers = await _context.TicketTiers.Where(t => tierIds.Contains(t.Id)).ToListAsync(cancellationToken);

                    foreach (var hold in standingHolds)
                    {
                        var tier = tiers.FirstOrDefault(t => t.Id == hold.TierId);
                        if (tier != null)
                        {
                            // Chuyển từ HoldQuantity sang SoldQuantity
                            tier.HoldQuantity = Math.Max(0, tier.HoldQuantity - hold.Quantity);
                            tier.SoldQuantity += hold.Quantity;
                        }

                        for (int q = 0; q < hold.Quantity; q++)
                        {
                            var ticketCode = $"TICK-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}-{Random.Shared.Next(100, 999)}";
                            var qrSignedData = _qrService.GenerateQRSignedData(ticketCode, eventId, order.CustomerEmail);

                            var ticket = new Ticket
                            {
                                OrderId = order.Id,
                                EventId = eventId,
                                TicketTierId = hold.TierId,
                                SeatId = null,
                                TicketCode = ticketCode,
                                QrCodeSignature = qrSignedData,
                                Status = TicketStatus.Valid
                            };

                            _context.Tickets.Add(ticket);

                            var qrBase64 = _qrService.GenerateQrBase64Image(qrSignedData);
                            generatedTickets.Add(new GeneratedTicketDto(
                                ticket.Id,
                                ticket.TicketCode,
                                hold.TierName,
                                "GA",
                                qrSignedData,
                                qrBase64
                            ));
                        }
                    }
                }
            }

            await _context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            // Release Redis locks since seats are now marked Sold permanently in SQL
            foreach (var seat in lockedSeats)
            {
                await _lockService.ReleaseSeatLockAsync(seat.EventId, seat.Id, order.OrderCode);
            }

            // SignalR broadcast real-time Sold status and standing quota changes
            var successEventId = order.EventId ?? lockedSeats.FirstOrDefault()?.EventId ?? Guid.Empty;
            if (successEventId != Guid.Empty)
            {
                if (lockedSeats.Count > 0)
                {
                    await _seatHubService.NotifySeatsSoldAsync(successEventId, lockedSeats.Select(s => s.Id), cancellationToken);
                }

                if (!string.IsNullOrWhiteSpace(order.ReservedItemsJson))
                {
                    try
                    {
                        var standingHolds = JsonSerializer.Deserialize<List<StandingHoldSnapshot>>(order.ReservedItemsJson, new JsonSerializerOptions
                        {
                            PropertyNameCaseInsensitive = true
                        });
                        if (standingHolds != null && standingHolds.Count > 0)
                        {
                            var tierIds = standingHolds.Select(h => h.TierId).Distinct().ToList();
                            var tiers = await _context.TicketTiers.Where(t => tierIds.Contains(t.Id)).ToListAsync(cancellationToken);
                            foreach (var tier in tiers)
                            {
                                var remainingQuota = Math.Max(0, tier.TotalQuantity - (tier.SoldQuantity + tier.HoldQuantity));
                                await _seatHubService.NotifyStandingQuotaChangedAsync(successEventId, tier.Id, remainingQuota, cancellationToken);
                            }
                        }
                    }
                    catch
                    {
                        // ignore
                    }
                }
            }

            // Resolve event details for email
            var ev = (order.EventId.HasValue ? await _context.Events.FindAsync(new object[] { order.EventId.Value }, cancellationToken) : null)
                     ?? lockedSeats.FirstOrDefault()?.Event;
            var eventTitle = ev?.Title ?? "TicketShow Event";
            var venueName = ev?.VenueName ?? "Venue";
            var startTime = ev?.StartTime ?? DateTime.UtcNow;

            var ticketEmailItems = generatedTickets.Select(t => (
                TicketCode: t.TicketCode,
                TierName: t.TierName,
                SeatLabel: t.SeatLabel,
                QrBase64: t.QrCodeBase64Image
            )).ToList();
            _ = Task.Run(async () =>
            {
                try
                {
                    await _emailService.SendETicketEmailAsync(
                        order.CustomerEmail,
                        order.CustomerName,
                        order.OrderCode,
                        eventTitle,
                        venueName,
                        startTime,
                        ticketEmailItems
                    );
                }
                catch
                {
                    // Best-effort email delivery
                }
            });

            return ApiResponse<PaymentProcessResultDto>.Ok(
                new PaymentProcessResultDto(order.OrderCode, "PAID", order.TransactionId, generatedTickets),
                "Xử lý thanh toán thành công và đã xuất E-ticket gắn mã QR bảo mật gửi qua Email."
            );
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }
}
