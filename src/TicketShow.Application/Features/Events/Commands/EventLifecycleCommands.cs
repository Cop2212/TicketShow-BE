using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Helpers;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.Events.Commands;

public record SubmitEventForApprovalCommand(Guid EventId) : IRequest<ApiResponse<bool>>;

public record ApproveEventCommand(Guid EventId, bool Approved, string? Reason = null) : IRequest<ApiResponse<bool>>;

public record CloseEventSalesCommand(Guid EventId) : IRequest<ApiResponse<bool>>;

public class SubmitEventForApprovalCommandHandler : IRequestHandler<SubmitEventForApprovalCommand, ApiResponse<bool>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly IUserAccessCacheService? _accessCache;

    public SubmitEventForApprovalCommandHandler(
        IAppDbContext context,
        ICurrentUserService currentUser,
        IUserAccessCacheService? accessCache = null)
    {
        _context = context;
        _currentUser = currentUser;
        _accessCache = accessCache;
    }

    public async Task<ApiResponse<bool>> Handle(SubmitEventForApprovalCommand request, CancellationToken cancellationToken)
    {
        var ev = await _context.Events
            .Include(e => e.TicketTiers)
            .FirstOrDefaultAsync(e => e.Id == request.EventId, cancellationToken);

        if (ev == null)
            throw new NotFoundException("Sự kiện", request.EventId);

        var access = await UserAccessResolver.ResolveAsync(_currentUser, _accessCache, cancellationToken);
        if (!access.UserId.HasValue)
            throw new AppException("Vui lòng đăng nhập để gửi duyệt show diễn.", 401);
        if (!access.IsActive)
            throw new AppException("Tài khoản đã bị khóa hoặc không có quyền gửi duyệt show diễn.", 403);

        if (!access.IsAdmin && ev.OrganizerId != access.UserId.Value)
            throw new AppException("Bạn không có quyền gửi duyệt show diễn của đơn vị tổ chức khác.", 403);

        if (ev.Status != EventStatus.Draft)
            throw new AppException("Chỉ có thể gửi duyệt sự kiện đang ở trạng thái Bản nháp (Draft).", 400);

        if (ev.TicketTiers.Count == 0)
            throw new AppException("Sự kiện phải có ít nhất 1 hạng vé trước khi gửi phê duyệt.", 400);

        ev.Status = EventStatus.PendingApproval;
        await _context.SaveChangesAsync(cancellationToken);

        return ApiResponse<bool>.Ok(true, "Đã gửi yêu cầu phê duyệt show diễn lên Ban quản trị sàn.");
    }
}

public class ApproveEventCommandHandler : IRequestHandler<ApproveEventCommand, ApiResponse<bool>>
{
    private readonly IAppDbContext _context;
    private readonly IAiCatalogCacheService? _aiCatalogCache;

    public ApproveEventCommandHandler(IAppDbContext context, IAiCatalogCacheService? aiCatalogCache = null)
    {
        _context = context;
        _aiCatalogCache = aiCatalogCache;
    }

    public async Task<ApiResponse<bool>> Handle(ApproveEventCommand request, CancellationToken cancellationToken)
    {
        var ev = await _context.Events.FirstOrDefaultAsync(e => e.Id == request.EventId, cancellationToken);
        if (ev == null)
            throw new NotFoundException("Sự kiện", request.EventId);

        if (ev.Status != EventStatus.PendingApproval)
            throw new AppException("Chỉ có thể kiểm duyệt sự kiện đang ở trạng thái Chờ duyệt (PendingApproval).", 400);

        ev.Status = request.Approved ? EventStatus.Published : EventStatus.Draft;
        await _context.SaveChangesAsync(cancellationToken);
        _aiCatalogCache?.Invalidate();

        var msg = request.Approved
            ? "Phê duyệt show diễn thành công. Show đã chính thức xuất hiện trên Trang chủ để mở bán vé!"
            : $"Đã từ chối duyệt show diễn. Lý do: {request.Reason ?? "Cần bổ sung thông tin"}";

        return ApiResponse<bool>.Ok(true, msg);
    }
}

public class CloseEventSalesCommandHandler : IRequestHandler<CloseEventSalesCommand, ApiResponse<bool>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly IUserAccessCacheService? _accessCache;
    private readonly IAiCatalogCacheService? _aiCatalogCache;

    public CloseEventSalesCommandHandler(
        IAppDbContext context,
        ICurrentUserService currentUser,
        IUserAccessCacheService? accessCache = null,
        IAiCatalogCacheService? aiCatalogCache = null)
    {
        _context = context;
        _currentUser = currentUser;
        _accessCache = accessCache;
        _aiCatalogCache = aiCatalogCache;
    }

    public async Task<ApiResponse<bool>> Handle(CloseEventSalesCommand request, CancellationToken cancellationToken)
    {
        var ev = await _context.Events.FirstOrDefaultAsync(e => e.Id == request.EventId, cancellationToken);
        if (ev == null)
            throw new NotFoundException("Sự kiện", request.EventId);

        var access = await UserAccessResolver.ResolveAsync(_currentUser, _accessCache, cancellationToken);
        if (!access.UserId.HasValue)
            throw new AppException("Vui lòng đăng nhập để đóng cổng bán vé.", 401);
        if (!access.IsActive)
            throw new AppException("Tài khoản đã bị khóa hoặc không có quyền đóng cổng bán vé.", 403);

        if (!access.IsAdmin && ev.OrganizerId != access.UserId.Value)
            throw new AppException("Bạn không có quyền đóng cổng bán vé cho show diễn của đơn vị tổ chức khác.", 403);

        if (ev.Status != EventStatus.Published)
            throw new AppException("Chỉ có thể đóng cổng bán vé cho sự kiện đang mở bán (Published).", 400);

        ev.Status = EventStatus.Closed;
        await _context.SaveChangesAsync(cancellationToken);
        _aiCatalogCache?.Invalidate();

        return ApiResponse<bool>.Ok(true, "Đã đóng cổng bán vé cho sự kiện này.");
    }
}
