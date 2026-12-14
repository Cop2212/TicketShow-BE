using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using TicketShow.Domain.Entities;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Common.Interfaces;

public interface IAppDbContext
{
    DatabaseFacade Database { get; }
    DbSet<User> Users { get; }
    DbSet<Event> Events { get; }
    DbSet<TicketTier> TicketTiers { get; }
    DbSet<Seat> Seats { get; }
    DbSet<Order> Orders { get; }
    DbSet<Ticket> Tickets { get; }
    DbSet<CheckInLog> CheckInLogs { get; }
    DbSet<Venue> Venues { get; }
    DbSet<VenueBooking> VenueBookings { get; }
    DbSet<Role> Roles { get; }
    DbSet<Permission> Permissions { get; }
    DbSet<RolePermission> RolePermissions { get; }
    DbSet<Menu> Menus { get; }
    DbSet<RoleMenu> RoleMenus { get; }
    DbSet<UserRoleMapping> UserRoles { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
    Task<IDbContextTransaction> BeginTransactionAsync(IsolationLevel isolationLevel = IsolationLevel.ReadCommitted, CancellationToken cancellationToken = default);
    Task<bool> TryTransitionOrderStatusAsync(Guid orderId, PaymentStatus expectedStatus, PaymentStatus newStatus, CancellationToken cancellationToken = default);
    Task<bool> TryMarkTicketCheckedInAsync(Guid ticketId, Guid? staffUserId, DateTime checkedInAtUtc, CancellationToken cancellationToken = default);
    Task<bool> TryAcquireSeatLocksAsync(Guid eventId, IReadOnlyList<Guid> seatIds, Guid userId, string orderCode, DateTime lockedUntilUtc, DateTime nowUtc, CancellationToken cancellationToken = default);
    Task<bool> TryReserveStandingTierHoldAsync(Guid tierId, int quantity, CancellationToken cancellationToken = default);
    Task<bool> TryCommitStandingTierHoldAsync(Guid tierId, int quantity, CancellationToken cancellationToken = default);
    Task<bool> TryRevertStandingTierHoldAsync(Guid tierId, int quantity, CancellationToken cancellationToken = default);
    Task IncrementTierSoldQuantityAsync(Guid tierId, int quantity, CancellationToken cancellationToken = default);
}
