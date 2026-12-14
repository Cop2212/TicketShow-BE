using Microsoft.EntityFrameworkCore;
using TicketShow.Domain.Entities;
using TicketShow.Domain.Enums;

namespace TicketShow.Infrastructure.Data.Seeding;

internal static class SampleCatalogSeeder
{
    public static async Task SeedSampleVenueAndEventAsync(AppDbContext context, User organizerUser, User venueOwnerUser)
    {
        var sampleVenue = await context.Venues.FirstOrDefaultAsync(v => v.Slug == "trung-tam-hoi-nghi-quoc-gia");
        if (sampleVenue == null)
        {
            sampleVenue = new Venue
            {
                OwnerId = venueOwnerUser.Id,
                Name = "Trung tâm Hội nghị Quốc gia Hà Nội",
                Slug = "trung-tam-hoi-nghi-quoc-gia",
                Description = "Hội trường lớn tiêu chuẩn quốc tế, trang thiết bị âm thanh ánh sáng hiện đại bậc nhất Việt Nam.",
                Address = "Đại lộ Thăng Long, Mễ Trì, Nam Từ Liêm",
                City = "Hà Nội",
                ImageUrl = "https://images.unsplash.com/photo-1540575467063-178a50c2df87?w=1200&auto=format&fit=crop&q=80",
                VenueType = VenueType.SeatedOnly,
                SeatedCapacity = 60,
                StandingCapacity = 0,
                TotalCapacity = 60,
                Status = VenueStatus.Approved,
                MasterLayoutJson = """{"rows":["A","B","C","D","E","F"],"seatsPerRow":10,"zones":[{"name":"VIP Zone","rows":["A","B"],"colorHex":"#00f0ff"},{"name":"Standard Zone","rows":["C","D","E","F"],"colorHex":"#0284c7"}]}"""
            };
            context.Venues.Add(sampleVenue);
            await context.SaveChangesAsync();
        }

        var sampleBooking = await context.VenueBookings.FirstOrDefaultAsync(b => b.VenueId == sampleVenue.Id);
        if (sampleBooking == null)
        {
            var now = DateTime.UtcNow;
            sampleBooking = new VenueBooking
            {
                VenueId = sampleVenue.Id,
                OrganizerId = organizerUser.Id,
                BookingCode = "VBK-20261031-0001",
                StartTime = now.AddDays(15),
                EndTime = now.AddDays(15).AddHours(4),
                PriceQuote = 50000000,
                Note = "Thuê địa điểm cho Live Concert Hà Nội - Những Bản Tình Ca Mùa Thu 2026",
                Status = VenueBookingStatus.Confirmed
            };
            context.VenueBookings.Add(sampleBooking);
            await context.SaveChangesAsync();
        }

        if (!await context.Events.AnyAsync())
        {
            var now = DateTime.UtcNow;
            var sampleEvent = new Event
            {
                OrganizerId = organizerUser.Id,
                VenueId = sampleVenue.Id,
                VenueBookingId = sampleBooking.Id,
                IsSeated = true,
                Title = "Live Concert Hà Nội - Những Bản Tình Ca Mùa Thu 2026",
                Slug = "live-concert-ha-noi-2026",
                Description = "Đêm nhạc đặc biệt quy tụ dàn nghệ sĩ hàng đầu Việt Nam. Trải nghiệm âm thanh vòm đỉnh cao và không gian trình diễn hiện đại bậc nhất.",
                BannerUrl = "https://images.unsplash.com/photo-1470225620780-dba8ba36b745?w=1200&auto=format&fit=crop&q=80",
                VenueName = sampleVenue.Name,
                VenueAddress = $"{sampleVenue.Address}, {sampleVenue.City}",
                StartTime = now.AddDays(15),
                EndTime = now.AddDays(15).AddHours(3),
                SalesStartTime = now.AddDays(-1),
                SalesEndTime = now.AddDays(14),
                Status = EventStatus.Published
            };

            context.Events.Add(sampleEvent);
            await context.SaveChangesAsync();

            sampleBooking.EventId = sampleEvent.Id;
            await context.SaveChangesAsync();

            var vipTier = new TicketTier
            {
                EventId = sampleEvent.Id,
                Name = "VIP Zone",
                Price = 1500000,
                TotalQuantity = 20,
                SoldQuantity = 2,
                ColorHex = "#00f0ff"
            };

            var standardTier = new TicketTier
            {
                EventId = sampleEvent.Id,
                Name = "Standard Zone",
                Price = 800000,
                TotalQuantity = 40,
                SoldQuantity = 0,
                ColorHex = "#0284c7"
            };

            context.TicketTiers.AddRange(vipTier, standardTier);
            await context.SaveChangesAsync();

            var soldSeats = new List<Seat>();
            var rows = new[] { "A", "B", "C", "D", "E", "F" };
            for (int r = 0; r < rows.Length; r++)
            {
                var rowName = rows[r];
                var tier = (r < 2) ? vipTier : standardTier;

                for (int s = 1; s <= 10; s++)
                {
                    var seatNumber = s.ToString("D2");
                    var isSold = (rowName == "A" && seatNumber == "05") || (rowName == "B" && seatNumber == "06");
                    var seatEntity = new Seat
                    {
                        EventId = sampleEvent.Id,
                        TicketTierId = tier.Id,
                        RowName = rowName,
                        SeatNumber = seatNumber,
                        Status = isSold ? SeatStatus.Sold : SeatStatus.Available
                    };

                    if (isSold)
                    {
                        soldSeats.Add(seatEntity);
                    }

                    context.Seats.Add(seatEntity);
                }
            }

            await context.SaveChangesAsync();

            var sampleCustomer = await context.Users.FirstOrDefaultAsync(u => u.Email == "guest@ticketshow.vn")
                                 ?? organizerUser;

            var sampleOrder = new Order
            {
                OrderCode = "ORD-SAMPLE-202601",
                EventId = sampleEvent.Id,
                CustomerId = sampleCustomer.Id,
                CustomerName = "Khách Hàng Mẫu",
                CustomerEmail = "demo.customer@ticketshow.vn",
                TotalAmount = 3000000,
                PaymentStatus = PaymentStatus.Paid,
                PaymentGateway = "QRPAY_SEED",
                TransactionId = "SEED-TXN-0001",
                ExpiresAt = now.AddMinutes(5)
            };
            context.Orders.Add(sampleOrder);
            await context.SaveChangesAsync();

            int ticketIdx = 1;
            foreach (var soldSeat in soldSeats)
            {
                context.Tickets.Add(new Ticket
                {
                    OrderId = sampleOrder.Id,
                    EventId = sampleEvent.Id,
                    TicketTierId = soldSeat.TicketTierId,
                    SeatId = soldSeat.Id,
                    TicketCode = $"TICK-SEED-000{ticketIdx++}",
                    QrCodeSignature = $"SEED-SIG-{soldSeat.RowName}{soldSeat.SeatNumber}",
                    Status = TicketStatus.Valid
                });
            }

            await context.SaveChangesAsync();
        }
    }
}
