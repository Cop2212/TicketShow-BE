using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Domain.Entities;
using TicketShow.Domain.Enums;

namespace TicketShow.Infrastructure.Data.Seeding;

internal static class UserAndRbacSeeder
{
    public static async Task SeedRbacMetadataAsync(AppDbContext context, IPasswordHasher passwordHasher)
    {
        // Đảm bảo tài khoản hệ thống khách vãng lai luôn tồn tại (IsActive = false, mật khẩu ngẫu nhiên)
        await EnsureUserAsync(context, passwordHasher, "guest@ticketshow.vn", Guid.NewGuid().ToString("N"), "Khách Vãng Lai (System)", null, UserRole.Customer, isActive: false);

        var superAdminRole = await EnsureRoleAsync(context, "SUPER_ADMIN", "Quản trị viên cấp cao", "Toàn quyền quản trị tài khoản, vai trò, menu và toàn bộ hệ thống");
        var organizerRole = await EnsureRoleAsync(context, "ORGANIZER", "Ban tổ chức sự kiện", "Quản lý và tạo show diễn, quản lý sơ đồ ghế và theo dõi doanh thu");
        var venueOwnerRole = await EnsureRoleAsync(context, "VENUE_OWNER", "Chủ sở hữu địa điểm", "Quản lý cơ sở mặt bằng, thiết lập sơ đồ ghế chuẩn và phê duyệt yêu cầu thuê");
        var staffRole = await EnsureRoleAsync(context, "STAFF", "Nhân viên soát vé", "Thực hiện soát vé E-ticket tại cổng vào trực tuyến và ngoại tuyến");
        await EnsureRoleAsync(context, "CUSTOMER", "Khách hàng", "Người dùng đặt vé và tham dự các sự kiện");
        await context.SaveChangesAsync();

        var allPermissions = await SeedPermissionsAsync(context);

        await AssignPermissionsAsync(context, superAdminRole.Id, allPermissions.Select(p => p.Id));
        await AssignPermissionsAsync(context, organizerRole.Id, allPermissions
            .Where(p => new[]
            {
                "dashboard.view", "events.view", "events.create", "events.update", "events.close",
                "orders.view", "orders.cancel", "venues.view", "venue_bookings.view", "venue_bookings.create",
                "checkin.scan", "checkin.manifest", "checkin.sync", "checkin.stats"
            }.Contains(p.Code))
            .Select(p => p.Id));
        await AssignPermissionsAsync(context, venueOwnerRole.Id, allPermissions
            .Where(p => new[] { "dashboard.view", "venues.view", "venues.create", "venues.update", "venue_bookings.view", "venue_bookings.respond" }.Contains(p.Code))
            .Select(p => p.Id));
        await AssignPermissionsAsync(context, staffRole.Id, allPermissions
            .Where(p => new[] { "checkin.scan", "checkin.manifest", "checkin.sync", "checkin.stats" }.Contains(p.Code))
            .Select(p => p.Id));

        var allMenus = await SeedMenusAsync(context);

        await AssignMenusAsync(context, superAdminRole.Id, allMenus.Select(m => m.Id));
        await AssignMenusAsync(context, organizerRole.Id, allMenus
            .Where(m => new[] { "/admin", "/admin/events", "/admin/events/create", "/admin/venues", "/admin/venue-bookings", "/admin/orders", "/admin/scanner" }.Contains(m.RoutePath))
            .Select(m => m.Id));
        await AssignMenusAsync(context, venueOwnerRole.Id, allMenus
            .Where(m => new[] { "/admin", "/admin/venues", "/admin/venue-bookings" }.Contains(m.RoutePath))
            .Select(m => m.Id));
        await AssignMenusAsync(context, staffRole.Id, allMenus
            .Where(m => m.RoutePath == "/admin/scanner")
            .Select(m => m.Id));

        await context.SaveChangesAsync();
    }

    public static async Task SeedInitialAdminIfConfiguredAsync(
        AppDbContext context,
        IPasswordHasher passwordHasher,
        IConfiguration configuration,
        ILogger? logger = null)
    {
        var email = configuration["Seed:InitialAdmin:Email"]?.Trim().ToLowerInvariant();
        var password = configuration["Seed:InitialAdmin:Password"];
        var fullName = configuration["Seed:InitialAdmin:FullName"]?.Trim();

        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
            return;

        if (password.Length < 12)
        {
            logger?.LogWarning("Seed:InitialAdmin:Password ngắn hơn 12 ký tự, bỏ qua bootstrap Admin.");
            return;
        }

        var superAdminRole = await context.Roles.FirstOrDefaultAsync(r => r.Code == "SUPER_ADMIN");
        if (superAdminRole == null)
            return;

        var hasAnySuperAdmin = await context.UserRoles.AnyAsync(ur => ur.RoleId == superAdminRole.Id);
        if (hasAnySuperAdmin)
            return;

        var adminUser = await EnsureUserAsync(
            context,
            passwordHasher,
            email,
            password,
            string.IsNullOrWhiteSpace(fullName) ? "Quản Trị Viên Hệ Thống" : fullName,
            null,
            UserRole.Admin);

        await EnsureUserRoleAsync(context, adminUser.Id, superAdminRole.Id);
        await context.SaveChangesAsync();
        logger?.LogInformation("Đã khởi tạo tài khoản SUPER_ADMIN ban đầu ({Email}) từ cấu hình môi trường.", email);
    }

