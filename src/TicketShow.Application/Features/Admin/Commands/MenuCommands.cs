using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.Admin.DTOs;
using TicketShow.Domain.Entities;

namespace TicketShow.Application.Features.Admin.Commands;

public record CreateMenuCommand(
    string Title,
    string RoutePath,
    string Icon,
    Guid? ParentId,
    int SortOrder,
    string? PermissionCode,
    bool IsActive = true
) : IRequest<ApiResponse<MenuItemDto>>;

public record UpdateMenuCommand(
    Guid Id,
    string Title,
    string RoutePath,
    string Icon,
    int SortOrder,
    string? PermissionCode,
    bool IsActive
) : IRequest<ApiResponse<MenuItemDto>>;

public record UpdateRoleMenusCommand(Guid RoleId, List<Guid> MenuIds) : IRequest<ApiResponse<bool>>;

public class CreateMenuCommandValidator : AbstractValidator<CreateMenuCommand>
{
    public CreateMenuCommandValidator()
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(100);
        RuleFor(x => x.RoutePath).NotEmpty().MaximumLength(150);
        RuleFor(x => x.Icon).MaximumLength(50).When(x => !string.IsNullOrWhiteSpace(x.Icon));
        RuleFor(x => x.PermissionCode).MaximumLength(100).When(x => !string.IsNullOrWhiteSpace(x.PermissionCode));
        RuleFor(x => x.SortOrder).GreaterThanOrEqualTo(0);
    }
}

public class UpdateMenuCommandValidator : AbstractValidator<UpdateMenuCommand>
{
    public UpdateMenuCommandValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Title).NotEmpty().MaximumLength(100);
        RuleFor(x => x.RoutePath).NotEmpty().MaximumLength(150);
        RuleFor(x => x.Icon).MaximumLength(50).When(x => !string.IsNullOrWhiteSpace(x.Icon));
        RuleFor(x => x.PermissionCode).MaximumLength(100).When(x => !string.IsNullOrWhiteSpace(x.PermissionCode));
        RuleFor(x => x.SortOrder).GreaterThanOrEqualTo(0);
    }
}

public class CreateMenuCommandHandler : IRequestHandler<CreateMenuCommand, ApiResponse<MenuItemDto>>
{
    private readonly IAppDbContext _context;
    public CreateMenuCommandHandler(IAppDbContext context) => _context = context;

    public async Task<ApiResponse<MenuItemDto>> Handle(CreateMenuCommand request, CancellationToken cancellationToken)
    {
        if (request.ParentId.HasValue)
        {
            var parentExists = await _context.Menus.AnyAsync(m => m.Id == request.ParentId.Value, cancellationToken);
            if (!parentExists)
                throw new NotFoundException("Mục menu cha", request.ParentId.Value);
        }
        var menu = new Menu
        {
            Title = request.Title.Trim(),
            RoutePath = request.RoutePath.Trim(),
            Icon = string.IsNullOrWhiteSpace(request.Icon) ? "📑" : request.Icon.Trim(),
            ParentId = request.ParentId,
            SortOrder = request.SortOrder,
            PermissionCode = string.IsNullOrWhiteSpace(request.PermissionCode) ? null : request.PermissionCode.Trim(),
            IsActive = request.IsActive
        };

        _context.Menus.Add(menu);
        await _context.SaveChangesAsync(cancellationToken);

        return ApiResponse<MenuItemDto>.Ok(
            new MenuItemDto(menu.Id, menu.Title, menu.RoutePath, menu.Icon, menu.ParentId, menu.SortOrder, menu.PermissionCode, menu.IsActive),
            "Thêm mục menu thành công.");
    }
}

public class UpdateMenuCommandHandler : IRequestHandler<UpdateMenuCommand, ApiResponse<MenuItemDto>>
{
    private readonly IAppDbContext _context;
    public UpdateMenuCommandHandler(IAppDbContext context) => _context = context;

    public async Task<ApiResponse<MenuItemDto>> Handle(UpdateMenuCommand request, CancellationToken cancellationToken)
    {
        var menu = await _context.Menus.FirstOrDefaultAsync(m => m.Id == request.Id, cancellationToken);
        if (menu == null)
            throw new NotFoundException("Mục menu", request.Id);

        menu.Title = request.Title.Trim();
        menu.RoutePath = request.RoutePath.Trim();
        menu.Icon = string.IsNullOrWhiteSpace(request.Icon) ? "📑" : request.Icon.Trim();
        menu.SortOrder = request.SortOrder;
        menu.PermissionCode = string.IsNullOrWhiteSpace(request.PermissionCode) ? null : request.PermissionCode.Trim();
        menu.IsActive = request.IsActive;

        await _context.SaveChangesAsync(cancellationToken);

        return ApiResponse<MenuItemDto>.Ok(
            new MenuItemDto(menu.Id, menu.Title, menu.RoutePath, menu.Icon, menu.ParentId, menu.SortOrder, menu.PermissionCode, menu.IsActive),
            "Cập nhật menu thành công.");
    }
}

public class UpdateRoleMenusCommandHandler : IRequestHandler<UpdateRoleMenusCommand, ApiResponse<bool>>
{
    private readonly IAppDbContext _context;
    public UpdateRoleMenusCommandHandler(IAppDbContext context) => _context = context;

    public async Task<ApiResponse<bool>> Handle(UpdateRoleMenusCommand request, CancellationToken cancellationToken)
    {
        var roleExists = await _context.Roles.AnyAsync(r => r.Id == request.RoleId, cancellationToken);
        if (!roleExists)
            throw new NotFoundException("Vai trò", request.RoleId);

        var distinctMenuIds = (request.MenuIds ?? new List<Guid>()).Distinct().ToList();
        var existingCount = await _context.Menus.CountAsync(m => distinctMenuIds.Contains(m.Id), cancellationToken);
        if (existingCount != distinctMenuIds.Count)
            throw new AppException("Danh sách Menu chứa ID không tồn tại.", 400);

        var currentRoleMenus = await _context.RoleMenus
            .Where(rm => rm.RoleId == request.RoleId)
            .ToListAsync(cancellationToken);

        _context.RoleMenus.RemoveRange(currentRoleMenus);

        foreach (var mId in distinctMenuIds)
        {
            _context.RoleMenus.Add(new RoleMenu
            {
                RoleId = request.RoleId,
                MenuId = mId
            });
        }

        await _context.SaveChangesAsync(cancellationToken);
        return ApiResponse<bool>.Ok(true, "Cập nhật phân quyền menu cho vai trò thành công.");
    }
}
