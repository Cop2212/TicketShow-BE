using TicketShow.Domain.Entities;

namespace TicketShow.Application.Common.Interfaces;

public interface IJwtTokenGenerator
{
    int TokenExpiryMinutes { get; }
    string GenerateToken(User user, IEnumerable<string>? rbacRoleCodes = null);
    string GenerateRefreshToken();
}

public interface ICurrentUserService
{
    Guid? UserId { get; }
    string? Email { get; }
    string? Role { get; }
    IReadOnlyList<string> Roles { get; }
    bool IsAuthenticated { get; }
    bool IsInRole(string role);
}

public sealed record UserAccessSnapshot(
    Guid UserId,
    bool IsActive,
    IReadOnlySet<string> RoleCodes,
    IReadOnlySet<string> Permissions);

public interface IUserAccessCacheService
{
    Task<UserAccessSnapshot?> GetUserAccessAsync(Guid userId, CancellationToken cancellationToken = default);
    void InvalidateUser(Guid userId);
    Task InvalidateRoleAsync(Guid roleId, CancellationToken cancellationToken = default);
}

public interface IPasswordHasher
{
    string HashPassword(string password);
    bool Verify(string password, string passwordHash);
}
