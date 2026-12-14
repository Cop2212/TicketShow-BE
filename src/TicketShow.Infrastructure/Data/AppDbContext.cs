using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Domain.Common;
using TicketShow.Domain.Entities;
using TicketShow.Domain.Enums;

namespace TicketShow.Infrastructure.Data;

public class AppDbContext : DbContext, IAppDbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }

    public DbSet<User> Users => Set<User>();
    public DbSet<Event> Events => Set<Event>();
    public DbSet<TicketTier> TicketTiers => Set<TicketTier>();
    public DbSet<Seat> Seats => Set<Seat>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<Ticket> Tickets => Set<Ticket>();
    public DbSet<CheckInLog> CheckInLogs => Set<CheckInLog>();
    public DbSet<Venue> Venues => Set<Venue>();
    public DbSet<VenueBooking> VenueBookings => Set<VenueBooking>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<Menu> Menus => Set<Menu>();
    public DbSet<RoleMenu> RoleMenus => Set<RoleMenu>();
    public DbSet<UserRoleMapping> UserRoles => Set<UserRoleMapping>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        foreach (var entry in ChangeTracker.Entries<BaseEntity>())
        {
            if (entry.State == EntityState.Added)
            {
                entry.Entity.CreatedAt = DateTime.UtcNow;
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Entity.UpdatedAt = DateTime.UtcNow;
            }
        }
        return base.SaveChangesAsync(cancellationToken);
    }

    public Task<IDbContextTransaction> BeginTransactionAsync(
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken cancellationToken = default)
    {
        return Database.BeginTransactionAsync(isolationLevel, cancellationToken);
    }

    public async Task<bool> TryTransitionOrderStatusAsync(
        Guid orderId,
        PaymentStatus expectedStatus,
        PaymentStatus newStatus,
        CancellationToken cancellationToken = default)
    {
        var updated = await Orders
            .Where(o => o.Id == orderId && o.PaymentStatus == expectedStatus)
            .ExecuteUpdateAsync(
                s => s.SetProperty(o => o.PaymentStatus, newStatus)
                      .SetProperty(o => o.UpdatedAt, DateTime.UtcNow),
                cancellationToken);

        return updated == 1;
    }

    public async Task<bool> TryMarkTicketCheckedInAsync(
        Guid ticketId,
        Guid? staffUserId,
        DateTime checkedInAtUtc,
        CancellationToken cancellationToken = default)
    {
        var updated = await Tickets
            .Where(t => t.Id == ticketId && t.Status == TicketStatus.Valid)
            .ExecuteUpdateAsync(
                s => s.SetProperty(t => t.Status, TicketStatus.CheckedIn)
                      .SetProperty(t => t.CheckedInAt, checkedInAtUtc)
                      .SetProperty(t => t.CheckedByStaffId, staffUserId)
                      .SetProperty(t => t.UpdatedAt, DateTime.UtcNow),
                cancellationToken);

        return updated == 1;
    }

    public async Task<bool> TryAcquireSeatLocksAsync(
        Guid eventId,
        IReadOnlyList<Guid> seatIds,
        Guid userId,
        string orderCode,
        DateTime lockedUntilUtc,
        DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        if (seatIds.Count == 0) return true;

        var updated = await Seats
            .Where(s => s.EventId == eventId
                        && seatIds.Contains(s.Id)
                        && (s.Status == SeatStatus.Available
                            || (s.Status == SeatStatus.Locked
                                && (!s.LockedUntil.HasValue || s.LockedUntil.Value <= nowUtc))))
            .ExecuteUpdateAsync(
                s => s.SetProperty(x => x.Status, SeatStatus.Locked)
                      .SetProperty(x => x.LockedByUserId, userId)
                      .SetProperty(x => x.LockedBySessionId, orderCode)
                      .SetProperty(x => x.LockedUntil, lockedUntilUtc)
                      .SetProperty(x => x.UpdatedAt, nowUtc),
                cancellationToken);

        return updated == seatIds.Count;
    }

    public async Task<bool> TryReserveStandingTierHoldAsync(
        Guid tierId,
        int quantity,
        CancellationToken cancellationToken = default)
    {
        if (quantity <= 0) return true;

        var updated = await TicketTiers
            .Where(t => t.Id == tierId && t.HoldQuantity + t.SoldQuantity + quantity <= t.TotalQuantity)
            .ExecuteUpdateAsync(
                s => s.SetProperty(t => t.HoldQuantity, t => t.HoldQuantity + quantity)
                      .SetProperty(t => t.UpdatedAt, DateTime.UtcNow),
                cancellationToken);

        return updated == 1;
    }

    public async Task<bool> TryCommitStandingTierHoldAsync(
        Guid tierId,
        int quantity,
        CancellationToken cancellationToken = default)
    {
        if (quantity <= 0) return true;

        var updated = await TicketTiers
            .Where(t => t.Id == tierId && t.HoldQuantity >= quantity && t.SoldQuantity + quantity <= t.TotalQuantity)
            .ExecuteUpdateAsync(
                s => s.SetProperty(t => t.HoldQuantity, t => t.HoldQuantity - quantity)
                      .SetProperty(t => t.SoldQuantity, t => t.SoldQuantity + quantity)
                      .SetProperty(t => t.UpdatedAt, DateTime.UtcNow),
                cancellationToken);

        return updated == 1;
    }

    public async Task<bool> TryRevertStandingTierHoldAsync(
        Guid tierId,
        int quantity,
        CancellationToken cancellationToken = default)
    {
        if (quantity <= 0) return true;

        var updated = await TicketTiers
            .Where(t => t.Id == tierId && t.HoldQuantity >= quantity)
            .ExecuteUpdateAsync(
                s => s.SetProperty(t => t.HoldQuantity, t => t.HoldQuantity - quantity)
                      .SetProperty(t => t.UpdatedAt, DateTime.UtcNow),
                cancellationToken);

        return updated == 1;
    }

    public async Task IncrementTierSoldQuantityAsync(
        Guid tierId,
        int quantity,
        CancellationToken cancellationToken = default)
    {
        if (quantity <= 0) return;

        await TicketTiers
            .Where(t => t.Id == tierId)
            .ExecuteUpdateAsync(
                s => s.SetProperty(t => t.SoldQuantity, t => t.SoldQuantity + quantity)
                      .SetProperty(t => t.UpdatedAt, DateTime.UtcNow),
                cancellationToken);
    }
}
