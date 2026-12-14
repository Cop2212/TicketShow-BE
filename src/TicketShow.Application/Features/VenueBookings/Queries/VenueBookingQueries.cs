using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Helpers;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.VenueBookings.DTOs;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.VenueBookings.Queries;

public record GetVenueBookingsQuery(
    Guid? VenueId = null,
    Guid? OrganizerId = null,
    VenueBookingStatus? Status = null
) : IRequest<ApiResponse<List<VenueBookingSummaryDto>>>;

public record CheckSlotAvailabilityQuery(
    Guid VenueId,
    DateTime StartTime,
    DateTime EndTime
) : IRequest<ApiResponse<SlotAvailabilityResultDto>>;

public class GetVenueBookingsQueryHandler : IRequestHandler<GetVenueBookingsQuery, ApiResponse<List<VenueBookingSummaryDto>>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly IUserAccessCacheService? _accessCache;

    public GetVenueBookingsQueryHandler(
        IAppDbContext context,
        ICurrentUserService currentUser,
        IUserAccessCacheService? accessCache = null)
    {
        _context = context;
        _currentUser = currentUser;
        _accessCache = accessCache;
    }

    public async Task<ApiResponse<List<VenueBookingSummaryDto>>> Handle(GetVenueBookingsQuery request, CancellationToken cancellationToken)
    {
        var userId = _currentUser.UserId
            ?? throw new AppException("Vui lòng đăng nhập để xem lịch đặt thuê địa điểm.", 401);

        var access = await UserAccessResolver.ResolveAsync(_currentUser, _accessCache, cancellationToken);
        if (!access.IsActive)
        {
            throw new AppException("Tài khoản đã bị khóa hoặc không có quyền truy cập lịch đặt thuê địa điểm.", 403);
        }

        var isVenueOwner = access.IsVenueOwner;
        var isOrganizer = access.IsOrganizer;
        var hasGlobalBookingAccess = access.HasGlobalScopeFor("venue_bookings.view");

        if (!hasGlobalBookingAccess && !isVenueOwner && !isOrganizer)
        {
            throw new AppException("Bạn không có quyền truy cập lịch đặt thuê địa điểm.", 403);
        }

        var query = _context.VenueBookings.AsNoTracking().AsQueryable();

        if (!hasGlobalBookingAccess)
        {
            if (isVenueOwner && isOrganizer)
            {
                query = query.Where(b => (b.Venue != null && b.Venue.OwnerId == userId) || b.OrganizerId == userId);
            }
            else if (isVenueOwner)
            {
                query = query.Where(b => b.Venue != null && b.Venue.OwnerId == userId);
            }
            else
            {
                if (request.OrganizerId.HasValue && request.OrganizerId.Value != userId)
                {
                    throw new AppException("Bạn không có quyền xem đơn đặt thuê địa điểm của đơn vị khác.", 403);
                }
                query = query.Where(b => b.OrganizerId == userId);
            }
        }
        else if (request.OrganizerId.HasValue)
        {
            query = query.Where(b => b.OrganizerId == request.OrganizerId.Value);
        }

        if (isVenueOwner && !hasGlobalBookingAccess && request.OrganizerId.HasValue)
        {
            query = query.Where(b => b.OrganizerId == request.OrganizerId.Value);
        }

        if (request.VenueId.HasValue)
        {
            query = query.Where(b => b.VenueId == request.VenueId.Value);
        }

        if (request.Status.HasValue)
        {
            query = query.Where(b => b.Status == request.Status.Value);
        }

        var list = await query
            .OrderByDescending(b => b.CreatedAt)
            .Select(b => new VenueBookingSummaryDto(
                b.Id,
                b.BookingCode,
                b.VenueId,
                b.Venue != null ? b.Venue.Name : "N/A",
                b.Venue != null ? b.Venue.Address : "N/A",
                b.Venue != null ? b.Venue.City : "N/A",
                b.OrganizerId,
                b.Organizer != null ? b.Organizer.FullName : "N/A",
                b.StartTime,
                b.EndTime,
                b.PriceQuote,
                b.Note,
                b.RejectionReason,
                b.Status,
                b.EventId,
                b.Event != null ? b.Event.Title : null
            ))
            .ToListAsync(cancellationToken);

        return ApiResponse<List<VenueBookingSummaryDto>>.Ok(list, "Lấy danh sách yêu cầu thuê địa điểm thành công.");
    }
}

public class CheckSlotAvailabilityQueryHandler : IRequestHandler<CheckSlotAvailabilityQuery, ApiResponse<SlotAvailabilityResultDto>>
{
    private readonly IAppDbContext _context;

    public CheckSlotAvailabilityQueryHandler(IAppDbContext context) => _context = context;

    public async Task<ApiResponse<SlotAvailabilityResultDto>> Handle(CheckSlotAvailabilityQuery request, CancellationToken cancellationToken)
    {
        var startTimeUtc = DateTimeHelper.ToUtc(request.StartTime);
        var endTimeUtc = DateTimeHelper.ToUtc(request.EndTime);

        if (endTimeUtc <= startTimeUtc)
        {
            return ApiResponse<SlotAvailabilityResultDto>.Ok(new SlotAvailabilityResultDto(
                IsAvailable: false,
                Message: "Thời gian kết thúc phải sau thời gian bắt đầu.",
                StartTime: request.StartTime,
                EndTime: request.EndTime
            ));
        }

        var conflict = await _context.VenueBookings
            .AsNoTracking()
            .Where(b => b.VenueId == request.VenueId &&
                        (b.Status == VenueBookingStatus.Confirmed || b.Status == VenueBookingStatus.Pending) &&
                        startTimeUtc < b.EndTime &&
                        endTimeUtc > b.StartTime)
            .FirstOrDefaultAsync(cancellationToken);

        if (conflict != null)
        {
            var startVn = DateTimeHelper.ToVietnamTime(conflict.StartTime);
            var endVn = DateTimeHelper.ToVietnamTime(conflict.EndTime);
            return ApiResponse<SlotAvailabilityResultDto>.Ok(new SlotAvailabilityResultDto(
                IsAvailable: false,
                Message: $"Khung giờ này đã bị trùng với đơn đặt lịch {conflict.BookingCode} ({startVn:dd/MM/yyyy HH:mm} - {endVn:HH:mm}).",
                StartTime: request.StartTime,
                EndTime: request.EndTime,
                ConflictingBookingCode: conflict.BookingCode
            ));
        }

        return ApiResponse<SlotAvailabilityResultDto>.Ok(new SlotAvailabilityResultDto(
            IsAvailable: true,
            Message: "Khung giờ hoàn toàn trống và sẵn sàng để thuê.",
            StartTime: request.StartTime,
            EndTime: request.EndTime
        ));
    }
}
