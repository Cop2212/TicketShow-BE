using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Helpers;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.Auth.DTOs;
using TicketShow.Domain.Entities;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.Auth.Commands.Register;

public record RegisterCommand : IRequest<ApiResponse<AuthResultDto>>
{
    public string Email { get; init; } = string.Empty;
    public string Password { get; init; } = string.Empty;
    public string FullName { get; init; } = string.Empty;
    public string? PhoneNumber { get; init; }
    public UserRole Role { get; init; } = UserRole.Customer;
}

public class RegisterCommandValidator : AbstractValidator<RegisterCommand>
{
    public RegisterCommandValidator()
    {
        RuleFor(v => v.Email)
            .NotEmpty().WithMessage("Email không được để trống.")
            .EmailAddress().WithMessage("Định dạng email không hợp lệ.")
            .MaximumLength(150).WithMessage("Email không vượt quá 150 ký tự.");

        RuleFor(v => v.Password)
            .NotEmpty().WithMessage("Mật khẩu không được để trống.")
            .MinimumLength(6).WithMessage("Mật khẩu phải có ít nhất 6 ký tự.");

        RuleFor(v => v.FullName)
            .NotEmpty().WithMessage("Họ và tên không được để trống.")
            .MaximumLength(100).WithMessage("Họ và tên không vượt quá 100 ký tự.");

        RuleFor(v => v.PhoneNumber)
            .MaximumLength(20).WithMessage("Số điện thoại không vượt quá 20 ký tự.")
            .When(v => !string.IsNullOrWhiteSpace(v.PhoneNumber));
    }
}

public class RegisterCommandHandler : IRequestHandler<RegisterCommand, ApiResponse<AuthResultDto>>
{
    private readonly IAppDbContext _context;
    private readonly IJwtTokenGenerator _jwtTokenGenerator;
    private readonly IPasswordHasher _passwordHasher;

    public RegisterCommandHandler(
        IAppDbContext context,
        IJwtTokenGenerator jwtTokenGenerator,
        IPasswordHasher passwordHasher)
    {
        _context = context;
        _jwtTokenGenerator = jwtTokenGenerator;
        _passwordHasher = passwordHasher;
    }

    public async Task<ApiResponse<AuthResultDto>> Handle(RegisterCommand request, CancellationToken cancellationToken)
    {
        var allowedSelfAssignRoles = new[] { UserRole.Customer, UserRole.Organizer, UserRole.VenueOwner };
        if (!allowedSelfAssignRoles.Contains(request.Role))
        {
            throw new AppException("Không thể tự đăng ký vai trò Quản trị viên hoặc Nhân viên soát vé.", 403);
        }

        var normalizedEmail = request.Email.Trim().ToLower();
        var existingUser = await _context.Users
            .AnyAsync(u => u.Email.ToLower() == normalizedEmail, cancellationToken);

        if (existingUser)
        {
            throw new AppException("Email này đã được đăng ký trong hệ thống.", 400);
        }

        var passwordHash = _passwordHasher.HashPassword(request.Password);

        var user = new User
        {
            Email = normalizedEmail,
            PasswordHash = passwordHash,
            FullName = request.FullName.Trim(),
            PhoneNumber = request.PhoneNumber?.Trim(),
            Role = request.Role,
            IsActive = true
        };

        var refreshToken = _jwtTokenGenerator.GenerateRefreshToken();
        user.RefreshToken = TokenHashHelper.ComputeSha256Hex(refreshToken);
        user.RefreshTokenExpiryTime = DateTime.UtcNow.AddDays(7);

        _context.Users.Add(user);

        var roleCode = request.Role switch
        {
            UserRole.Organizer => "ORGANIZER",
            UserRole.VenueOwner => "VENUE_OWNER",
            _ => "CUSTOMER"
        };

        var rbacRole = await _context.Roles.FirstOrDefaultAsync(r => r.Code == roleCode, cancellationToken);
        if (rbacRole != null)
        {
            _context.UserRoles.Add(new UserRoleMapping
            {
                UserId = user.Id,
                RoleId = rbacRole.Id
            });
        }

        await _context.SaveChangesAsync(cancellationToken);

        var accessToken = _jwtTokenGenerator.GenerateToken(user, new[] { roleCode });

        var result = new AuthResultDto
        {
            UserId = user.Id,
            Email = user.Email,
            FullName = user.FullName,
            Role = user.Role,
            AccessToken = accessToken,
            RefreshToken = refreshToken,
            ExpiresAt = DateTime.UtcNow.AddMinutes(_jwtTokenGenerator.TokenExpiryMinutes)
        };

        return ApiResponse<AuthResultDto>.Ok(result, "Đăng ký tài khoản thành công.");
    }
}
