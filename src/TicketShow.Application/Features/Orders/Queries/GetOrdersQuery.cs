using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Helpers;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.Orders.DTOs;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.Orders.Queries;

public record GetOrdersQuery(
    string? Search = null,
    PaymentStatus? Status = null,
    Guid? EventId = null
) : IRequest<ApiResponse<List<OrderListItemDto>>>;

public class GetOrdersQueryHandler : IRequestHandler<GetOrdersQuery, ApiResponse<List<OrderListItemDto>>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly IUserAccessCacheService? _accessCache;

    public GetOrdersQueryHandler(
        IAppDbContext context,
        ICurrentUserService currentUser,
        IUserAccessCacheService? accessCache = null)
    {
        _context = context;
        _currentUser = currentUser;
        _accessCache = accessCache;
    }

    public async Task<ApiResponse<List<OrderListItemDto>>> Handle(GetOrdersQuery request, CancellationToken cancellationToken)
    {
        var userId = _currentUser.UserId
            ?? throw new AppException("Vui lòng đăng nhập để xem danh sách đơn hàng.", 401);

        var access = await UserAccessResolver.ResolveAsync(_currentUser, _accessCache, cancellationToken);
        if (!access.IsActive)
        {
            throw new AppException("Tài khoản đã bị khóa hoặc không có quyền xem danh sách đơn hàng.", 403);
        }

        var hasGlobalOrdersView = access.HasGlobalScopeFor("orders.view");
        if (!hasGlobalOrdersView && !access.IsOrganizer)
        {
            throw new AppException("Bạn không có quyền xem danh sách đơn hàng.", 403);
        }

        var query = _context.Orders.AsNoTracking().AsQueryable();

        if (!hasGlobalOrdersView)
        {
            query = query.Where(o =>
                (o.Event != null && o.Event.OrganizerId == userId) ||
                o.Tickets.Any(t => t.Event != null && t.Event.OrganizerId == userId));
        }

        if (request.Status.HasValue)
        {
            query = query.Where(o => o.PaymentStatus == request.Status.Value);
        }

        if (request.EventId.HasValue)
        {
            query = query.Where(o =>
                o.EventId == request.EventId.Value ||
                o.Tickets.Any(t => t.EventId == request.EventId.Value));
        }

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var s = request.Search.ToLower().Trim();
            query = query.Where(o => o.OrderCode.ToLower().Contains(s) ||
                                     o.CustomerName.ToLower().Contains(s) ||
                                     o.CustomerEmail.ToLower().Contains(s));
        }

        var list = await query
            .OrderByDescending(o => o.CreatedAt)
            .Select(o => new OrderListItemDto(
                o.Id,
                o.OrderCode,
                o.CustomerName,
                o.CustomerEmail,
                o.CustomerPhone,
                o.TotalAmount,
                o.PaymentStatus.ToString(),
                o.PaymentGateway,
                o.TransactionId,
                o.ExpiresAt,
                o.CreatedAt,
                o.Tickets.Count,
                o.Event != null
                    ? o.Event.Title
                    : o.Tickets.Select(t => t.Event != null ? t.Event.Title : null).FirstOrDefault(),
                o.Tickets.Select(t => t.Seat != null ? $"{t.Seat.RowName}{t.Seat.SeatNumber}" : "GA").ToList()
            ))
            .ToListAsync(cancellationToken);

        return ApiResponse<List<OrderListItemDto>>.Ok(list, "Lấy danh sách đơn đặt vé thành công.");
    }
}
