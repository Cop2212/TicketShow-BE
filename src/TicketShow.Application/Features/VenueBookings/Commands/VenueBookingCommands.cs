using System.Data;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Helpers;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.VenueBookings.DTOs;
using TicketShow.Domain.Entities;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.VenueBookings.Commands;

public record RequestVenueBookingCommand : IRequest<ApiResponse<VenueBookingSummaryDto>>
{
    public Guid VenueId { get; init; }
    public DateTime StartTime { get; init; }
    public DateTime EndTime { get; init; }
    public decimal PriceQuote { get; init; }
    public string? Note { get; init; }
}

public class RequestVenueBookingCommandValidator : AbstractValidator<RequestVenueBookingCommand>
{
    public RequestVenueBookingCommandValidator()
    {
        RuleFor(x => x.VenueId).NotEmpty().WithMessage("Địa điểm không được để trống.");
        RuleFor(x => x.StartTime)
            .Must(dt => DateTimeHelper.ToUtc(dt) > DateTime.UtcNow)
            .WithMessage("Thời gian bắt đầu thuê phải ở tương lai.");
        RuleFor(x => x.EndTime).GreaterThan(x => x.StartTime).WithMessage("Thời gian kết thúc phải lớn hơn thời gian bắt đầu.");
        RuleFor(x => x.PriceQuote).GreaterThanOrEqualTo(0).WithMessage("Giá đề xuất không hợp lệ.");
    }
}

public record RespondVenueBookingCommand(
    Guid BookingId,
    bool Accept,
    string? Reason = null
) : IRequest<ApiResponse<VenueBookingSummaryDto>>;

public class RequestVenueBookingCommandHandler : IRequestHandler<RequestVenueBookingCommand, ApiResponse<VenueBookingSummaryDto>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUser;

    public RequestVenueBookingCommandHandler(IAppDbContext context, ICurrentUserService currentUser)
    {
        _context = context;
        _currentUser = currentUser;
    }

    public async Task<ApiResponse<VenueBookingSummaryDto>> Handle(RequestVenueBookingCommand request, CancellationToken cancellationToken)
    {
        var organizerId = _currentUser.UserId
            ?? throw new AppException("Vui lòng đăng nhập để gửi yêu cầu thuê địa điểm.", 401);

        var venue = await _context.Venues.FirstOrDefaultAsync(v => v.Id == request.VenueId, cancellationToken);
        if (venue == null)
            throw new NotFoundException("Địa điểm", request.VenueId);

        if (venue.Status != VenueStatus.Approved)
            throw new AppException("Địa điểm này chưa được phê duyệt hoặc đang tạm dừng cho thuê.", 400);

        var startTimeUtc = DateTimeHelper.ToUtc(request.StartTime);
        var endTimeUtc = DateTimeHelper.ToUtc(request.EndTime);

        var booking = new VenueBooking
        {
            VenueId = request.VenueId,
            OrganizerId = organizerId,
            BookingCode = CodeGenerator.GenerateBookingCode(),
            StartTime = startTimeUtc,
            EndTime = endTimeUtc,
            PriceQuote = request.PriceQuote,
            Note = request.Note?.Trim(),
            Status = VenueBookingStatus.Pending
        };

        using (var transaction = await _context.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken))
        {
            try
            {
                var conflict = await _context.VenueBookings
                    .AnyAsync(b => b.VenueId == request.VenueId &&
                                   (b.Status == VenueBookingStatus.Confirmed || b.Status == VenueBookingStatus.Pending) &&
                                   startTimeUtc < b.EndTime &&
                                   endTimeUtc > b.StartTime,
                              cancellationToken);

                if (conflict)
                {
                    throw new AppException("Rất tiếc! Khung giờ bạn chọn đã có đơn đặt giữ chỗ hoặc đã được xác nhận cho show khác.", 409);
                }

                _context.VenueBookings.Add(booking);
                await _context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        }

        return await VenueBookingProjectionHelper.GetBookingSummaryAsync(_context, booking.Id, cancellationToken);
    }
}

