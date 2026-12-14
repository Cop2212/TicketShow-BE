using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TicketShow.Domain.Entities;

namespace TicketShow.Infrastructure.Data.Configurations;

public class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> entity)
    {
        entity.ToTable("users");
        entity.HasKey(u => u.Id);
        entity.HasIndex(u => u.Email).IsUnique();
        entity.Property(u => u.Email).IsRequired().HasMaxLength(150);
        entity.Property(u => u.FullName).IsRequired().HasMaxLength(100);
        entity.Property(u => u.PhoneNumber).HasMaxLength(20);
    }
}

public class VenueConfiguration : IEntityTypeConfiguration<Venue>
{
    public void Configure(EntityTypeBuilder<Venue> entity)
    {
        entity.ToTable("venues");
        entity.HasKey(v => v.Id);
        entity.HasIndex(v => v.Slug).IsUnique();
        entity.HasIndex(v => v.OwnerId);
        entity.Property(v => v.Name).IsRequired().HasMaxLength(255);
        entity.Property(v => v.Slug).IsRequired().HasMaxLength(255);
        entity.Property(v => v.Address).IsRequired().HasMaxLength(500);
        entity.Property(v => v.City).IsRequired().HasMaxLength(100);
        entity.Property(v => v.MasterLayoutJson).IsRequired();

        entity.HasOne(v => v.Owner)
            .WithMany(u => u.OwnedVenues)
            .HasForeignKey(v => v.OwnerId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public class VenueBookingConfiguration : IEntityTypeConfiguration<VenueBooking>
{
    public void Configure(EntityTypeBuilder<VenueBooking> entity)
    {
        entity.ToTable("venue_bookings");
        entity.HasKey(b => b.Id);
        entity.HasIndex(b => b.BookingCode).IsUnique();
        entity.HasIndex(b => new { b.VenueId, b.StartTime, b.EndTime, b.Status });
        entity.Property(b => b.BookingCode).IsRequired().HasMaxLength(50);
        entity.Property(b => b.PriceQuote).HasPrecision(18, 2);

        entity.HasOne(b => b.Venue)
            .WithMany(v => v.Bookings)
            .HasForeignKey(b => b.VenueId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasOne(b => b.Organizer)
            .WithMany(u => u.VenueBookings)
            .HasForeignKey(b => b.OrganizerId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
