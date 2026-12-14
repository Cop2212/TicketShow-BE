using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Helpers;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.Orders.DTOs;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.Orders.Queries;

public record GetOrderByCodeQuery(string OrderCode, string? OrderAccessToken = null) : IRequest<ApiResponse<OrderDetailDto>>;

public class GetOrderByCodeQueryHandler : IRequestHandler<GetOrderByCodeQuery, ApiResponse<OrderDetailDto>>
{
    private readonly IAppDbContext _context;
    private readonly IQrSignatureService _qrService;
    private readonly IStandingHoldService _standingHoldService;
    private readonly ICurrentUserService _currentUser;
    private readonly IUserAccessCacheService? _accessCache;

    public GetOrderByCodeQueryHandler(
        IAppDbContext context,
        IQrSignatureService qrService,
        IStandingHoldService standingHoldService,
        ICurrentUserService currentUser,
        IUserAccessCacheService? accessCache = null)
    {
        _context = context;
        _qrService = qrService;
        _standingHoldService = standingHoldService;
        _currentUser = currentUser;
        _accessCache = accessCache;
    }

    public async Task<ApiResponse<OrderDetailDto>> Handle(GetOrderByCodeQuery request, CancellationToken cancellationToken)
    {
        var order = await _context.Orders
            .AsNoTracking()
            .Include(o => o.Event)
            .Include(o => o.Tickets)
                .ThenInclude(t => t.Seat)
            .Include(o => o.Tickets)
                .ThenInclude(t => t.TicketTier)
            .Include(o => o.Tickets)
                .ThenInclude(t => t.Event)
            .FirstOrDefaultAsync(o => o.OrderCode == request.OrderCode, cancellationToken);

        if (order == null)
        {
            throw new NotFoundException("Đơn hàng", request.OrderCode);
        }

        var access = await UserAccessResolver.ResolveAsync(_currentUser, _accessCache, cancellationToken);
        var hasGlobalOrdersView = access.HasGlobalScopeFor("orders.view");
        var isOwner = access.IsActive && access.UserId.HasValue && order.CustomerId == access.UserId.Value;
        var isEventOrganizer = access.IsActive
                               && access.IsOrganizer
                               && access.UserId.HasValue
                               && ((order.Event != null && order.Event.OrganizerId == access.UserId.Value)
                                   || order.Tickets.Any(t => t.Event != null && t.Event.OrganizerId == access.UserId.Value));
        var hasValidOrderToken = _qrService.VerifyOrderAccessToken(request.OrderAccessToken, order.OrderCode, order.CustomerEmail);

        if (!hasGlobalOrdersView && !isOwner && !isEventOrganizer && !hasValidOrderToken)
        {
            throw new AppException("Bạn không có quyền truy cập thông tin đơn hàng này.", 403);
        }

        var tickets = order.Tickets.Select(t => new OrderDetailTicketDto(
            t.Id,
            t.TicketCode,
            t.Event?.Title,
            t.Event?.VenueName,
            t.Event?.StartTime,
            t.TicketTier?.Name,
            t.Seat != null ? $"{t.Seat.RowName}{t.Seat.SeatNumber}" : "GA",
            t.Status.ToString(),
            _qrService.GenerateQrBase64Image(t.QrCodeSignature)
        )).ToList();

        // Khi đơn hàng đang Pending (chưa xuất Ticket chính thức), tổng hợp từ ghế đang khóa & vé đứng giữ chỗ
        if (tickets.Count == 0 && order.PaymentStatus == PaymentStatus.Pending)
        {
            var lockedSeats = await _context.Seats
                .AsNoTracking()
                .Include(s => s.TicketTier)
                .Include(s => s.Event)
                .Where(s => s.LockedBySessionId == order.OrderCode)
                .OrderBy(s => s.RowName)
                .ThenBy(s => s.SeatNumber)
                .ToListAsync(cancellationToken);

            var ev = lockedSeats.FirstOrDefault()?.Event ?? order.Event;

            foreach (var seat in lockedSeats)
            {
                tickets.Add(new OrderDetailTicketDto(
                    seat.Id,
                    order.OrderCode,
                    ev?.Title,
                    ev?.VenueName,
                    ev?.StartTime,
                    seat.TicketTier?.Name ?? "Ghế ngồi",
                    $"{seat.RowName}{seat.SeatNumber}",
                    "Locked",
                    string.Empty
                ));
            }

            var standingHolds = _standingHoldService.DeserializeHolds(order.ReservedItemsJson);
            foreach (var hold in standingHolds)
            {
                for (int q = 1; q <= hold.Quantity; q++)
                {
                    tickets.Add(new OrderDetailTicketDto(
                        Guid.NewGuid(),
                        order.OrderCode,
                        ev?.Title,
                        ev?.VenueName,
                        ev?.StartTime,
                        hold.TierName,
                        $"{hold.TierName} #{q}",
                        "Locked",
                        string.Empty
                    ));
                }
            }
        }

        var remainingSeconds = order.PaymentStatus == PaymentStatus.Pending
            ? Math.Max(0, (int)Math.Floor((order.ExpiresAt - DateTime.UtcNow).TotalSeconds))
            : 0;

        var paymentQrBase64 = order.PaymentStatus == PaymentStatus.Pending
            ? _qrService.GenerateQrBase64Image($"TICKETSHOW|{order.OrderCode}|{(long)order.TotalAmount}")
            : null;

        var data = new OrderDetailDto(
            order.Id,
            order.OrderCode,
            order.CustomerName,
            order.CustomerEmail,
            order.TotalAmount,
            order.PaymentStatus.ToString(),
            order.ExpiresAt,
            tickets,
            remainingSeconds,
            paymentQrBase64
        );

        return ApiResponse<OrderDetailDto>.Ok(data, "Lấy thông tin đơn hàng thành công.");
    }
}
