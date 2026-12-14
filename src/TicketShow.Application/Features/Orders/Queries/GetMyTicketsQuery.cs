using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.Orders.DTOs;

namespace TicketShow.Application.Features.Orders.Queries;

public record GetMyTicketsQuery(
    string? Email = null,
    string? OrderCode = null,
    string? OrderAccessToken = null
) : IRequest<ApiResponse<List<UserTicketDto>>>;

public class GetMyTicketsQueryHandler : IRequestHandler<GetMyTicketsQuery, ApiResponse<List<UserTicketDto>>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly IQrSignatureService _qrService;

    public GetMyTicketsQueryHandler(
        IAppDbContext context,
        ICurrentUserService currentUser,
        IQrSignatureService qrService)
    {
        _context = context;
        _currentUser = currentUser;
        _qrService = qrService;
    }

    public async Task<ApiResponse<List<UserTicketDto>>> Handle(GetMyTicketsQuery request, CancellationToken cancellationToken)
    {
        var query = _context.Tickets.AsNoTracking().AsQueryable();

        if (_currentUser.UserId.HasValue)
        {
            var userId = _currentUser.UserId.Value;
            query = query.Where(t => t.Order != null && t.Order.CustomerId == userId);
        }
        else
        {
            var normalizedEmail = request.Email?.Trim().ToLower();
            var normalizedOrderCode = request.OrderCode?.Trim().ToUpperInvariant();

            if (!string.IsNullOrWhiteSpace(request.OrderAccessToken) && !string.IsNullOrWhiteSpace(normalizedOrderCode))
            {
                if (!_qrService.VerifyOrderAccessToken(request.OrderAccessToken, normalizedOrderCode, normalizedEmail))
                {
                    throw new AppException("Mã xác thực tra cứu đơn hàng không hợp lệ hoặc đã hết hạn.", 403);
                }

                query = query.Where(t => t.Order != null && t.Order.OrderCode == normalizedOrderCode);
            }
            else if (!string.IsNullOrWhiteSpace(normalizedEmail) && !string.IsNullOrWhiteSpace(normalizedOrderCode))
            {
                query = query.Where(t =>
                    t.Order != null &&
                    t.Order.CustomerEmail.ToLower() == normalizedEmail &&
                    t.Order.OrderCode.ToUpper() == normalizedOrderCode);
            }
            else if (!string.IsNullOrWhiteSpace(normalizedEmail))
            {
                throw new AppException("Vui lòng nhập kèm Mã đơn hàng (ORD-...) để xác thực tra cứu vé khách vãng lai.", 400);
            }
            else
            {
                return ApiResponse<List<UserTicketDto>>.Ok(new List<UserTicketDto>(), "Lấy danh sách vé thành công.");
            }
        }

        var minSentinelUtc = new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var rawTickets = await query
            .OrderByDescending(t => t.CreatedAt)
            .Select(t => new
            {
                t.Id,
                t.TicketCode,
                t.EventId,
                EventTitle = t.Event != null ? t.Event.Title : string.Empty,
                VenueName = t.Event != null ? t.Event.VenueName : string.Empty,
                StartTime = t.Event != null ? t.Event.StartTime : minSentinelUtc,
                EndTime = t.Event != null ? t.Event.EndTime : minSentinelUtc,
                TierName = t.TicketTier != null ? t.TicketTier.Name : "General",
                Price = t.TicketTier != null ? t.TicketTier.Price : 0,
                SeatLabel = t.Seat != null ? $"{t.Seat.RowName}{t.Seat.SeatNumber}" : "GA",
                Status = t.Status.ToString(),
                t.CheckedInAt,
                QrData = t.QrCodeSignature
            })
            .ToListAsync(cancellationToken);

        var tickets = rawTickets.Select(t => new UserTicketDto(
            t.Id,
            t.TicketCode,
            t.EventId,
            t.EventTitle,
            t.VenueName,
            t.StartTime,
            t.EndTime,
            t.TierName,
            t.Price,
            t.SeatLabel,
            t.Status,
            t.CheckedInAt,
            t.QrData,
            _qrService.GenerateQrBase64Image(t.QrData)
        )).ToList();

        return ApiResponse<List<UserTicketDto>>.Ok(tickets, "Lấy danh sách vé thành công.");
    }
}
