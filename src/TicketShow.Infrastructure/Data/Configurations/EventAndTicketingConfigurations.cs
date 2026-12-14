using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TicketShow.Domain.Entities;
using TicketShow.Domain.Enums;

namespace TicketShow.Infrastructure.Data.Configurations;

public class EventConfiguration : IEntityTypeConfiguration<Event>
{
    public void Configure(EntityTypeBuilder<Event> entity)
    {
        entity.ToTable("events");
        entity.HasKey(e => e.Id);
        entity.HasIndex(e => e.Slug).IsUnique();
        entity.Property(e => e.Title).IsRequired().HasMaxLength(255);
        entity.Property(e => e.Slug).IsRequired().HasMaxLength(255);
        entity.Property(e => e.VenueName).IsRequired().HasMaxLength(255);

        entity.HasOne(e => e.Organizer)
            .WithMany(u => u.OrganizedEvents)
            .HasForeignKey(e => e.OrganizerId)
            .OnDelete(DeleteBehavior.Restrict);

        entity.HasOne(e => e.Venue)
            .WithMany(v => v.Events)
            .HasForeignKey(e => e.VenueId)
            .OnDelete(DeleteBehavior.SetNull);

        entity.HasOne(e => e.VenueBooking)
            .WithOne(b => b.Event)
            .HasForeignKey<Event>(e => e.VenueBookingId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}

public class TicketTierConfiguration : IEntityTypeConfiguration<TicketTier>
{
    public void Configure(EntityTypeBuilder<TicketTier> entity)
    {
        entity.ToTable("ticket_types");
        entity.HasKey(t => t.Id);
        entity.Property(t => t.Name).IsRequired().HasMaxLength(100);
        entity.Property(t => t.Price).HasPrecision(18, 2);
        entity.Property(t => t.ColorHex).HasMaxLength(20);
        entity.Property(t => t.Version).IsRowVersion();

        entity.HasOne(t => t.Event)
            .WithMany(e => e.TicketTiers)
            .HasForeignKey(t => t.EventId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class SeatConfiguration : IEntityTypeConfiguration<Seat>
{
    public void Configure(EntityTypeBuilder<Seat> entity)
    {
        entity.ToTable("seats");
        entity.HasKey(s => s.Id);
        entity.HasIndex(s => new { s.EventId, s.RowName, s.SeatNumber }).IsUnique();
        entity.HasIndex(s => new { s.EventId, s.Status });
        entity.HasIndex(s => new { s.LockedBySessionId, s.Status })
            .HasFilter("locked_by_session_id IS NOT NULL");
        entity.Property(s => s.RowName).IsRequired().HasMaxLength(10);
        entity.Property(s => s.SeatNumber).IsRequired().HasMaxLength(10);

        entity.HasOne(s => s.Event)
            .WithMany(e => e.Seats)
            .HasForeignKey(s => s.EventId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasOne(s => s.TicketTier)
            .WithMany(t => t.Seats)
            .HasForeignKey(s => s.TicketTierId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    public void Configure(EntityTypeBuilder<Order> entity)
    {
        entity.ToTable("orders");
        entity.HasKey(o => o.Id);
        entity.HasIndex(o => o.OrderCode).IsUnique();
        entity.HasIndex(o => new { o.CustomerId, o.PaymentStatus });
        entity.HasIndex(o => new { o.PaymentStatus, o.ExpiresAt })
            .HasFilter($"payment_status = {(int)PaymentStatus.Pending}");
        entity.Property(o => o.OrderCode).IsRequired().HasMaxLength(50);
        entity.Property(o => o.TotalAmount).HasPrecision(18, 2);
        entity.Property(o => o.CustomerName).IsRequired().HasMaxLength(100);
        entity.Property(o => o.CustomerEmail).IsRequired().HasMaxLength(150);

        entity.HasOne(o => o.Customer)
            .WithMany(u => u.Orders)
            .HasForeignKey(o => o.CustomerId)
            .OnDelete(DeleteBehavior.Restrict);

        entity.HasOne(o => o.Event)
            .WithMany()
            .HasForeignKey(o => o.EventId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public class TicketConfiguration : IEntityTypeConfiguration<Ticket>
{
    public void Configure(EntityTypeBuilder<Ticket> entity)
    {
        entity.ToTable("tickets");
        entity.HasKey(t => t.Id);
        entity.HasIndex(t => t.TicketCode).IsUnique();
        entity.HasIndex(t => new { t.EventId, t.Status });
        entity.HasIndex(t => t.OrderId);
        entity.Property(t => t.TicketCode).IsRequired().HasMaxLength(50);
        entity.Property(t => t.QrCodeSignature).IsRequired();

        entity.HasOne(t => t.Order)
            .WithMany(o => o.Tickets)
            .HasForeignKey(t => t.OrderId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasOne(t => t.Event)
            .WithMany(e => e.Tickets)
            .HasForeignKey(t => t.EventId)
            .OnDelete(DeleteBehavior.Restrict);

        entity.HasOne(t => t.TicketTier)
            .WithMany(tt => tt.Tickets)
            .HasForeignKey(t => t.TicketTierId)
            .OnDelete(DeleteBehavior.Restrict);

        entity.HasOne(t => t.Seat)
            .WithOne(s => s.Ticket)
            .HasForeignKey<Ticket>(t => t.SeatId)
            .OnDelete(DeleteBehavior.SetNull);

        entity.HasOne(t => t.CheckedByStaff)
            .WithMany()
            .HasForeignKey(t => t.CheckedByStaffId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public class CheckInLogConfiguration : IEntityTypeConfiguration<CheckInLog>
{
    public void Configure(EntityTypeBuilder<CheckInLog> entity)
    {
        entity.ToTable("check_in_logs");
        entity.HasKey(c => c.Id);
        entity.HasIndex(c => c.TicketId);

        entity.HasOne(c => c.Ticket)
            .WithMany(t => t.CheckInLogs)
            .HasForeignKey(c => c.TicketId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasOne(c => c.ScannedByUser)
            .WithMany()
            .HasForeignKey(c => c.ScannedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