    public static async Task<(User Admin, User Staff, User Organizer, User VenueOwner)> SeedDemoUsersAsync(
        AppDbContext context,
        IPasswordHasher passwordHasher)
    {
        var adminUser = await EnsureUserAsync(context, passwordHasher, "admin@ticketshow.vn", "AdminPassword123@", "Quản Trị Viên Hệ Thống", "0901234567", UserRole.Admin);
        var staffUser = await EnsureUserAsync(context, passwordHasher, "staff@ticketshow.vn", "StaffPassword123@", "Nhân Viên Soát Vé", "0909888999", UserRole.Staff);
        var organizerUser = await EnsureUserAsync(context, passwordHasher, "organizer@ticketshow.vn", "OrganizerPassword123@", "Ban Tổ Chức Show V-Entertainment", "0908777666", UserRole.Organizer);
        var venueOwnerUser = await EnsureUserAsync(context, passwordHasher, "venueowner@ticketshow.vn", "VenueOwnerPassword123@", "Ban Quản Lý Trung Tâm Hội Nghị Quốc Gia", "0903111222", UserRole.VenueOwner);

        return (adminUser, staffUser, organizerUser, venueOwnerUser);
    }

    public static async Task AssignDemoUsersToRolesAsync(
        AppDbContext context,
        User adminUser,
        User staffUser,
        User organizerUser,
        User venueOwnerUser)
    {
        var rolesByCode = await context.Roles.ToDictionaryAsync(r => r.Code);
        if (rolesByCode.TryGetValue("SUPER_ADMIN", out var superAdminRole))
            await EnsureUserRoleAsync(context, adminUser.Id, superAdminRole.Id);
        if (rolesByCode.TryGetValue("STAFF", out var staffRole))
            await EnsureUserRoleAsync(context, staffUser.Id, staffRole.Id);
        if (rolesByCode.TryGetValue("ORGANIZER", out var organizerRole))
            await EnsureUserRoleAsync(context, organizerUser.Id, organizerRole.Id);
        if (rolesByCode.TryGetValue("VENUE_OWNER", out var venueOwnerRole))
            await EnsureUserRoleAsync(context, venueOwnerUser.Id, venueOwnerRole.Id);

        await context.SaveChangesAsync();
    }

    private static async Task<User> EnsureUserAsync(
        AppDbContext context,
        IPasswordHasher passwordHasher,
        string email,
        string password,
        string fullName,
        string? phoneNumber,
        UserRole role,
        bool isActive = true)
    {
        var user = await context.Users.FirstOrDefaultAsync(u => u.Email == email);
        if (user != null) return user;

        user = new User
        {
            Email = email,
            PasswordHash = passwordHasher.HashPassword(password),
            FullName = fullName,
            PhoneNumber = phoneNumber,
            Role = role,
            IsActive = isActive
        };
        context.Users.Add(user);
        await context.SaveChangesAsync();
        return user;
    }

    private static async Task<Role> EnsureRoleAsync(AppDbContext context, string code, string name, string description)
    {
        var role = await context.Roles.FirstOrDefaultAsync(r => r.Code == code);
        if (role != null) return role;

        role = new Role { Code = code, Name = name, Description = description, IsSystem = true };
        context.Roles.Add(role);
        return role;
    }

