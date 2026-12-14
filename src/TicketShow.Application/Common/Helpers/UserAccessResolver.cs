using TicketShow.Application.Common.Interfaces;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Common.Helpers;

public sealed record EffectiveUserAccess(
    Guid? UserId,
    bool IsActive,
    bool IsAdmin,
    bool IsOrganizer,
    bool IsVenueOwner,
    bool IsStaff,
    IReadOnlySet<string> RoleCodes,
    IReadOnlySet<string> Permissions)
{
    private static readonly IReadOnlySet<string> EmptySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public static EffectiveUserAccess Anonymous { get; } = new(
        UserId: null,
        IsActive: false,
        IsAdmin: false,
        IsOrganizer: false,
        IsVenueOwner: false,
        IsStaff: false,
        RoleCodes: EmptySet,
        Permissions: EmptySet);

    public bool HasPermission(string code) =>
        IsActive && (IsAdmin || Permissions.Contains(code));

    /// <summary>
    /// Cho phép Admin/SuperAdmin hoặc custom role (không phải ORGANIZER / VENUE_OWNER)
    /// sở hữu mã quyền tương ứng truy cập phạm vi toàn sàn.
    /// </summary>
    public bool HasGlobalScopeFor(string permissionCode) =>
        IsActive && (IsAdmin || (!IsOrganizer && !IsVenueOwner && Permissions.Contains(permissionCode)));
}

public static class UserAccessResolver
{
    public static async Task<EffectiveUserAccess> ResolveAsync(
        ICurrentUserService currentUser,
        IUserAccessCacheService? accessCache,
        CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId;
        if (!userId.HasValue)
        {
            return EffectiveUserAccess.Anonymous;
        }

        if (accessCache != null)
        {
            var snapshot = await accessCache.GetUserAccessAsync(userId.Value, cancellationToken);
            if (snapshot == null || !snapshot.IsActive)
            {
                return new EffectiveUserAccess(
                    UserId: userId,
                    IsActive: false,
                    IsAdmin: false,
                    IsOrganizer: false,
                    IsVenueOwner: false,
                    IsStaff: false,
                    RoleCodes: new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                    Permissions: new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            }

            var isAdmin = snapshot.RoleCodes.Contains("SUPER_ADMIN") || snapshot.RoleCodes.Contains("ADMIN");
            var isOrganizer = snapshot.RoleCodes.Contains("ORGANIZER");
            var isVenueOwner = snapshot.RoleCodes.Contains("VENUE_OWNER");
            var isStaff = snapshot.RoleCodes.Contains("STAFF");

            return new EffectiveUserAccess(
                UserId: userId,
                IsActive: true,
                IsAdmin: isAdmin,
                IsOrganizer: isOrganizer,
                IsVenueOwner: isVenueOwner,
                IsStaff: isStaff,
                RoleCodes: snapshot.RoleCodes,
                Permissions: snapshot.Permissions);
        }

        // Fallback cho các unit test cũ không truyền IUserAccessCacheService
        var fallbackAdmin = currentUser.IsInRole(UserRole.Admin.ToString());
        var fallbackOrganizer = currentUser.IsInRole(UserRole.Organizer.ToString());
        var fallbackVenueOwner = currentUser.IsInRole(UserRole.VenueOwner.ToString());
        var fallbackStaff = currentUser.IsInRole(UserRole.Staff.ToString());

        var roleCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var permissions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (fallbackAdmin)
        {
            roleCodes.Add("SUPER_ADMIN");
        }
        if (fallbackOrganizer)
        {
            roleCodes.Add("ORGANIZER");
            permissions.UnionWith(new[]
            {
                "dashboard.view", "events.view", "events.create", "events.update", "events.close",
                "orders.view", "orders.cancel", "venues.view", "venue_bookings.view", "venue_bookings.create",
                "checkin.scan", "checkin.manifest", "checkin.sync", "checkin.stats"
            });
        }
        if (fallbackVenueOwner)
        {
            roleCodes.Add("VENUE_OWNER");
            permissions.UnionWith(new[]
            {
                "dashboard.view", "venues.view", "venues.create", "venues.update",
                "venue_bookings.view", "venue_bookings.respond"
            });
        }
        if (fallbackStaff)
        {
            roleCodes.Add("STAFF");
            permissions.UnionWith(new[]
            {
                "checkin.scan", "checkin.manifest", "checkin.sync", "checkin.stats"
            });
        }

        return new EffectiveUserAccess(
            UserId: userId,
            IsActive: true,
            IsAdmin: fallbackAdmin,
            IsOrganizer: fallbackOrganizer,
            IsVenueOwner: fallbackVenueOwner,
            IsStaff: fallbackStaff,
            RoleCodes: roleCodes,
            Permissions: permissions);
    }
}
