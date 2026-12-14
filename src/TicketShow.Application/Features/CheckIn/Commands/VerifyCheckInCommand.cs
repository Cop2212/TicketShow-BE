using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Helpers;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.CheckIn.DTOs;
using TicketShow.Domain.Entities;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.CheckIn.Commands;

public record VerifyCheckInCommand(string QrCodeString, Guid? EventId = null) : IRequest<ApiResponse<CheckInResultDto>>;

public class VerifyCheckInCommandHandler : IRequestHandler<VerifyCheckInCommand, ApiResponse<CheckInResultDto>>
{
    private readonly IAppDbContext _context;
    private readonly IQrSignatureService _qrService;
    private readonly ICurrentUserService _currentUser;
    private readonly IUserAccessCacheService? _accessCache;

    public VerifyCheckInCommandHandler(
        IAppDbContext context,
        IQrSignatureService qrService,
        ICurrentUserService currentUser,
        IUserAccessCacheService? accessCache = null)
    {
        _context = context;
        _qrService = qrService;
        _currentUser = currentUser;
        _accessCache = accessCache;
    }

    public async Task<ApiResponse<CheckInResultDto>> Handle(VerifyCheckInCommand request, CancellationToken cancellationToken)
    {
        var access = await UserAccessResolver.ResolveAsync(_currentUser, _accessCache, cancellationToken);
        var userId = access.UserId;

        if (userId.HasValue && !access.IsActive)
        {
            throw new AppException("Tài khoản của bạn đã bị khóa hoặc không có quyền soát vé.", 403);
        }

        var isAdminOrStaff = access.IsAdmin || access.IsStaff || access.HasGlobalScopeFor("checkin.scan");

        if (!isAdminOrStaff && !userId.HasValue)
        {
            throw new AppException("Vui lòng đăng nhập để thực hiện soát vé.", 401);
        }

        if (request.EventId.HasValue && !isAdminOrStaff)
        {
            var selectedEventOwnerId = await _context.Events
                .AsNoTracking()
                .Where(e => e.Id == request.EventId.Value)
                .Select(e => (Guid?)e.OrganizerId)
                .FirstOrDefaultAsync(cancellationToken);

            if (!selectedEventOwnerId.HasValue)
                throw new NotFoundException("Sự kiện", request.EventId.Value);

            if (selectedEventOwnerId.Value != userId!.Value)
                throw new AppException("Bạn không có quyền soát vé cho sự kiện của đơn vị tổ chức khác.", 403);
        }

        if (!_qrService.VerifyQRSignedData(request.QrCodeString))
        {
            return ApiResponse<CheckInResultDto>.Ok(new CheckInResultDto(
                Status: "INVALID",
                Message: "MÃ QR KHÔNG HỢP LỆ (Chữ ký HMAC không khớp hoặc mã đã bị can thiệp)",
                TicketCode: null,
                CustomerName: null,
                TierName: null,
                SeatLabel: null,
                CheckedInAt: null
            ), "Mã QR giả mạo hoặc không hợp lệ.");
        }

        var payload = _qrService.ParseQrPayload(request.QrCodeString);
        if (payload == null)
        {
            return ApiResponse<CheckInResultDto>.Ok(new CheckInResultDto(
                Status: "INVALID",
                Message: "Không thể đọc dữ liệu trong mã QR",
                TicketCode: null,
                CustomerName: null,
                TierName: null,
                SeatLabel: null,
                CheckedInAt: null
            ), "Dữ liệu QR không đúng cấu trúc.");
        }

        var ticket = await _context.Tickets
            .AsNoTracking()
            .Include(t => t.Order)
            .Include(t => t.Seat)
            .Include(t => t.TicketTier)
            .Include(t => t.Event)
            .FirstOrDefaultAsync(t => t.TicketCode == payload.TicketCode, cancellationToken);

        if (ticket == null)
        {
            return ApiResponse<CheckInResultDto>.Ok(new CheckInResultDto(
                Status: "INVALID",
                Message: "Vé không tồn tại trong hệ thống máy chủ",
                TicketCode: payload.TicketCode,
                CustomerName: payload.Email,
                TierName: null,
                SeatLabel: null,
                CheckedInAt: null
            ), "Vé không tồn tại.");
        }

        if (!isAdminOrStaff && ticket.Event != null && ticket.Event.OrganizerId != userId!.Value)
        {
            throw new AppException("Bạn không có quyền soát vé thuộc sự kiện của đơn vị tổ chức khác.", 403);
        }

        var seatLabel = ticket.Seat != null ? $"{ticket.Seat.RowName}{ticket.Seat.SeatNumber}" : "GA";

        if (request.EventId.HasValue && ticket.EventId != request.EventId.Value)
        {
            return ApiResponse<CheckInResultDto>.Ok(new CheckInResultDto(
                Status: "WRONG_EVENT",
                Message: $"VÉ KHÔNG THUỘC SỰ KIỆN NÀY (Vé áp dụng cho: {ticket.Event?.Title})",
                TicketCode: ticket.TicketCode,
                CustomerName: ticket.Order?.CustomerName,
                TierName: ticket.TicketTier?.Name,
                SeatLabel: seatLabel,
                CheckedInAt: null
            ), "Sai sự kiện.");
        }

        if (ticket.Status == TicketStatus.Cancelled)
        {
            return ApiResponse<CheckInResultDto>.Ok(new CheckInResultDto(
                Status: "INVALID",
                Message: "VÉ ĐÃ BỊ HỦY — Không thể sử dụng để qua cổng!",
                TicketCode: ticket.TicketCode,
                CustomerName: ticket.Order?.CustomerName,
                TierName: ticket.TicketTier?.Name,
                SeatLabel: seatLabel,
                CheckedInAt: null
            ), "Vé đã bị hủy.");
        }

        var nowUtc = DateTime.UtcNow;
        var marked = await _context.TryMarkTicketCheckedInAsync(ticket.Id, userId, nowUtc, cancellationToken);

        if (!marked)
        {
            var latest = await _context.Tickets
                .AsNoTracking()
                .Where(t => t.Id == ticket.Id)
                .Select(t => new { t.CheckedInAt })
                .FirstOrDefaultAsync(cancellationToken);

            var checkedInAt = latest?.CheckedInAt ?? ticket.CheckedInAt;
            var checkedInVn = checkedInAt.HasValue ? DateTimeHelper.ToVietnamTime(checkedInAt.Value) : (DateTime?)null;

            _context.CheckInLogs.Add(new CheckInLog
            {
                TicketId = ticket.Id,
                ScannedByUserId = userId,
                Status = CheckInStatus.AlreadyUsed,
                Message = "Phát hiện quét lại vé đã sử dụng trước đó.",
                ScannedAt = nowUtc
            });
            await _context.SaveChangesAsync(cancellationToken);

            return ApiResponse<CheckInResultDto>.Ok(new CheckInResultDto(
                Status: "ALREADY_USED",
                Message: $"CẢNH BÁO GIAN LẬN: Vé này đã được check-in lúc {checkedInVn:HH:mm:ss dd/MM/yyyy}!",
                TicketCode: ticket.TicketCode,
                CustomerName: ticket.Order?.CustomerName,
                TierName: ticket.TicketTier?.Name,
                SeatLabel: seatLabel,
                CheckedInAt: checkedInAt
            ), "Vé đã sử dụng trước đó.");
        }

        _context.CheckInLogs.Add(new CheckInLog
        {
            TicketId = ticket.Id,
            ScannedByUserId = userId,
            Status = CheckInStatus.Success,
            Message = "Soát vé thành công.",
            ScannedAt = nowUtc
        });

        await _context.SaveChangesAsync(cancellationToken);

        return ApiResponse<CheckInResultDto>.Ok(new CheckInResultDto(
            Status: "SUCCESS",
            Message: "VÉ HỢP LỆ - Cho phép qua cổng!",
            TicketCode: ticket.TicketCode,
            CustomerName: ticket.Order?.CustomerName,
            TierName: ticket.TicketTier?.Name,
            SeatLabel: seatLabel,
            CheckedInAt: nowUtc
        ), "Soát vé thành công.");
    }
}