    private static async Task<List<Permission>> SeedPermissionsAsync(AppDbContext context)
    {
        var definitions = new (string Code, string Name, string Module)[]
        {
            ("dashboard.view", "Xem bảng điều khiển tổng quan", "Dashboard"),
            ("events.view", "Xem danh sách show diễn", "Events"),
            ("events.create", "Tạo sự kiện & sơ đồ ghế mới", "Events"),
            ("events.update", "Chỉnh sửa thông tin sự kiện", "Events"),
            ("events.approve", "Kiểm duyệt và phê duyệt mở bán show diễn", "Events"),
            ("events.close", "Đóng / Mở cổng bán vé show diễn", "Events"),
            ("orders.view", "Xem danh sách đơn đặt vé", "Orders"),
            ("orders.cancel", "Hủy đơn hàng giữ chỗ", "Orders"),
            ("venues.view", "Xem danh sách cơ sở địa điểm", "Venues"),
            ("venues.create", "Đăng ký cơ sở địa điểm mới", "Venues"),
            ("venues.update", "Cập nhật thông tin & layout địa điểm", "Venues"),
            ("venues.approve", "Kiểm duyệt & kích hoạt địa điểm lên sàn", "Venues"),
            ("venue_bookings.view", "Xem danh sách yêu cầu thuê địa điểm", "VenueBookings"),
            ("venue_bookings.create", "Gửi yêu cầu thuê mặt bằng tổ chức show", "VenueBookings"),
            ("venue_bookings.respond", "Phê duyệt hoặc từ chối cho thuê địa điểm", "VenueBookings"),
            ("checkin.scan", "Quét vé trực tiếp tại cổng", "CheckIn"),
            ("checkin.manifest", "Tải danh sách vé chạy Offline", "CheckIn"),
            ("checkin.sync", "Đồng bộ vé ngoại tuyến lên máy chủ", "CheckIn"),
            ("checkin.stats", "Xem thống kê check-in thời gian thực", "CheckIn"),
            ("users.view", "Xem danh sách tài khoản", "Users"),
            ("users.manage", "Khóa/Mở và phân quyền tài khoản", "Users"),
            ("roles.view", "Xem danh mục vai trò", "Roles"),
            ("roles.manage", "Tạo và cấu hình ma trận phân quyền vai trò", "Roles"),
            ("menus.view", "Xem cấu trúc cây menu", "Menus"),
            ("menus.manage", "Tạo và gán menu hiển thị cho vai trò", "Menus")
        };

        var existingMap = await context.Permissions.ToDictionaryAsync(x => x.Code);
        var result = new List<Permission>();

        foreach (var def in definitions)
        {
            if (!existingMap.TryGetValue(def.Code, out var perm))
            {
                perm = new Permission { Code = def.Code, Name = def.Name, Module = def.Module };
                context.Permissions.Add(perm);
            }
            result.Add(perm);
        }

        await context.SaveChangesAsync();
        return result;
    }

    private static async Task<List<Menu>> SeedMenusAsync(AppDbContext context)
    {
        var definitions = new (string Title, string RoutePath, string Icon, int SortOrder, string? PermissionCode)[]
        {
            ("Tổng quan", "/admin", "📊", 1, "dashboard.view"),
            ("Quản lý Show diễn", "/admin/events", "🎪", 2, "events.view"),
            ("Tạo Show diễn mới", "/admin/events/create", "➕", 3, "events.create"),
            ("Địa điểm Tổ chức", "/admin/venues", "🏛️", 4, "venues.view"),
            ("Lịch đặt Địa điểm", "/admin/venue-bookings", "📅", 5, "venue_bookings.view"),
            ("Đơn đặt vé", "/admin/orders", "💳", 6, "orders.view"),
            ("Cổng soát vé QR", "/admin/scanner", "📷", 7, "checkin.scan"),
            ("Quản lý Tài khoản", "/admin/users", "👥", 8, "users.view"),
            ("Vai trò & Phân quyền", "/admin/roles", "🛡️", 9, "roles.view"),
            ("Cấu hình Menu", "/admin/menus", "📑", 10, "menus.view")
        };

        var existingMap = (await context.Menus.ToListAsync())
            .GroupBy(x => x.RoutePath)
            .ToDictionary(g => g.Key, g => g.First());
        var result = new List<Menu>();

        foreach (var def in definitions)
        {
            if (!existingMap.TryGetValue(def.RoutePath, out var menu))
            {
                menu = new Menu
                {
                    Title = def.Title,
                    RoutePath = def.RoutePath,
                    Icon = def.Icon,
                    SortOrder = def.SortOrder,
                    PermissionCode = def.PermissionCode,
                    IsActive = true
                };
                context.Menus.Add(menu);
            }
            result.Add(menu);
        }

        await context.SaveChangesAsync();
        return result;
    }

    private static async Task AssignPermissionsAsync(AppDbContext context, Guid roleId, IEnumerable<Guid> permissionIds)
    {
        var existing = (await context.RolePermissions
            .Where(rp => rp.RoleId == roleId)
            .Select(rp => rp.PermissionId)
            .ToListAsync())
            .ToHashSet();

        foreach (var pid in permissionIds)
        {
            if (!existing.Contains(pid))
            {
                context.RolePermissions.Add(new RolePermission { RoleId = roleId, PermissionId = pid });
            }
        }
    }

    private static async Task AssignMenusAsync(AppDbContext context, Guid roleId, IEnumerable<Guid> menuIds)
    {
        var existing = (await context.RoleMenus
            .Where(rm => rm.RoleId == roleId)
            .Select(rm => rm.MenuId)
            .ToListAsync())
            .ToHashSet();

        foreach (var mid in menuIds)
        {
            if (!existing.Contains(mid))
            {
                context.RoleMenus.Add(new RoleMenu { RoleId = roleId, MenuId = mid });
            }
        }
    }

    private static async Task EnsureUserRoleAsync(AppDbContext context, Guid userId, Guid roleId)
    {
        var exists = await context.UserRoles.AnyAsync(ur => ur.UserId == userId && ur.RoleId == roleId);
        if (!exists)
        {
            context.UserRoles.Add(new UserRoleMapping { UserId = userId, RoleId = roleId });
        }
    }
}
