using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketShow.Application.Common.Helpers;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.Events.DTOs;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.Events.Queries;

public record GetEventsQuery(string? Search, EventStatus? Status) : IRequest<ApiResponse<List<EventSummaryDto>>>;

public class GetEventsQueryHandler : IRequestHandler<GetEventsQuery, ApiResponse<List<EventSummaryDto>>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly IUserAccessCacheService? _accessCache;

    public GetEventsQueryHandler(
        IAppDbContext context,
        ICurrentUserService currentUser,
        IUserAccessCacheService? accessCache = null)
    {
        _context = context;
        _currentUser = currentUser;
        _accessCache = accessCache;
    }

    public async Task<ApiResponse<List<EventSummaryDto>>> Handle(GetEventsQuery request, CancellationToken cancellationToken)
    {
        var query = _context.Events.AsNoTracking().AsQueryable();

        var access = await UserAccessResolver.ResolveAsync(_currentUser, _accessCache, cancellationToken);
        var canViewAllStatuses = access.IsAdmin
            || access.IsStaff
            || access.HasGlobalScopeFor("events.approve")
            || access.HasGlobalScopeFor("events.view");

        if (!canViewAllStatuses)
        {
            if (access.IsActive && access.IsOrganizer && access.UserId.HasValue)
            {
                var organizerId = access.UserId.Value;
                query = query.Where(e =>
                    e.Status == EventStatus.Published ||
                    e.Status == EventStatus.Closed ||
                    e.Status == EventStatus.Finished ||
                    e.OrganizerId == organizerId);
            }
            else
            {
                query = query.Where(e =>
                    e.Status == EventStatus.Published ||
                    e.Status == EventStatus.Closed ||
                    e.Status == EventStatus.Finished);
            }
        }

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var search = request.Search.ToLower();
            query = query.Where(e => e.Title.ToLower().Contains(search) || e.VenueName.ToLower().Contains(search));
        }

        if (request.Status.HasValue)
        {
            query = query.Where(e => e.Status == request.Status.Value);
        }

        var events = await query
            .OrderBy(e => e.StartTime)
            .Select(e => new EventSummaryDto(
                e.Id,
                e.Title,
                e.Slug,
                e.Description,
                e.BannerUrl,
                e.VenueName,
                e.VenueAddress,
                e.StartTime,
                e.EndTime,
                e.SalesStartTime,
                e.SalesEndTime,
                e.Status,
                e.TicketTiers.Select(t => new TicketTierDto(t.Id, t.Name, t.Price, t.TotalQuantity, t.SoldQuantity, t.ColorHex, t.IsStanding, t.HoldQuantity)).ToList(),
                e.VenueId,
                e.VenueBookingId,
                e.IsSeated,
                e.TicketingMode,
                e.OrganizerId,
                e.Organizer != null ? e.Organizer.FullName : "N/A"
            ))
            .ToListAsync(cancellationToken);

        return ApiResponse<List<EventSummaryDto>>.Ok(events, "Lấy danh sách sự kiện thành công.");
    }
}
