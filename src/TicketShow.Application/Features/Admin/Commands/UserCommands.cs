using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Domain.Entities;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.Admin.Commands;

public record ToggleUserStatusCommand(Guid UserId, bool IsActive) : IRequest<ApiResponse<bool>>;
public record AssignUserRolesCommand(Guid UserId, List<Guid> RoleIds) : IRequest<ApiResponse<bool>>;

public class ToggleUserStatusCommandHandler : IRequestHandler<ToggleUserStatusCommand, ApiResponse<bool>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly IUserAccessCacheService? _accessCache;

    public ToggleUserStatusCommandHandler(
        IAppDbContext context,
        ICurrentUserService currentUser,
        IUserAccessCacheService? accessCache = null)
    {
        _context = context;
        _currentUser = currentUser;
        _accessCache = accessCache;
    }

    public async Task<ApiResponse<bool>> Handle(ToggleUserStatusCommand request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId.HasValue && _currentUser.UserId.Value == request.UserId && !request.IsActive)
            throw new AppException("Không thể tự khóa tài khoản quản trị đang đăng nhập.", 400);

        var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == request.UserId, cancellationToken);
        if (user == null)
            throw new NotFoundException("Tài khoản người dùng", request.UserId);

        user.IsActive = request.IsActive;
        if (!request.IsActive)
        {
            user.RefreshToken = null;
            user.RefreshTokenExpiryTime = null;
        }
        await _context.SaveChangesAsync(cancellationToken);
        _accessCache?.InvalidateUser(user.Id);

        var msg = request.IsActive ? "Đã mở khóa tài khoản thành công." : "Đã khóa tài khoản thành công.";
        return ApiResponse<bool>.Ok(true, msg);
    }
}

public class AssignUserRolesCommandHandler : IRequestHandler<AssignUserRolesCommand, ApiResponse<bool>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly IUserAccessCacheService? _accessCache;

    public AssignUserRolesCommandHandler(
        IAppDbContext context,
        ICurrentUserService currentUser,
        IUserAccessCacheService? accessCache = null)
    {
        _context = context;
        _currentUser = currentUser;
        _accessCache = accessCache;
    }

    public async Task<ApiResponse<bool>> Handle(AssignUserRolesCommand request, CancellationToken cancellationToken)
    {
        var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == request.UserId, cancellationToken);
        if (user == null)
            throw new NotFoundException("Tài khoản người dùng", request.UserId);

        var distinctRoleIds = (request.RoleIds ?? new List<Guid>()).Distinct().ToList();
        var validRoles = await _context.Roles
            .AsNoTracking()
            .Where(r => distinctRoleIds.Contains(r.Id))
            .Select(r => new { r.Id, r.Code })
            .ToListAsync(cancellationToken);

        if (validRoles.Count != distinctRoleIds.Count)
            throw new AppException("Danh sách vai trò chứa ID không hợp lệ hoặc không tồn tại.", 400);

        var assignedCodes = validRoles.Select(r => r.Code).ToList();
        var hasAdminCode = assignedCodes.Contains("SUPER_ADMIN") || assignedCodes.Contains("ADMIN");
        if (_currentUser.UserId.HasValue &&
            _currentUser.UserId.Value == request.UserId &&
            user.Role == UserRole.Admin &&
            !hasAdminCode)
        {
            throw new AppException("Không thể tự gỡ bỏ vai trò Quản trị viên cấp cao (SUPER_ADMIN) khỏi tài khoản đang đăng nhập.", 400);
        }

        var currentRoles = await _context.UserRoles
            .Where(ur => ur.UserId == request.UserId)
            .ToListAsync(cancellationToken);

        _context.UserRoles.RemoveRange(currentRoles);

        foreach (var roleId in distinctRoleIds)
        {
            _context.UserRoles.Add(new UserRoleMapping
            {
                UserId = request.UserId,
                RoleId = roleId
            });
        }

        if (hasAdminCode)
            user.Role = UserRole.Admin;
        else if (assignedCodes.Contains("ORGANIZER"))
            user.Role = UserRole.Organizer;
        else if (assignedCodes.Contains("VENUE_OWNER"))
            user.Role = UserRole.VenueOwner;
        else if (assignedCodes.Contains("STAFF"))
            user.Role = UserRole.Staff;
        else
            user.Role = UserRole.Customer;

        await _context.SaveChangesAsync(cancellationToken);
        _accessCache?.InvalidateUser(user.Id);
        return ApiResponse<bool>.Ok(true, "Cập nhật vai trò tài khoản thành công.");
    }
}
