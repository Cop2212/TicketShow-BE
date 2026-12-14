using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Helpers;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.Admin.Queries;

public record GetAdminDashboardStatsQuery : IRequest<ApiResponse<AdminDashboardStatsDto>>;

public record AdminDashboardStatsDto(
    int TotalEvents,
    int PublishedEvents,
    int TotalSeats,
    int TotalTicketsSold,
    decimal TotalRevenue,
    double OverallCheckInRate,
    int TotalCheckedInTickets,
    List<AdminRecentEventItemDto> RecentEvents,
    List<AdminRecentOrderItemDto> RecentOrders
);

public record AdminRecentEventItemDto(
    Guid Id,
    string Title,
    string Slug,
    string VenueName,
    DateTime StartTime,
    int Status,
    int TotalSeats,
    int SoldSeats,
    decimal Revenue
);

public record AdminRecentOrderItemDto(
    Guid OrderId,
    string OrderCode,
    string CustomerName,
    string CustomerEmail,
    decimal TotalAmount,
    string PaymentStatus,
    DateTime CreatedAt,
    int TicketCount
);

public class GetAdminDashboardStatsQueryHandler : IRequestHandler<GetAdminDashboardStatsQuery, ApiResponse<AdminDashboardStatsDto>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly IUserAccessCacheService? _accessCache;

    public GetAdminDashboardStatsQueryHandler(
        IAppDbContext context,
        ICurrentUserService currentUser,
        IUserAccessCacheService? accessCache = null)
    {
        _context = context;
        _currentUser = currentUser;
        _accessCache = accessCache;
    }

    public async Task<ApiResponse<AdminDashboardStatsDto>> Handle(GetAdminDashboardStatsQuery request, CancellationToken cancellationToken)
    {
        var userId = _currentUser.UserId
            ?? throw new AppException("Vui lòng đăng nhập để xem thống kê quản trị.", 401);

        var access = await UserAccessResolver.ResolveAsync(_currentUser, _accessCache, cancellationToken);
        if (!access.IsActive)
        {
            throw new AppException("Tài khoản đã bị khóa hoặc không có quyền truy cập thống kê quản trị.", 403);
        }

        var isOrganizer = access.IsOrganizer;
        var isVenueOwner = access.IsVenueOwner;
        var hasGlobalDashboardAccess = access.HasGlobalScopeFor("dashboard.view");

        if (!hasGlobalDashboardAccess && !isOrganizer && !isVenueOwner)
        {
            throw new AppException("Bạn không có quyền truy cập thống kê quản trị.", 403);
        }

        var eventsQuery = _context.Events.AsNoTracking().AsQueryable();
        var tiersQuery = _context.TicketTiers.AsNoTracking().AsQueryable();
        var ticketsQuery = _context.Tickets.AsNoTracking().AsQueryable();
        var ordersQuery = _context.Orders.AsNoTracking().AsQueryable();

        if (!hasGlobalDashboardAccess)
        {
            if (isOrganizer && isVenueOwner)
            {
                eventsQuery = eventsQuery.Where(e => e.OrganizerId == userId || (e.Venue != null && e.Venue.OwnerId == userId));
                tiersQuery = tiersQuery.Where(t => t.Event != null && (t.Event.OrganizerId == userId || (t.Event.Venue != null && t.Event.Venue.OwnerId == userId)));
                ticketsQuery = ticketsQuery.Where(t => t.Event != null && (t.Event.OrganizerId == userId || (t.Event.Venue != null && t.Event.Venue.OwnerId == userId)));
                ordersQuery = ordersQuery.Where(o =>
                    (o.Event != null && (o.Event.OrganizerId == userId || (o.Event.Venue != null && o.Event.Venue.OwnerId == userId))) ||
                    o.Tickets.Any(t => t.Event != null && (t.Event.OrganizerId == userId || (t.Event.Venue != null && t.Event.Venue.OwnerId == userId))));
            }
            else if (isOrganizer)
            {
                eventsQuery = eventsQuery.Where(e => e.OrganizerId == userId);
                tiersQuery = tiersQuery.Where(t => t.Event != null && t.Event.OrganizerId == userId);
                ticketsQuery = ticketsQuery.Where(t => t.Event != null && t.Event.OrganizerId == userId);
                ordersQuery = ordersQuery.Where(o =>
                    (o.Event != null && o.Event.OrganizerId == userId) ||
                    o.Tickets.Any(t => t.Event != null && t.Event.OrganizerId == userId));
            }
            else
            {
                eventsQuery = eventsQuery.Where(e => e.Venue != null && e.Venue.OwnerId == userId);
                tiersQuery = tiersQuery.Where(t => t.Event != null && t.Event.Venue != null && t.Event.Venue.OwnerId == userId);
                ticketsQuery = ticketsQuery.Where(t => t.Event != null && t.Event.Venue != null && t.Event.Venue.OwnerId == userId);
                ordersQuery = ordersQuery.Where(o =>
                    (o.Event != null && o.Event.Venue != null && o.Event.Venue.OwnerId == userId) ||
                    o.Tickets.Any(t => t.Event != null && t.Event.Venue != null && t.Event.Venue.OwnerId == userId));
            }
        }

        var totalEvents = await eventsQuery.CountAsync(cancellationToken);
        var publishedEvents = await eventsQuery.CountAsync(e => e.Status == EventStatus.Published, cancellationToken);

        var totalSeats = await tiersQuery.SumAsync(t => t.TotalQuantity, cancellationToken);
        var totalTicketsSold = await ticketsQuery.CountAsync(t => t.Status != TicketStatus.Cancelled, cancellationToken);
        var totalCheckedIn = await ticketsQuery.CountAsync(t => t.Status == TicketStatus.CheckedIn, cancellationToken);

        var checkInRate = totalTicketsSold > 0
            ? Math.Round((double)totalCheckedIn / totalTicketsSold * 100, 1)
            : 0;

        var totalRevenue = await ordersQuery
            .Where(o => o.PaymentStatus == PaymentStatus.Paid)
            .SumAsync(o => o.TotalAmount, cancellationToken);

        var recentEvents = await eventsQuery
            .OrderByDescending(e => e.CreatedAt)
            .Take(5)
            .Select(e => new AdminRecentEventItemDto(
                e.Id,
                e.Title,
                e.Slug,
                e.VenueName,
                e.StartTime,
                (int)e.Status,
                e.TicketTiers.Sum(t => t.TotalQuantity),
                e.TicketTiers.Sum(t => t.SoldQuantity),
                e.Tickets
                    .Where(t => t.Order != null && t.Order.PaymentStatus == PaymentStatus.Paid)
                    .Sum(t => t.TicketTier != null ? t.TicketTier.Price : 0)
            ))
            .ToListAsync(cancellationToken);

        var recentOrdersRaw = await ordersQuery
            .OrderByDescending(o => o.CreatedAt)
            .Take(5)
            .Select(o => new AdminRecentOrderItemDto(
                o.Id,
                o.OrderCode,
                o.CustomerName,
                hasGlobalDashboardAccess || (isOrganizer && ((o.Event != null && o.Event.OrganizerId == userId) || o.Tickets.Any(t => t.Event != null && t.Event.OrganizerId == userId)))
                    ? o.CustomerEmail
                    : "***",
                o.TotalAmount,
                o.PaymentStatus.ToString(),
                o.CreatedAt,
                o.Tickets.Count
            ))
            .ToListAsync(cancellationToken);

        var stats = new AdminDashboardStatsDto(
            TotalEvents: totalEvents,
            PublishedEvents: publishedEvents,
            TotalSeats: totalSeats,
            TotalTicketsSold: totalTicketsSold,
            TotalRevenue: totalRevenue,
            OverallCheckInRate: checkInRate,
            TotalCheckedInTickets: totalCheckedIn,
            RecentEvents: recentEvents,
            RecentOrders: recentOrdersRaw
        );

        return ApiResponse<AdminDashboardStatsDto>.Ok(stats, "Lấy thống kê quản trị thành công.");
    }
}
