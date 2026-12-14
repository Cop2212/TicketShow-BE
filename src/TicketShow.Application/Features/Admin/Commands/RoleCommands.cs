using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.Admin.DTOs;
using TicketShow.Domain.Entities;

namespace TicketShow.Application.Features.Admin.Commands;

public record CreateRoleCommand(string Code, string Name, string? Description) : IRequest<ApiResponse<RoleDto>>;
public record UpdateRoleCommand(Guid Id, string Name, string? Description) : IRequest<ApiResponse<RoleDto>>;
public record UpdateRolePermissionsCommand(Guid RoleId, List<Guid> PermissionIds) : IRequest<ApiResponse<bool>>;

public class CreateRoleCommandValidator : AbstractValidator<CreateRoleCommand>
{
    public CreateRoleCommandValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(50);
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Description).MaximumLength(255).When(x => !string.IsNullOrWhiteSpace(x.Description));
    }
}

public class UpdateRoleCommandValidator : AbstractValidator<UpdateRoleCommand>
{
    public UpdateRoleCommandValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Description).MaximumLength(255).When(x => !string.IsNullOrWhiteSpace(x.Description));
    }
}

public class CreateRoleCommandHandler : IRequestHandler<CreateRoleCommand, ApiResponse<RoleDto>>
{
    private readonly IAppDbContext _context;
    public CreateRoleCommandHandler(IAppDbContext context) => _context = context;

    public async Task<ApiResponse<RoleDto>> Handle(CreateRoleCommand request, CancellationToken cancellationToken)
    {
        var code = request.Code.Trim().ToUpperInvariant();
        if (await _context.Roles.AnyAsync(r => r.Code == code, cancellationToken))
            throw new AppException($"Mã vai trò '{code}' đã tồn tại trong hệ thống.", 400);

        var role = new Role
        {
            Code = code,
            Name = request.Name.Trim(),
            Description = request.Description?.Trim(),
            IsSystem = false
        };

        _context.Roles.Add(role);
        await _context.SaveChangesAsync(cancellationToken);

        return ApiResponse<RoleDto>.Ok(
            new RoleDto(role.Id, role.Code, role.Name, role.Description, false, 0, 0),
            "Tạo vai trò mới thành công.");
    }
}

public class UpdateRoleCommandHandler : IRequestHandler<UpdateRoleCommand, ApiResponse<RoleDto>>
{
    private readonly IAppDbContext _context;
    public UpdateRoleCommandHandler(IAppDbContext context) => _context = context;

    public async Task<ApiResponse<RoleDto>> Handle(UpdateRoleCommand request, CancellationToken cancellationToken)
    {
        var role = await _context.Roles
            .Include(r => r.UserRoles)
            .Include(r => r.RolePermissions)
            .FirstOrDefaultAsync(r => r.Id == request.Id, cancellationToken);

        if (role == null)
            throw new NotFoundException("Vai trò", request.Id);

        role.Name = request.Name.Trim();
        role.Description = request.Description?.Trim();
        await _context.SaveChangesAsync(cancellationToken);

        return ApiResponse<RoleDto>.Ok(
            new RoleDto(role.Id, role.Code, role.Name, role.Description, role.IsSystem, role.UserRoles.Count, role.RolePermissions.Count),
            "Cập nhật vai trò thành công.");
    }
}

public class UpdateRolePermissionsCommandHandler : IRequestHandler<UpdateRolePermissionsCommand, ApiResponse<bool>>
{
    private readonly IAppDbContext _context;
    private readonly IUserAccessCacheService? _accessCache;

    public UpdateRolePermissionsCommandHandler(IAppDbContext context, IUserAccessCacheService? accessCache = null)
    {
        _context = context;
        _accessCache = accessCache;
    }

    public async Task<ApiResponse<bool>> Handle(UpdateRolePermissionsCommand request, CancellationToken cancellationToken)
    {
        var roleExists = await _context.Roles.AnyAsync(r => r.Id == request.RoleId, cancellationToken);
        if (!roleExists)
            throw new NotFoundException("Vai trò", request.RoleId);

        var distinctPermIds = (request.PermissionIds ?? new List<Guid>()).Distinct().ToList();
        var existingCount = await _context.Permissions.CountAsync(p => distinctPermIds.Contains(p.Id), cancellationToken);
        if (existingCount != distinctPermIds.Count)
            throw new AppException("Danh sách quyền hạn chứa ID không tồn tại.", 400);

        var currentRolePerms = await _context.RolePermissions
            .Where(rp => rp.RoleId == request.RoleId)
            .ToListAsync(cancellationToken);

        _context.RolePermissions.RemoveRange(currentRolePerms);

        foreach (var pId in distinctPermIds)
        {
            _context.RolePermissions.Add(new RolePermission
            {
                RoleId = request.RoleId,
                PermissionId = pId
            });
        }

        await _context.SaveChangesAsync(cancellationToken);
        if (_accessCache != null)
        {
            await _accessCache.InvalidateRoleAsync(request.RoleId, cancellationToken);
        }
        return ApiResponse<bool>.Ok(true, "Cập nhật ma trận phân quyền cho vai trò thành công.");
    }
}
