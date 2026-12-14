using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Domain.Enums;

namespace TicketShow.Infrastructure.Services;

public sealed class UserAccessCacheService : IUserAccessCacheService
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(60);
    private readonly IMemoryCache _cache;
    private readonly IServiceScopeFactory _scopeFactory;

    public UserAccessCacheService(IMemoryCache cache, IServiceScopeFactory scopeFactory)
    {
        _cache = cache;
        _scopeFactory = scopeFactory;
    }

    public async Task<UserAccessSnapshot?> GetUserAccessAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var cacheKey = GetCacheKey(userId);
        if (_cache.TryGetValue(cacheKey, out UserAccessSnapshot? cached))
        {
            return cached;
        }

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

        var user = await context.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new
            {
                u.Id,
                u.IsActive,
                u.Role,
                RoleCodes = u.UserRoles
                    .Where(ur => ur.Role != null)
                    .Select(ur => ur.Role!.Code)
                    .ToList(),
                Permissions = u.UserRoles
                    .Where(ur => ur.Role != null)
                    .SelectMany(ur => ur.Role!.RolePermissions)
                    .Where(rp => rp.Permission != null)
                    .Select(rp => rp.Permission!.Code)
                    .ToList()
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (user == null)
        {
            return null;
        }

        var roleCodes = new HashSet<string>(user.RoleCodes, StringComparer.OrdinalIgnoreCase);
        if (roleCodes.Count == 0)
        {
            roleCodes.Add(user.Role switch
            {
                UserRole.Admin => "SUPER_ADMIN",
                UserRole.VenueOwner => "VENUE_OWNER",
                _ => user.Role.ToString().ToUpperInvariant()
            });
        }

        var permissions = new HashSet<string>(user.Permissions, StringComparer.OrdinalIgnoreCase);
        var snapshot = new UserAccessSnapshot(user.Id, user.IsActive, roleCodes, permissions);

        _cache.Set(cacheKey, snapshot, CacheTtl);
        return snapshot;
    }

    public void InvalidateUser(Guid userId)
    {
        _cache.Remove(GetCacheKey(userId));
    }

    public async Task InvalidateRoleAsync(Guid roleId, CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

        var userIds = await context.UserRoles
            .AsNoTracking()
            .Where(ur => ur.RoleId == roleId)
            .Select(ur => ur.UserId)
            .Distinct()
            .ToListAsync(cancellationToken);

        foreach (var uid in userIds)
        {
            _cache.Remove(GetCacheKey(uid));
        }
    }

    private static string GetCacheKey(Guid userId) => $"user_access:{userId:N}";
}
