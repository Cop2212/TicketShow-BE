using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Helpers;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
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
    public decimal? PaidAmount { get; init; }
    public bool RequireOrderAccessCheck { get; init; } = false;
    public string? OrderAccessToken { get; init; }
}

public class PaymentWebhookCommandValidator : AbstractValidator<PaymentWebhookCommand>
{
    public PaymentWebhookCommandValidator()
    {
        RuleFor(x => x.Status)
            .NotEmpty().WithMessage("Trạng thái giao dịch thanh toán không được để trống.")
            .Must(s => string.Equals(s, "SUCCESS", StringComparison.OrdinalIgnoreCase)
                       || string.Equals(s, "PAID", StringComparison.OrdinalIgnoreCase)
                       || string.Equals(s, "FAILED", StringComparison.OrdinalIgnoreCase))
            .WithMessage("Trạng thái giao dịch thanh toán chỉ chấp nhận SUCCESS, PAID hoặc FAILED.");

        RuleFor(x => x)
            .Must(x => (x.OrderId.HasValue && x.OrderId.Value != Guid.Empty) || !string.IsNullOrWhiteSpace(x.OrderCode))
            .WithMessage("Phải cung cấp OrderId hoặc OrderCode hợp lệ để xác định đơn hàng.");

        RuleFor(x => x.PaidAmount)
            .GreaterThanOrEqualTo(0)
            .When(x => x.PaidAmount.HasValue)
            .WithMessage("Số tiền thanh toán không được nhỏ hơn 0.");
    }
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
    private readonly IStandingHoldService _standingHoldService;
    private readonly ICurrentUserService _currentUser;
    private readonly ILogger<PaymentWebhookCommandHandler> _logger;
    private readonly IUserAccessCacheService? _accessCache;

    public PaymentWebhookCommandHandler(
        IAppDbContext context,
        IQrSignatureService qrService,
        ILockService lockService,
        IEmailService emailService,
        ISeatHubService seatHubService,
        IStandingHoldService standingHoldService,
        ICurrentUserService currentUser,
        ILogger<PaymentWebhookCommandHandler> logger,
        IUserAccessCacheService? accessCache = null)
    {
        _context = context;
        _qrService = qrService;
        _lockService = lockService;
        _emailService = emailService;
        _seatHubService = seatHubService;
        _standingHoldService = standingHoldService;
        _currentUser = currentUser;
        _logger = logger;
        _accessCache = accessCache;
    }

    public async Task<ApiResponse<PaymentProcessResultDto>> Handle(PaymentWebhookCommand request, CancellationToken cancellationToken)
    {
        var orderMeta = await FindOrderMetaAsync(request, cancellationToken)
            ?? throw new NotFoundException("Đơn hàng", request.OrderId?.ToString() ?? request.OrderCode ?? "Unknown");

        if (request.RequireOrderAccessCheck)
        {
            var access = await UserAccessResolver.ResolveAsync(_currentUser, _accessCache, cancellationToken);
            var isAdmin = access.IsAdmin;
            var isOwner = access.IsActive && access.UserId.HasValue && orderMeta.CustomerId == access.UserId.Value;
            var hasValidToken = _qrService.VerifyOrderAccessToken(request.OrderAccessToken, orderMeta.OrderCode, orderMeta.CustomerEmail);

            if (!isAdmin && !isOwner && !hasValidToken)
            {
                throw new AppException("Bạn không có quyền xác nhận thanh toán cho đơn hàng này.", 403);
            }
        }

        if (orderMeta.PaymentStatus == PaymentStatus.Paid)
        {
            return await BuildIdempotentPaidResponseAsync(orderMeta.Id, cancellationToken);
        }

        var isSuccess = request.Status.Equals("SUCCESS", StringComparison.OrdinalIgnoreCase) ||
                        request.Status.Equals("PAID", StringComparison.OrdinalIgnoreCase);

        if (!isSuccess)
        {
            return await HandleFailedPaymentAsync(orderMeta.Id, request.TransactionId, request.PaymentGateway, cancellationToken);
        }

        if (orderMeta.PaymentStatus == PaymentStatus.Failed)
        {
            throw new AppException("Đơn hàng đã hết hạn hoặc đã bị hủy, không thể xác nhận thanh toán.", 409);
        }

        return await HandleSuccessfulPaymentAsync(orderMeta.Id, request, cancellationToken);
    }

