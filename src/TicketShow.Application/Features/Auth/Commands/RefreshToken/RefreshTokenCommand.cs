using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Helpers;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.Auth.DTOs;

namespace TicketShow.Application.Features.Auth.Commands.RefreshToken;

public record RefreshTokenCommand(string RefreshToken) : IRequest<ApiResponse<AuthResultDto>>;
public record LogoutCommand : IRequest<ApiResponse<bool>>;

public class RefreshTokenCommandValidator : AbstractValidator<RefreshTokenCommand>
{
    public RefreshTokenCommandValidator()
    {
        RuleFor(x => x.RefreshToken).NotEmpty().WithMessage("Refresh token không được để trống.");
    }
}

public class RefreshTokenCommandHandler : IRequestHandler<RefreshTokenCommand, ApiResponse<AuthResultDto>>
{
    private readonly IAppDbContext _context;
    private readonly IJwtTokenGenerator _jwtTokenGenerator;

    public RefreshTokenCommandHandler(IAppDbContext context, IJwtTokenGenerator jwtTokenGenerator)
    {
        _context = context;
        _jwtTokenGenerator = jwtTokenGenerator;
    }

    public async Task<ApiResponse<AuthResultDto>> Handle(RefreshTokenCommand request, CancellationToken cancellationToken)
    {
        var hashedToken = TokenHashHelper.ComputeSha256Hex(request.RefreshToken.Trim());
        var user = await _context.Users
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.RefreshToken == hashedToken, cancellationToken);

        if (user == null || !user.RefreshTokenExpiryTime.HasValue || user.RefreshTokenExpiryTime.Value <= DateTime.UtcNow)
        {
            throw new AppException("Phiên đăng nhập đã hết hạn hoặc Refresh Token không hợp lệ.", 401);
        }

        if (!user.IsActive)
        {
            user.RefreshToken = null;
            user.RefreshTokenExpiryTime = null;
            await _context.SaveChangesAsync(cancellationToken);
            throw new AppException("Tài khoản của bạn đã bị khóa.", 403);
        }

        var newRefreshToken = _jwtTokenGenerator.GenerateRefreshToken();
        user.RefreshToken = TokenHashHelper.ComputeSha256Hex(newRefreshToken);
        user.RefreshTokenExpiryTime = DateTime.UtcNow.AddDays(7);
        await _context.SaveChangesAsync(cancellationToken);

        var rbacRoleCodes = user.UserRoles
            .Where(ur => ur.Role != null)
            .Select(ur => ur.Role!.Code)
            .ToList();

        var accessToken = _jwtTokenGenerator.GenerateToken(user, rbacRoleCodes);

        var result = new AuthResultDto
        {
            UserId = user.Id,
            Email = user.Email,
            FullName = user.FullName,
            Role = user.Role,
            AccessToken = accessToken,
            RefreshToken = newRefreshToken,
            ExpiresAt = DateTime.UtcNow.AddMinutes(_jwtTokenGenerator.TokenExpiryMinutes)
        };

        return ApiResponse<AuthResultDto>.Ok(result, "Làm mới phiên đăng nhập thành công.");
    }
}

public class LogoutCommandHandler : IRequestHandler<LogoutCommand, ApiResponse<bool>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly IUserAccessCacheService? _accessCache;

    public LogoutCommandHandler(
        IAppDbContext context,
        ICurrentUserService currentUser,
        IUserAccessCacheService? accessCache = null)
    {
        _context = context;
        _currentUser = currentUser;
        _accessCache = accessCache;
    }

    public async Task<ApiResponse<bool>> Handle(LogoutCommand request, CancellationToken cancellationToken)
    {
        if (!_currentUser.UserId.HasValue)
        {
            return ApiResponse<bool>.Ok(true, "Đã đăng xuất.");
        }

        var userId = _currentUser.UserId.Value;
        var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user != null)
        {
            user.RefreshToken = null;
            user.RefreshTokenExpiryTime = null;
            await _context.SaveChangesAsync(cancellationToken);
        }

        _accessCache?.InvalidateUser(userId);
        return ApiResponse<bool>.Ok(true, "Đã đăng xuất thành công.");
    }
}
