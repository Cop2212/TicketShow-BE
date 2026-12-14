namespace TicketShow.Application.Features.Admin.DTOs;

public record UserAdminDto(
    Guid Id,
    string Email,
    string FullName,
    string? PhoneNumber,
    bool IsActive,
    DateTime CreatedAt,
    List<string> RoleNames,
    List<Guid> RoleIds
);

public record RoleDto(
    Guid Id,
    string Code,
    string Name,
    string? Description,
    bool IsSystem,
    int UserCount,
    int PermissionCount
);

public record ModulePermissionsDto(
    string Module,
    List<PermissionItemDto> Permissions
);

public record PermissionItemDto(
    Guid Id,
    string Code,
    string Name,
    string? Description
);

public record MenuItemDto(
    Guid Id,
    string Title,
    string RoutePath,
    string Icon,
    Guid? ParentId,
    int SortOrder,
    string? PermissionCode,
    bool IsActive
);
