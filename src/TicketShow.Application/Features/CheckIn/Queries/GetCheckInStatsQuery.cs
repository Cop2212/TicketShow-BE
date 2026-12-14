using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Helpers;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.CheckIn.DTOs;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.CheckIn.Queries;

public record GetCheckInStatsQuery(Guid EventId) : IRequest<ApiResponse<CheckInStatsDto>>;

public class GetCheckInStatsQueryHandler : IRequestHandler<GetCheckInStatsQuery, ApiResponse<CheckInStatsDto>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly IUserAccessCacheService? _accessCache;

    public GetCheckInStatsQueryHandler(
        IAppDbContext context,
        ICurrentUserService currentUser,
        IUserAccessCacheService? accessCache = null)
    {
        _context = context;
        _currentUser = currentUser;
        _accessCache = accessCache;
    }

    public async Task<ApiResponse<CheckInStatsDto>> Handle(GetCheckInStatsQuery request, CancellationToken cancellationToken)
    {
        var ev = await _context.Events
            .AsNoTracking()
            .Where(e => e.Id == request.EventId)
            .Select(e => new { e.Id, e.OrganizerId })
            .FirstOrDefaultAsync(cancellationToken);

        if (ev == null)
            throw new NotFoundException("Sự kiện", request.EventId);

        var access = await UserAccessResolver.ResolveAsync(_currentUser, _accessCache, cancellationToken);
        var userId = access.UserId;
        if (userId.HasValue && !access.IsActive)
            throw new AppException("Tài khoản của bạn đã bị khóa hoặc không có quyền xem thống kê soát vé.", 403);

        var isAdminOrStaff = access.IsAdmin || access.IsStaff || access.HasGlobalScopeFor("checkin.stats");

        if (!isAdminOrStaff)
        {
            if (!userId.HasValue)
                throw new AppException("Vui lòng đăng nhập để xem thống kê soát vé.", 401);
            if (ev.OrganizerId != userId.Value)
                throw new AppException("Bạn không có quyền xem thống kê check-in của sự kiện thuộc đơn vị khác.", 403);
        }

        var totalTickets = await _context.Tickets.CountAsync(
            t => t.EventId == request.EventId && t.Status != TicketStatus.Cancelled,
            cancellationToken);

        var checkedInCount = await _context.Tickets.CountAsync(
            t => t.EventId == request.EventId && t.Status == TicketStatus.CheckedIn,
            cancellationToken);

        var remainingCount = totalTickets - checkedInCount;
        var checkInRate = totalTickets > 0 ? Math.Round((double)checkedInCount / totalTickets * 100, 1) : 0;

        var stats = new CheckInStatsDto(totalTickets, checkedInCount, remainingCount, checkInRate);
        return ApiResponse<CheckInStatsDto>.Ok(stats, "Lấy thống kê soát vé thành công.");
    }
}