    private async Task<OrderMetaProjection?> FindOrderMetaAsync(PaymentWebhookCommand request, CancellationToken cancellationToken)
    {
        var query = _context.Orders.AsNoTracking();
        if (request.OrderId.HasValue)
        {
            return await query
                .Where(o => o.Id == request.OrderId.Value)
                .Select(o => new OrderMetaProjection(o.Id, o.OrderCode, o.CustomerId, o.CustomerEmail, o.PaymentStatus))
                .FirstOrDefaultAsync(cancellationToken);
        }

        if (!string.IsNullOrWhiteSpace(request.OrderCode))
        {
            return await query
                .Where(o => o.OrderCode == request.OrderCode)
                .Select(o => new OrderMetaProjection(o.Id, o.OrderCode, o.CustomerId, o.CustomerEmail, o.PaymentStatus))
                .FirstOrDefaultAsync(cancellationToken);
        }

        return null;
    }

    private async Task<ApiResponse<PaymentProcessResultDto>> BuildIdempotentPaidResponseAsync(
        Guid orderId,
        CancellationToken cancellationToken)
    {
        var paidOrder = await _context.Orders
            .AsNoTracking()
            .Include(o => o.Tickets)
                .ThenInclude(t => t.Seat)
            .Include(o => o.Tickets)
                .ThenInclude(t => t.TicketTier)
            .FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken);

        if (paidOrder == null)
        {
            throw new NotFoundException("Đơn hàng", orderId);
        }

        var existingTickets = paidOrder.Tickets.Select(t => new GeneratedTicketDto(
            t.Id,
            t.TicketCode,
            t.TicketTier?.Name ?? "General",
            t.Seat != null ? $"{t.Seat.RowName}{t.Seat.SeatNumber}" : "GA",
            t.QrCodeSignature,
            _qrService.GenerateQrBase64Image(t.QrCodeSignature)
        )).ToList();

