using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Helpers;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Domain.Entities;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.Orders.Commands;

public record CancelReservationCommand(string OrderCode, string? OrderAccessToken = null) : IRequest<ApiResponse<bool>>;

public record CancelOrderMetaProjection(
    Guid Id,
    string OrderCode,
    Guid CustomerId,
    string CustomerEmail,
    PaymentStatus PaymentStatus,
    Guid? EventId,
    Guid? EventOrganizerId,
    bool HasMatchingTicketOrganizer);

public class CancelReservationCommandHandler : IRequestHandler<CancelReservationCommand, ApiResponse<bool>>
{
    private readonly IAppDbContext _context;
    private readonly ILockService _lockService;
    private readonly ISeatHubService _seatHubService;
    private readonly IStandingHoldService _standingHoldService;
    private readonly ICurrentUserService _currentUser;
    private readonly IQrSignatureService _qrService;
    private readonly ILogger<CancelReservationCommandHandler> _logger;
    private readonly IUserAccessCacheService? _accessCache;

    public CancelReservationCommandHandler(
        IAppDbContext context,
        ILockService lockService,
        ISeatHubService seatHubService,
        IStandingHoldService standingHoldService,
        ICurrentUserService currentUser,
        IQrSignatureService qrService,
        ILogger<CancelReservationCommandHandler> logger,
        IUserAccessCacheService? accessCache = null)
    {
        _context = context;
        _lockService = lockService;
        _seatHubService = seatHubService;
        _standingHoldService = standingHoldService;
        _currentUser = currentUser;
        _qrService = qrService;
        _logger = logger;
        _accessCache = accessCache;
    }

    public static IQueryable<CancelOrderMetaProjection> BuildOrderMetaQuery(
        IAppDbContext context,
        string orderCode,
        Guid? currentUserId)
    {
        var hasUser = currentUserId.HasValue;
        var uid = currentUserId ?? Guid.Empty;

        return context.Orders
            .AsNoTracking()
            .Where(o => o.OrderCode == orderCode)
            .Select(o => new CancelOrderMetaProjection(
                o.Id,
                o.OrderCode,
                o.CustomerId,
                o.CustomerEmail,
                o.PaymentStatus,
                o.EventId,
                o.Event != null ? (Guid?)o.Event.OrganizerId : null,
                hasUser && o.Tickets.Any(t => t.Event != null && t.Event.OrganizerId == uid)
            ));
    }

    public async Task<ApiResponse<bool>> Handle(CancelReservationCommand request, CancellationToken cancellationToken)
    {
        var currentUserId = _currentUser.UserId;
        var orderMeta = await BuildOrderMetaQuery(_context, request.OrderCode, currentUserId)
            .FirstOrDefaultAsync(cancellationToken);

        if (orderMeta == null)
        {
            throw new NotFoundException("Đơn hàng", request.OrderCode);
        }

        var access = await UserAccessResolver.ResolveAsync(_currentUser, _accessCache, cancellationToken);
        var isOwner = access.IsActive && currentUserId.HasValue && orderMeta.CustomerId == currentUserId.Value;
        var hasGlobalOrdersCancelPerm = access.HasGlobalScopeFor("orders.cancel");
        var isEventOrganizer = access.IsActive
                               && access.IsOrganizer
                               && access.HasPermission("orders.cancel")
                               && currentUserId.HasValue
                               && ((orderMeta.EventOrganizerId.HasValue && orderMeta.EventOrganizerId.Value == currentUserId.Value)
                                   || orderMeta.HasMatchingTicketOrganizer);
        var hasValidToken = _qrService.VerifyOrderAccessToken(request.OrderAccessToken, orderMeta.OrderCode, orderMeta.CustomerEmail);

        if (!hasGlobalOrdersCancelPerm && !isOwner && !isEventOrganizer && !hasValidToken)
        {
            throw new AppException("Bạn không có quyền hủy giữ chỗ đơn hàng này.", 403);
        }

        if (orderMeta.PaymentStatus == PaymentStatus.Paid)
        {
            throw new AppException("Đơn hàng này đã được thanh toán thành công, không thể hủy giữ chỗ.", 400);
        }

        if (orderMeta.PaymentStatus == PaymentStatus.Failed)
        {
            return ApiResponse<bool>.Ok(true, "Đơn hàng đã được giải phóng trước đó.");
        }

        List<Seat> lockedSeats;
        List<TicketTier> updatedStandingTiers;

        using (var transaction = await _context.BeginTransactionAsync(cancellationToken: cancellationToken))
        {
            try
            {
                var transitioned = await _context.TryTransitionOrderStatusAsync(
                    orderMeta.Id, PaymentStatus.Pending, PaymentStatus.Failed, cancellationToken);

                if (!transitioned)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    var currentStatus = await _context.Orders
                        .AsNoTracking()
                        .Where(o => o.Id == orderMeta.Id)
                        .Select(o => o.PaymentStatus)
                        .FirstOrDefaultAsync(cancellationToken);

                    if (currentStatus == PaymentStatus.Paid)
                        throw new AppException("Đơn hàng này đã được thanh toán thành công, không thể hủy giữ chỗ.", 400);

                    return ApiResponse<bool>.Ok(true, "Đơn hàng đã được giải phóng trước đó.");
                }

                var order = await _context.Orders.FirstAsync(o => o.Id == orderMeta.Id, cancellationToken);

                lockedSeats = await _context.Seats
                    .Where(s => s.LockedBySessionId == order.OrderCode && s.Status == SeatStatus.Locked)
                    .ToListAsync(cancellationToken);

                foreach (var seat in lockedSeats)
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

        foreach (var seat in lockedSeats)
        {
            try
            {
                await _lockService.ReleaseSeatLockAsync(seat.EventId, seat.Id, orderMeta.OrderCode);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Không thể gỡ khóa Redis cho ghế {SeatId} khi hủy đơn {OrderCode}", seat.Id, orderMeta.OrderCode);
            }
        }

        var eventId = orderMeta.EventId ?? lockedSeats.FirstOrDefault()?.EventId ?? Guid.Empty;
        if (eventId != Guid.Empty)
        {
            if (lockedSeats.Count > 0)
            {
                try
                {
                    await _seatHubService.NotifySeatsReleasedAsync(eventId, lockedSeats.Select(s => s.Id), cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Lỗi phát sóng SignalR NotifySeatsReleased khi hủy đơn {OrderCode}", orderMeta.OrderCode);
                }
            }

            if (updatedStandingTiers.Count > 0)
            {
                await _standingHoldService.BroadcastStandingQuotasAsync(eventId, updatedStandingTiers, cancellationToken);
            }
        }

        return ApiResponse<bool>.Ok(true, "Đã hủy giữ chỗ thành công và giải phóng toàn bộ vị trí cho người khác.");
    }
}
