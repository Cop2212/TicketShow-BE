using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Infrastructure.Data.Seeding;

namespace TicketShow.Infrastructure.Data;

public static class DatabaseSeeder
{
    /// <summary>
    /// Khởi tạo metadata RBAC cốt lõi (Roles, Permissions, Menus, Guest system user) an toàn cho mọi môi trường.
    /// </summary>
    public static Task SeedRbacMetadataAsync(AppDbContext context, IPasswordHasher passwordHasher)
        => UserAndRbacSeeder.SeedRbacMetadataAsync(context, passwordHasher);

    /// <summary>
    /// Khởi tạo tài khoản Admin đầu tiên trên Production từ cấu hình Seed:InitialAdmin:Email + Password (>= 12 ký tự)
    /// khi chưa có tài khoản SUPER_ADMIN nào.
    /// </summary>
    public static Task SeedInitialAdminIfConfiguredAsync(
        AppDbContext context,
        IPasswordHasher passwordHasher,
        IConfiguration configuration,
        ILogger? logger = null)
        => UserAndRbacSeeder.SeedInitialAdminIfConfiguredAsync(context, passwordHasher, configuration, logger);

    /// <summary>
    /// Khởi tạo 4 tài khoản demo & danh mục địa điểm/show mẫu — CHỈ dùng cho Development hoặc khi cấu hình tường minh Database:SeedDemoData=true.
    /// </summary>
    public static async Task SeedDemoDataAsync(AppDbContext context, IPasswordHasher passwordHasher)
    {
        await UserAndRbacSeeder.SeedRbacMetadataAsync(context, passwordHasher);
        var (adminUser, staffUser, organizerUser, venueOwnerUser) = await UserAndRbacSeeder.SeedDemoUsersAsync(context, passwordHasher);
        await UserAndRbacSeeder.AssignDemoUsersToRolesAsync(context, adminUser, staffUser, organizerUser, venueOwnerUser);
        await SampleCatalogSeeder.SeedSampleVenueAndEventAsync(context, organizerUser, venueOwnerUser);
    }

    public static Task SeedAsync(AppDbContext context, IPasswordHasher passwordHasher)
        => SeedDemoDataAsync(context, passwordHasher);
}
