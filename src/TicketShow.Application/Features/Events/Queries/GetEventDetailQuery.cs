using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Helpers;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.Events.DTOs;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.Events.Queries;

public record GetEventDetailQuery(string IdOrSlug) : IRequest<ApiResponse<EventDetailDto>>;

public class GetEventDetailQueryHandler : IRequestHandler<GetEventDetailQuery, ApiResponse<EventDetailDto>>
{
    private readonly IAppDbContext _context;
    private readonly ILockService _lockService;
    private readonly ICurrentUserService _currentUser;
    private readonly IUserAccessCacheService? _accessCache;

    public GetEventDetailQueryHandler(
        IAppDbContext context,
        ILockService lockService,
        ICurrentUserService currentUser,
        IUserAccessCacheService? accessCache = null)
    {
        _context = context;
        _lockService = lockService;
        _currentUser = currentUser;
        _accessCache = accessCache;
    }

    public async Task<ApiResponse<EventDetailDto>> Handle(GetEventDetailQuery request, CancellationToken cancellationToken)
    {
        var isGuid = Guid.TryParse(request.IdOrSlug, out var eventId);

        var ev = await _context.Events
            .Include(e => e.TicketTiers)
            .Include(e => e.Seats)
            .Include(e => e.Organizer)
            .AsNoTracking()
            .FirstOrDefaultAsync(e => (isGuid && e.Id == eventId) || e.Slug == request.IdOrSlug, cancellationToken);

        if (ev == null)
        {
            throw new NotFoundException("Sự kiện", request.IdOrSlug);
        }

        var isPublic = ev.Status == EventStatus.Published || ev.Status == EventStatus.Closed || ev.Status == EventStatus.Finished;
        if (!isPublic)
        {
            var access = await UserAccessResolver.ResolveAsync(_currentUser, _accessCache, cancellationToken);
            var canViewNonPublic = access.IsAdmin
                || access.HasGlobalScopeFor("events.approve")
                || access.HasGlobalScopeFor("events.view");
            var isOwner = access.IsActive && access.UserId.HasValue && ev.OrganizerId == access.UserId.Value;
            if (!canViewNonPublic && !isOwner)
            {
                throw new NotFoundException("Sự kiện", request.IdOrSlug);
            }
        }

        var tierMap = ev.TicketTiers.ToDictionary(t => t.Id);
        var orderedSeats = ev.Seats.OrderBy(s => s.RowName).ThenBy(s => s.SeatNumber).ToList();

        var availableSeatIds = orderedSeats
            .Where(s => s.Status == SeatStatus.Available)
            .Select(s => s.Id)
            .ToList();

        var redisLockedSet = availableSeatIds.Count > 0
            ? await _lockService.GetLockedSeatIdsAsync(ev.Id, availableSeatIds)
            : new HashSet<Guid>();

        var now = DateTime.UtcNow;
        var seatDtos = new List<SeatDto>(orderedSeats.Count);

        foreach (var seat in orderedSeats)
        {
            string statusStr;
            if (seat.Status == SeatStatus.Sold)
            {
                statusStr = "Sold";
            }
            else if (seat.Status == SeatStatus.Locked && (!seat.LockedUntil.HasValue || seat.LockedUntil.Value > now))
            {
                statusStr = "Locked";
            }
            else if (redisLockedSet.Contains(seat.Id))
            {
                statusStr = "Locked";
            }
            else
            {
                statusStr = "Available";
            }

            var tier = tierMap.TryGetValue(seat.TicketTierId, out var t) ? t : null;

            seatDtos.Add(new SeatDto(
                seat.Id,
                seat.TicketTierId,
                tier?.Name ?? "General",
                seat.RowName,
                seat.SeatNumber,
                statusStr,
                tier?.Price ?? 0,
                tier?.ColorHex ?? "#00f0ff"
            ));
        }

        var detail = new EventDetailDto(
            ev.Id,
            ev.Title,
            ev.Slug,
            ev.Description,
            ev.BannerUrl,
            ev.VenueName,
            ev.VenueAddress,
            ev.StartTime,
            ev.EndTime,
            ev.SalesStartTime,
            ev.SalesEndTime,
            ev.Status,
            ev.TicketTiers.Select(t => new TicketTierDto(t.Id, t.Name, t.Price, t.TotalQuantity, t.SoldQuantity, t.ColorHex, t.IsStanding, t.HoldQuantity)).ToList(),
            seatDtos,
            ev.VenueId,
            ev.VenueBookingId,
            ev.IsSeated,
            ev.TicketingMode,
            ev.OrganizerId,
            ev.Organizer != null ? ev.Organizer.FullName : "N/A"
        );

        return ApiResponse<EventDetailDto>.Ok(detail, "Lấy chi tiết sự kiện thành công.");
    }
}