public class RespondVenueBookingCommandHandler : IRequestHandler<RespondVenueBookingCommand, ApiResponse<VenueBookingSummaryDto>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly IUserAccessCacheService? _accessCache;

    public RespondVenueBookingCommandHandler(
        IAppDbContext context,
        ICurrentUserService currentUser,
        IUserAccessCacheService? accessCache = null)
    {
        _context = context;
        _currentUser = currentUser;
        _accessCache = accessCache;
    }

    public async Task<ApiResponse<VenueBookingSummaryDto>> Handle(RespondVenueBookingCommand request, CancellationToken cancellationToken)
    {
        var access = await UserAccessResolver.ResolveAsync(_currentUser, _accessCache, cancellationToken);
        Guid? currentUserId = access.UserId;
        if (!currentUserId.HasValue)
            throw new AppException("Vui lòng đăng nhập để phản hồi yêu cầu thuê địa điểm.", 401);
        if (!access.IsActive)
            throw new AppException("Tài khoản đã bị khóa hoặc không có quyền phản hồi yêu cầu thuê địa điểm.", 403);

        var isAdmin = access.IsAdmin;

        using (var transaction = await _context.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken))
        {
            try
            {
                var booking = await _context.VenueBookings
                    .Include(b => b.Venue)
                    .FirstOrDefaultAsync(b => b.Id == request.BookingId, cancellationToken);

                if (booking == null)
                    throw new NotFoundException("Yêu cầu thuê địa điểm", request.BookingId);

                if (!isAdmin && (booking.Venue == null || booking.Venue.OwnerId != currentUserId!.Value))
                    throw new AppException("Bạn không có quyền phê duyệt yêu cầu thuê cho địa điểm của chủ sở hữu khác.", 403);

                if (booking.Status != VenueBookingStatus.Pending)
                    throw new AppException("Yêu cầu này đã được xử lý trước đó.", 400);

                if (request.Accept)
                {
                    var hasConfirmedOverlap = await _context.VenueBookings
                        .AnyAsync(b => b.Id != booking.Id &&
                                       b.VenueId == booking.VenueId &&
                                       b.Status == VenueBookingStatus.Confirmed &&
                                       booking.StartTime < b.EndTime &&
                                       booking.EndTime > b.StartTime,
                                  cancellationToken);

                    if (hasConfirmedOverlap)
                        throw new AppException("Khung giờ này đã có đơn đặt thuê khác được xác nhận trước đó.", 409);

                    booking.Status = VenueBookingStatus.Confirmed;
                    booking.RejectionReason = null;

                    var overlappingPending = await _context.VenueBookings
                        .Where(b => b.Id != booking.Id &&
                                    b.VenueId == booking.VenueId &&
                                    b.Status == VenueBookingStatus.Pending &&
                                    booking.StartTime < b.EndTime &&
                                    booking.EndTime > b.StartTime)
                        .ToListAsync(cancellationToken);

                    foreach (var other in overlappingPending)
                    {
                        other.Status = VenueBookingStatus.Rejected;
                        other.RejectionReason = $"Tự động từ chối do địa điểm đã xác nhận cho đơn {booking.BookingCode}.";
                    }
                }
                else
                {
                    booking.Status = VenueBookingStatus.Rejected;
                    booking.RejectionReason = string.IsNullOrWhiteSpace(request.Reason)
                        ? "Chủ địa điểm từ chối yêu cầu."
                        : request.Reason.Trim();
                }

                await _context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        }

        return await VenueBookingProjectionHelper.GetBookingSummaryAsync(_context, request.BookingId, cancellationToken);
    }
}

internal static class VenueBookingProjectionHelper
{
    public static async Task<ApiResponse<VenueBookingSummaryDto>> GetBookingSummaryAsync(
        IAppDbContext context,
        Guid bookingId,
        CancellationToken cancellationToken)
    {
        var b = await context.VenueBookings
            .Include(x => x.Venue)
            .Include(x => x.Organizer)
            .Include(x => x.Event)
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == bookingId, cancellationToken);

        if (b == null)
            throw new NotFoundException("Yêu cầu thuê địa điểm", bookingId);

        var dto = new VenueBookingSummaryDto(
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
        );

        return ApiResponse<VenueBookingSummaryDto>.Ok(dto, "Xử lý yêu cầu thuê địa điểm thành công.");
    }
}
