using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Helpers;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.CheckIn.DTOs;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.CheckIn.Queries;

public record GetOfflineManifestQuery(Guid EventId) : IRequest<ApiResponse<List<OfflineTicketManifestDto>>>;

public class GetOfflineManifestQueryHandler : IRequestHandler<GetOfflineManifestQuery, ApiResponse<List<OfflineTicketManifestDto>>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly IUserAccessCacheService? _accessCache;

    public GetOfflineManifestQueryHandler(
        IAppDbContext context,
        ICurrentUserService currentUser,
        IUserAccessCacheService? accessCache = null)
    {
        _context = context;
        _currentUser = currentUser;
        _accessCache = accessCache;
    }

    public async Task<ApiResponse<List<OfflineTicketManifestDto>>> Handle(GetOfflineManifestQuery request, CancellationToken cancellationToken)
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
            throw new AppException("Tài khoản của bạn đã bị khóa hoặc không có quyền đồng bộ dữ liệu soát vé.", 403);

        var isAdminOrStaff = access.IsAdmin || access.IsStaff || access.HasGlobalScopeFor("checkin.manifest");

        if (!isAdminOrStaff)
        {
            if (!userId.HasValue)
                throw new AppException("Vui lòng đăng nhập để đồng bộ dữ liệu soát vé.", 401);
            if (ev.OrganizerId != userId.Value)
                throw new AppException("Bạn không có quyền tải danh sách vé của sự kiện thuộc đơn vị tổ chức khác.", 403);
        }

        var tickets = await _context.Tickets
            .AsNoTracking()
            .Where(t => t.EventId == request.EventId && t.Status != TicketStatus.Cancelled)
            .Select(t => new OfflineTicketManifestDto(
                t.TicketCode,
                t.QrCodeSignature,
                t.TicketTier != null ? t.TicketTier.Name : "General",
                t.Seat != null ? $"{t.Seat.RowName}{t.Seat.SeatNumber}" : "GA",
                t.Order != null ? t.Order.CustomerName : "Khách",
                t.Status == TicketStatus.CheckedIn
            ))
            .ToListAsync(cancellationToken);

        return ApiResponse<List<OfflineTicketManifestDto>>.Ok(tickets, "Đã đồng bộ danh sách vé sự kiện thành công.");
    }
}
