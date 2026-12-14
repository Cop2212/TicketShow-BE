using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Helpers;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.Venues.DTOs;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.Venues.Queries;

public record GetVenuesQuery(
    VenueStatus? Status = null,
    string? City = null,
    string? Search = null,
    bool MyVenuesOnly = false
) : IRequest<ApiResponse<List<VenueSummaryDto>>>;

public record GetVenueDetailQuery(string IdOrSlug) : IRequest<ApiResponse<VenueDetailDto>>;

public class GetVenuesQueryHandler : IRequestHandler<GetVenuesQuery, ApiResponse<List<VenueSummaryDto>>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly IUserAccessCacheService? _accessCache;

    public GetVenuesQueryHandler(
        IAppDbContext context,
        ICurrentUserService currentUser,
        IUserAccessCacheService? accessCache = null)
    {
        _context = context;
        _currentUser = currentUser;
        _accessCache = accessCache;
    }

    public async Task<ApiResponse<List<VenueSummaryDto>>> Handle(GetVenuesQuery request, CancellationToken cancellationToken)
    {
        var query = _context.Venues.AsNoTracking().AsQueryable();
        var access = await UserAccessResolver.ResolveAsync(_currentUser, _accessCache, cancellationToken);
        var canViewAllVenues = access.IsAdmin || access.HasGlobalScopeFor("venues.approve");

        if (request.MyVenuesOnly)
        {
            var userId = access.UserId
                ?? throw new AppException("Vui lòng đăng nhập để xem địa điểm của bạn.", 401);
            if (!access.IsActive)
                throw new AppException("Tài khoản đã bị khóa hoặc không có quyền xem địa điểm của bạn.", 403);

            query = query.Where(v => v.OwnerId == userId);
            if (request.Status.HasValue)
            {
                query = query.Where(v => v.Status == request.Status.Value);
            }
        }
        else if (canViewAllVenues)
        {
            if (request.Status.HasValue)
            {
                query = query.Where(v => v.Status == request.Status.Value);
            }
        }
        else
        {
            // Người dùng công khai / Organizer chỉ được xem các địa điểm đã phê duyệt
            query = query.Where(v => v.Status == VenueStatus.Approved);
        }

        if (!string.IsNullOrWhiteSpace(request.City))
        {
            var city = request.City.ToLower();
            query = query.Where(v => v.City.ToLower().Contains(city));
        }

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var search = request.Search.ToLower();
            query = query.Where(v => v.Name.ToLower().Contains(search) || v.Address.ToLower().Contains(search));
        }

        var venues = await query
            .OrderByDescending(v => v.CreatedAt)
            .Select(v => new VenueSummaryDto(
                v.Id,
                v.Name,
                v.Slug,
                v.Description,
                v.Address,
                v.City,
                v.ImageUrl,
                v.TotalCapacity,
                v.Status,
                v.OwnerId,
                v.Owner != null ? v.Owner.FullName : "N/A",
                v.VenueType,
                v.SeatedCapacity,
                v.StandingCapacity
            ))
            .ToListAsync(cancellationToken);

        return ApiResponse<List<VenueSummaryDto>>.Ok(venues, "Lấy danh sách địa điểm thành công.");
    }
}

public class GetVenueDetailQueryHandler : IRequestHandler<GetVenueDetailQuery, ApiResponse<VenueDetailDto>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly IUserAccessCacheService? _accessCache;

    public GetVenueDetailQueryHandler(
        IAppDbContext context,
        ICurrentUserService currentUser,
        IUserAccessCacheService? accessCache = null)
    {
        _context = context;
        _currentUser = currentUser;
        _accessCache = accessCache;
    }

    public async Task<ApiResponse<VenueDetailDto>> Handle(GetVenueDetailQuery request, CancellationToken cancellationToken)
    {
        var isGuid = Guid.TryParse(request.IdOrSlug, out var venueId);

        var v = await _context.Venues
            .Include(x => x.Owner)
            .AsNoTracking()
            .FirstOrDefaultAsync(x => (isGuid && x.Id == venueId) || x.Slug == request.IdOrSlug, cancellationToken);

        if (v == null)
            throw new NotFoundException("Địa điểm", request.IdOrSlug);

        if (v.Status != VenueStatus.Approved)
        {
            var access = await UserAccessResolver.ResolveAsync(_currentUser, _accessCache, cancellationToken);
            var canViewNonApproved = access.IsAdmin || access.HasGlobalScopeFor("venues.approve");
            var isOwner = access.IsActive && access.UserId.HasValue && v.OwnerId == access.UserId.Value;
            if (!canViewNonApproved && !isOwner)
                throw new NotFoundException("Địa điểm", request.IdOrSlug);
        }

        var dto = new VenueDetailDto(
            v.Id,
            v.Name,
            v.Slug,
            v.Description,
            v.Address,
            v.City,
            v.ImageUrl,
            v.TotalCapacity,
            v.MasterLayoutJson,
            v.Status,
            v.OwnerId,
            v.Owner != null ? v.Owner.FullName : "N/A",
            v.VenueType,
            v.SeatedCapacity,
            v.StandingCapacity
        );

        return ApiResponse<VenueDetailDto>.Ok(dto, "Lấy chi tiết địa điểm thành công.");
    }
}
