using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.Admin.DTOs;

namespace TicketShow.Application.Features.Admin.Queries;

public record GetUsersQuery(string? Search = null, string? RoleCode = null) : IRequest<ApiResponse<List<UserAdminDto>>>;
public record GetRolesQuery : IRequest<ApiResponse<List<RoleDto>>>;
public record GetPermissionsQuery : IRequest<ApiResponse<List<ModulePermissionsDto>>>;
public record GetRolePermissionsQuery(Guid RoleId) : IRequest<ApiResponse<List<Guid>>>;
public record GetMenusQuery : IRequest<ApiResponse<List<MenuItemDto>>>;
public record GetRoleMenusQuery(Guid RoleId) : IRequest<ApiResponse<List<Guid>>>;

public class GetUsersQueryHandler : IRequestHandler<GetUsersQuery, ApiResponse<List<UserAdminDto>>>
{
    private readonly IAppDbContext _context;
    public GetUsersQueryHandler(IAppDbContext context) => _context = context;

    public async Task<ApiResponse<List<UserAdminDto>>> Handle(GetUsersQuery request, CancellationToken cancellationToken)
    {
        var query = _context.Users.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var s = request.Search.Trim().ToLower();
            query = query.Where(u => u.Email.ToLower().Contains(s) ||
                                     u.FullName.ToLower().Contains(s) ||
                                     (u.PhoneNumber != null && u.PhoneNumber.Contains(s)));
        }

        if (!string.IsNullOrWhiteSpace(request.RoleCode))
        {
            query = query.Where(u => u.UserRoles.Any(ur => ur.Role != null && ur.Role.Code == request.RoleCode));
        }

        var users = await query
            .OrderByDescending(u => u.CreatedAt)
            .Select(u => new UserAdminDto(
                u.Id,
                u.Email,
                u.FullName,
                u.PhoneNumber,
                u.IsActive,
                u.CreatedAt,
                u.UserRoles.Where(ur => ur.Role != null).Select(ur => ur.Role!.Name).ToList(),
                u.UserRoles.Where(ur => ur.Role != null).Select(ur => ur.RoleId).ToList()
            ))
            .ToListAsync(cancellationToken);

        return ApiResponse<List<UserAdminDto>>.Ok(users, "Lấy danh sách người dùng thành công.");
    }
}

public class GetRolesQueryHandler : IRequestHandler<GetRolesQuery, ApiResponse<List<RoleDto>>>
{
    private readonly IAppDbContext _context;
    public GetRolesQueryHandler(IAppDbContext context) => _context = context;

    public async Task<ApiResponse<List<RoleDto>>> Handle(GetRolesQuery request, CancellationToken cancellationToken)
    {
        var roles = await _context.Roles
            .AsNoTracking()
            .OrderBy(r => r.IsSystem ? 0 : 1)
            .ThenBy(r => r.Name)
            .Select(r => new RoleDto(
                r.Id,
                r.Code,
                r.Name,
                r.Description,
                r.IsSystem,
                r.UserRoles.Count,
                r.RolePermissions.Count
            ))
            .ToListAsync(cancellationToken);

        return ApiResponse<List<RoleDto>>.Ok(roles, "Lấy danh sách vai trò thành công.");
    }
}

public class GetPermissionsQueryHandler : IRequestHandler<GetPermissionsQuery, ApiResponse<List<ModulePermissionsDto>>>
{
    private readonly IAppDbContext _context;
    public GetPermissionsQueryHandler(IAppDbContext context) => _context = context;

    public async Task<ApiResponse<List<ModulePermissionsDto>>> Handle(GetPermissionsQuery request, CancellationToken cancellationToken)
    {
        var permissions = await _context.Permissions
            .AsNoTracking()
            .OrderBy(p => p.Module)
            .ThenBy(p => p.Code)
            .ToListAsync(cancellationToken);

        var grouped = permissions
            .GroupBy(p => p.Module)
            .Select(g => new ModulePermissionsDto(
                Module: g.Key,
                Permissions: g.Select(p => new PermissionItemDto(p.Id, p.Code, p.Name, p.Description)).ToList()
            ))
            .ToList();

        return ApiResponse<List<ModulePermissionsDto>>.Ok(grouped, "Lấy danh mục phân quyền thành công.");
    }
}

public class GetRolePermissionsQueryHandler : IRequestHandler<GetRolePermissionsQuery, ApiResponse<List<Guid>>>
{
    private readonly IAppDbContext _context;
    public GetRolePermissionsQueryHandler(IAppDbContext context) => _context = context;

    public async Task<ApiResponse<List<Guid>>> Handle(GetRolePermissionsQuery request, CancellationToken cancellationToken)
    {
        var permissionIds = await _context.RolePermissions
            .AsNoTracking()
            .Where(rp => rp.RoleId == request.RoleId)
            .Select(rp => rp.PermissionId)
            .ToListAsync(cancellationToken);

        return ApiResponse<List<Guid>>.Ok(permissionIds, "Lấy quyền của vai trò thành công.");
    }
}

public class GetMenusQueryHandler : IRequestHandler<GetMenusQuery, ApiResponse<List<MenuItemDto>>>
{
    private readonly IAppDbContext _context;
    public GetMenusQueryHandler(IAppDbContext context) => _context = context;

    public async Task<ApiResponse<List<MenuItemDto>>> Handle(GetMenusQuery request, CancellationToken cancellationToken)
    {
        var menus = await _context.Menus
            .AsNoTracking()
            .OrderBy(m => m.SortOrder)
            .ThenBy(m => m.Title)
            .Select(m => new MenuItemDto(
                m.Id,
                m.Title,
                m.RoutePath,
                m.Icon,
                m.ParentId,
                m.SortOrder,
                m.PermissionCode,
                m.IsActive
            ))
            .ToListAsync(cancellationToken);

        return ApiResponse<List<MenuItemDto>>.Ok(menus, "Lấy danh mục menu thành công.");
    }
}

public class GetRoleMenusQueryHandler : IRequestHandler<GetRoleMenusQuery, ApiResponse<List<Guid>>>
{
    private readonly IAppDbContext _context;
    public GetRoleMenusQueryHandler(IAppDbContext context) => _context = context;

    public async Task<ApiResponse<List<Guid>>> Handle(GetRoleMenusQuery request, CancellationToken cancellationToken)
    {
        var menuIds = await _context.RoleMenus
            .AsNoTracking()
            .Where(rm => rm.RoleId == request.RoleId)
            .Select(rm => rm.MenuId)
            .ToListAsync(cancellationToken);

        return ApiResponse<List<Guid>>.Ok(menuIds, "Lấy danh mục menu của vai trò thành công.");
    }
}