        return ApiResponse<PaymentProcessResultDto>.Ok(
            new PaymentProcessResultDto(paidOrder.OrderCode, "PAID", paidOrder.TransactionId ?? string.Empty, existingTickets),
            "Đơn hàng đã được xác nhận thanh toán trước đó (Idempotent)."
        );
    }

    private async Task<ApiResponse<PaymentProcessResultDto>> HandleFailedPaymentAsync(
        Guid orderId,
        string transactionId,
        string? paymentGateway,
        CancellationToken cancellationToken)
    {
        Order? order;
        List<Seat> seatsToRevert;
        List<TicketTier> updatedStandingTiers;

        using (var transaction = await _context.BeginTransactionAsync(cancellationToken: cancellationToken))
        {
            try
            {
                var transitioned = await _context.TryTransitionOrderStatusAsync(
                    orderId, PaymentStatus.Pending, PaymentStatus.Failed, cancellationToken);

                if (!transitioned)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    var currentStatus = await _context.Orders
                        .AsNoTracking()
                        .Where(o => o.Id == orderId)
                        .Select(o => new { o.OrderCode, o.PaymentStatus })
                        .FirstOrDefaultAsync(cancellationToken);

                    if (currentStatus == null)
                        throw new NotFoundException("Đơn hàng", orderId);

                    if (currentStatus.PaymentStatus == PaymentStatus.Paid)
                        return await BuildIdempotentPaidResponseAsync(orderId, cancellationToken);

                    return ApiResponse<PaymentProcessResultDto>.Ok(
                        new PaymentProcessResultDto(currentStatus.OrderCode, "FAILED", transactionId, new()),
                        "Đơn hàng đã được ghi nhận thất bại trước đó (Idempotent)."
                    );
                }

                order = await _context.Orders.FirstAsync(o => o.Id == orderId, cancellationToken);
                order.TransactionId = string.IsNullOrWhiteSpace(transactionId) ? order.TransactionId : transactionId;
                order.PaymentGateway = string.IsNullOrWhiteSpace(paymentGateway) ? order.PaymentGateway : paymentGateway;

                seatsToRevert = await _context.Seats
                    .Where(s => s.LockedBySessionId == order.OrderCode && s.Status == SeatStatus.Locked)
                    .ToListAsync(cancellationToken);

                foreach (var seat in seatsToRevert)
                {
                    seat.Status = SeatStatus.Available;
                    seat.LockedUntil = null;
                    seat.LockedBySessionId = null;
                    seat.LockedByUserId = null;
                }

                updatedStandingTiers = await _standingHoldService.RevertStandingHoldsAsync(order, cancellationToken);
                await _context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        }

        foreach (var seat in seatsToRevert)
        {
            try
            {
                await _lockService.ReleaseSeatLockAsync(seat.EventId, seat.Id, order.OrderCode);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Không thể gỡ khóa Redis cho ghế {SeatId} của đơn thất bại {OrderCode}", seat.Id, order.OrderCode);
            }
        }

        var failedEventId = order.EventId ?? seatsToRevert.FirstOrDefault()?.EventId ?? Guid.Empty;
        if (failedEventId != Guid.Empty)
        {
            if (seatsToRevert.Count > 0)
            {
                try
                {
                    await _seatHubService.NotifySeatsReleasedAsync(failedEventId, seatsToRevert.Select(s => s.Id), cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Lỗi phát sóng SignalR NotifySeatsReleased cho đơn lỗi {OrderCode}", order.OrderCode);
                }
            }

            if (updatedStandingTiers.Count > 0)
            {
                await _standingHoldService.BroadcastStandingQuotasAsync(failedEventId, updatedStandingTiers, cancellationToken);
            }
        }

        return ApiResponse<PaymentProcessResultDto>.Ok(
            new PaymentProcessResultDto(order.OrderCode, "FAILED", transactionId, new()),
            "Đã ghi nhận giao dịch thất bại và giải phóng ghế đã giữ."
        );
    }

    private async Task<ApiResponse<PaymentProcessResultDto>> HandleSuccessfulPaymentAsync(
        Guid orderId,
        PaymentWebhookCommand request,
        CancellationToken cancellationToken)
    {
        Order order;
        List<Seat> lockedSeats;
        var generatedTickets = new List<GeneratedTicketDto>();
        List<TicketTier> updatedStandingTiers;

        using (var transaction = await _context.BeginTransactionAsync(cancellationToken: cancellationToken))
        {
            try
            {
                // Atomic CAS inside DB transaction: chỉ duy nhất 1 request chuyển được Pending -> Paid
                var transitioned = await _context.TryTransitionOrderStatusAsync(
                    orderId, PaymentStatus.Pending, PaymentStatus.Paid, cancellationToken);

                if (!transitioned)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    var currentStatus = await _context.Orders
                        .AsNoTracking()
                        .Where(o => o.Id == orderId)
                        .Select(o => o.PaymentStatus)
                        .FirstOrDefaultAsync(cancellationToken);

                    if (currentStatus == PaymentStatus.Paid)
                    {
                        return await BuildIdempotentPaidResponseAsync(orderId, cancellationToken);
                    }

                    throw new AppException("Đơn hàng đã hết hạn hoặc đã bị hủy, không thể xác nhận thanh toán.", 409);
                }

                order = await _context.Orders.FirstAsync(o => o.Id == orderId, cancellationToken);

                if (request.PaidAmount.HasValue && Math.Abs(request.PaidAmount.Value - order.TotalAmount) > 0.01m)
                {
                    throw new AppException(
                        $"Số tiền thanh toán thực tế ({request.PaidAmount.Value:N0} ₫) không khớp tổng đơn hàng ({order.TotalAmount:N0} ₫).",
                        400);
                }

                order.TransactionId = string.IsNullOrWhiteSpace(request.TransactionId)
                    ? $"TXN-{DateTime.UtcNow:yyyyMMddHHmmss}"
                    : request.TransactionId;
                order.PaymentGateway = request.PaymentGateway ?? "QRPAY";

                lockedSeats = await _context.Seats
                    .Include(s => s.TicketTier)
                    .Include(s => s.Event)
                    .Where(s => s.LockedBySessionId == order.OrderCode && s.Status == SeatStatus.Locked)
                    .ToListAsync(cancellationToken);

                foreach (var seat in lockedSeats)
                {
                    seat.Status = SeatStatus.Sold;
                    seat.LockedUntil = null;
                    seat.LockedBySessionId = null;
                    seat.LockedByUserId = null;

                    var ticketCode = CodeGenerator.GenerateTicketCode();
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

                foreach (var tierGroup in lockedSeats.GroupBy(s => s.TicketTierId).OrderBy(g => g.Key))
                {
                    await _context.IncrementTierSoldQuantityAsync(tierGroup.Key, tierGroup.Count(), cancellationToken);
                }

                var standingResult = await _standingHoldService.CommitStandingHoldsToSoldAsync(order, cancellationToken);
                var standingHolds = standingResult.Holds;
                updatedStandingTiers = standingResult.UpdatedTiers;

                if (lockedSeats.Count == 0 && standingHolds.Count == 0)
                {
                    throw new AppException("Phiên giữ chỗ đã hết hạn và ghế/vé đã được giải phóng.", 409);
                }

                var seatsAmount = lockedSeats.Sum(s => s.TicketTier?.Price ?? 0m);
                var standingAmount = standingHolds.Sum(h => h.UnitPrice * h.Quantity);
                if (order.TotalAmount > 0m && Math.Abs((seatsAmount + standingAmount) - order.TotalAmount) > 0.01m)
                {
                    throw new AppException("Một phần ghế hoặc vé giữ chỗ đã hết hạn và bị giải phóng, vui lòng tạo đơn mới.", 409);
                }

                if (standingHolds.Count > 0)
                {
                    var eventId = order.EventId ?? lockedSeats.FirstOrDefault()?.EventId ?? Guid.Empty;
                    foreach (var hold in standingHolds)
                    {
                        for (int q = 0; q < hold.Quantity; q++)
                        {
                            var ticketCode = CodeGenerator.GenerateTicketCode();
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

                await _context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        }

        // Post-commit side effects
        foreach (var seat in lockedSeats)
        {
            try
            {
                await _lockService.ReleaseSeatLockAsync(seat.EventId, seat.Id, order.OrderCode);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Không thể gỡ khóa Redis cho ghế {SeatId} sau khi thanh toán đơn {OrderCode}", seat.Id, order.OrderCode);
            }
        }

        var successEventId = order.EventId ?? lockedSeats.FirstOrDefault()?.EventId ?? Guid.Empty;
        if (successEventId != Guid.Empty)
        {
            if (lockedSeats.Count > 0)
            {
                try
                {
                    await _seatHubService.NotifySeatsSoldAsync(successEventId, lockedSeats.Select(s => s.Id), cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Lỗi phát sóng SignalR NotifySeatsSold cho đơn {OrderCode}", order.OrderCode);
                }
            }

            if (updatedStandingTiers.Count > 0)
            {
                await _standingHoldService.BroadcastStandingQuotasAsync(successEventId, updatedStandingTiers, cancellationToken);
            }
        }

        var ev = (order.EventId.HasValue
                    ? await _context.Events.AsNoTracking().FirstOrDefaultAsync(e => e.Id == order.EventId.Value, cancellationToken)
                    : null)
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

        var customerEmail = order.CustomerEmail;
        var customerName = order.CustomerName;
        var orderCode = order.OrderCode;

        _ = Task.Run(async () =>
        {
            try
            {
                await _emailService.SendETicketEmailAsync(
                    customerEmail,
                    customerName,
                    orderCode,
                    eventTitle,
                    venueName,
                    startTime,
                    ticketEmailItems
                );
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Gửi email E-Ticket thất bại cho đơn {OrderCode}", orderCode);
            }
        });

        return ApiResponse<PaymentProcessResultDto>.Ok(
            new PaymentProcessResultDto(order.OrderCode, "PAID", order.TransactionId ?? string.Empty, generatedTickets),
            "Xử lý thanh toán thành công và đã xuất E-ticket gắn mã QR bảo mật gửi qua Email."
        );
    }

    private sealed record OrderMetaProjection(
        Guid Id,
        string OrderCode,
        Guid CustomerId,
        string CustomerEmail,
        PaymentStatus PaymentStatus);
}
