using System.Data;
using System.Text.Json;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Common.Services;
using TicketShow.Application.Features.Events.Commands;
using TicketShow.Application.Features.Events.DTOs;
using TicketShow.Application.Features.Events.Queries;
using TicketShow.Application.Features.Orders.Commands;
using TicketShow.Application.Features.Orders.DTOs;
using TicketShow.Application.Features.Payments.Commands;
using TicketShow.Domain.Entities;
using TicketShow.Domain.Enums;
using TicketShow.Infrastructure.Services;
using Xunit;

namespace TicketShow.UnitTests;

public class ReservationAndPaymentTests
{
    private readonly QrSignatureService _qrService;

    public ReservationAndPaymentTests()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                { "QrCode:SecretKey", "IndustrialTestSecretKeyForTicketShowUnitTests2026!" }
            })
            .Build();
        _qrService = new QrSignatureService(config);
    }

    private static Mock<ICurrentUserService> MockUser(Guid? userId, params UserRole[] roles)
    {
        var roleSet = roles.Select(r => r.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var mock = new Mock<ICurrentUserService>();
        mock.Setup(u => u.UserId).Returns(userId);
        mock.Setup(u => u.IsAuthenticated).Returns(userId.HasValue);
        mock.Setup(u => u.Role).Returns(roles.Length > 0 ? roles[0].ToString() : null);
        mock.Setup(u => u.IsInRole(It.IsAny<string>())).Returns((string role) => roleSet.Contains(role));
        return mock;
    }

    private static (Mock<IAppDbContext> Db, Mock<IDbContextTransaction> Tx) CreateDb(
        List<User>? users = null,
        List<Event>? events = null,
        List<TicketTier>? tiers = null,
        List<Seat>? seats = null,
        List<Order>? orders = null,
        List<Ticket>? tickets = null,
        List<Venue>? venues = null,
        List<VenueBooking>? bookings = null)
    {
        var db = new Mock<IAppDbContext>();
        db.Setup(x => x.Users).Returns(AsyncQueryHelper.CreateMockDbSet(users ?? new List<User>()).Object);
        db.Setup(x => x.Events).Returns(AsyncQueryHelper.CreateMockDbSet(events ?? new List<Event>()).Object);
        db.Setup(x => x.TicketTiers).Returns(AsyncQueryHelper.CreateMockDbSet(tiers ?? new List<TicketTier>()).Object);
        db.Setup(x => x.Seats).Returns(AsyncQueryHelper.CreateMockDbSet(seats ?? new List<Seat>()).Object);
        db.Setup(x => x.Orders).Returns(AsyncQueryHelper.CreateMockDbSet(orders ?? new List<Order>()).Object);
        db.Setup(x => x.Tickets).Returns(AsyncQueryHelper.CreateMockDbSet(tickets ?? new List<Ticket>()).Object);
        db.Setup(x => x.Venues).Returns(AsyncQueryHelper.CreateMockDbSet(venues ?? new List<Venue>()).Object);
        db.Setup(x => x.VenueBookings).Returns(AsyncQueryHelper.CreateMockDbSet(bookings ?? new List<VenueBooking>()).Object);
        db.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var tx = new Mock<IDbContextTransaction>();
        tx.Setup(t => t.CommitAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        tx.Setup(t => t.RollbackAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        db.Setup(x => x.BeginTransactionAsync(It.IsAny<IsolationLevel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tx.Object);

        return (db, tx);
    }

    [Fact]
    public async Task CancelReservation_EventOrganizerOwningShow_CanCancel_OtherOrganizerGets403()
    {
        var myOrgId = Guid.NewGuid();
        var otherOrgId = Guid.NewGuid();
        var ev = new Event { Id = Guid.NewGuid(), Title = "Show", OrganizerId = myOrgId };
        var order = new Order
        {
            Id = Guid.NewGuid(),
            OrderCode = "ORD-ORG-CANCEL",
            CustomerId = Guid.NewGuid(),
            CustomerEmail = "buyer@test.vn",
            PaymentStatus = PaymentStatus.Pending,
            EventId = ev.Id,
            Event = ev,
            Tickets = new List<Ticket>()
        };

        var (db, _) = CreateDb(orders: new List<Order> { order });
        db.Setup(x => x.TryTransitionOrderStatusAsync(order.Id, PaymentStatus.Pending, PaymentStatus.Failed, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var standingMock = new Mock<IStandingHoldService>();
        standingMock.Setup(s => s.RevertStandingHoldsAsync(It.IsAny<Order>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<TicketTier>());

        // Other organizer -> 403
        var otherHandler = new CancelReservationCommandHandler(
            db.Object, Mock.Of<ILockService>(), Mock.Of<ISeatHubService>(), standingMock.Object,
            MockUser(otherOrgId, UserRole.Organizer).Object, _qrService, Mock.Of<ILogger<CancelReservationCommandHandler>>());

        var ex = await Assert.ThrowsAsync<AppException>(() =>
            otherHandler.Handle(new CancelReservationCommand("ORD-ORG-CANCEL"), CancellationToken.None));
        ex.StatusCode.Should().Be(403);

        // Owning organizer -> succeeds
        var ownerHandler = new CancelReservationCommandHandler(
            db.Object, Mock.Of<ILockService>(), Mock.Of<ISeatHubService>(), standingMock.Object,
            MockUser(myOrgId, UserRole.Organizer).Object, _qrService, Mock.Of<ILogger<CancelReservationCommandHandler>>());

        var res = await ownerHandler.Handle(new CancelReservationCommand("ORD-ORG-CANCEL"), CancellationToken.None);
        res.Success.Should().BeTrue();
        res.Data.Should().BeTrue();
    }

    [Fact]
    public async Task ReserveSeats_WhenDbAtomicLockFails_ShouldRollback409AndReleaseRedisLock()
    {
        var eventId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var tierId = Guid.NewGuid();
        var seatId = Guid.NewGuid();

        var tier = new TicketTier { Id = tierId, EventId = eventId, Name = "VIP", Price = 1000000m, TotalQuantity = 10, IsStanding = false };
        var seat = new Seat { Id = seatId, EventId = eventId, TicketTierId = tierId, TicketTier = tier, RowName = "A", SeatNumber = "01", Status = SeatStatus.Available };
        var ev = new Event
        {
            Id = eventId,
            Title = "Concert",
            Status = EventStatus.Published,
            TicketingMode = TicketingMode.SeatedOnly,
            SalesStartTime = DateTime.UtcNow.AddDays(-1),
            SalesEndTime = DateTime.UtcNow.AddDays(1),
            TicketTiers = new List<TicketTier> { tier }
        };

        var (db, tx) = CreateDb(events: new List<Event> { ev }, tiers: new List<TicketTier> { tier }, seats: new List<Seat> { seat }, orders: new List<Order>());
        db.Setup(x => x.TryAcquireSeatLocksAsync(eventId, It.IsAny<IReadOnlyList<Guid>>(), customerId, It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var lockMock = new Mock<ILockService>();
        lockMock.Setup(l => l.LockSeatAsync(eventId, seatId, It.IsAny<string>(), It.IsAny<TimeSpan?>())).ReturnsAsync(true);
        lockMock.Setup(l => l.ReleaseSeatLockAsync(eventId, seatId, It.IsAny<string>())).ReturnsAsync(true);

        var handler = new ReserveSeatsCommandHandler(
            db.Object,
            MockUser(customerId, UserRole.Customer).Object,
            lockMock.Object,
            Mock.Of<ISeatHubService>(),
            Mock.Of<IStandingHoldService>(),
            _qrService,
            Mock.Of<ILogger<ReserveSeatsCommandHandler>>());

        var ex = await Assert.ThrowsAsync<AppException>(() => handler.Handle(new ReserveSeatsCommand
        {
            EventId = eventId,
            SeatIds = new List<Guid> { seatId },
            CustomerName = "Buyer",
            CustomerEmail = "buyer@test.vn"
        }, CancellationToken.None));

        ex.StatusCode.Should().Be(409);
        tx.Verify(t => t.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
        lockMock.Verify(l => l.ReleaseSeatLockAsync(eventId, seatId, It.IsAny<string>()), Times.Once);
    }

    [Fact]
    public async Task ReserveSeats_ReclaimingExpiredSeatFromOldOrder_MustFailOldOrderAndReleaseSiblingSeat()
    {
        var eventId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var tierId = Guid.NewGuid();
        var seat1Id = Guid.NewGuid();
        var seat2Id = Guid.NewGuid();

        var tier = new TicketTier { Id = tierId, EventId = eventId, Name = "VIP", Price = 500000m, TotalQuantity = 10, IsStanding = false };
        var oldOrder = new Order
        {
            Id = Guid.NewGuid(),
            OrderCode = "ORD-OLD-EXP",
            EventId = eventId,
            PaymentStatus = PaymentStatus.Pending,
            ExpiresAt = DateTime.UtcNow.AddMinutes(-2)
        };
        var seat1 = new Seat
        {
            Id = seat1Id,
            EventId = eventId,
            TicketTierId = tierId,
            TicketTier = tier,
            RowName = "A",
            SeatNumber = "01",
            Status = SeatStatus.Locked,
            LockedUntil = DateTime.UtcNow.AddMinutes(-2),
            LockedBySessionId = "ORD-OLD-EXP"
        };
        var seat2Sibling = new Seat
        {
            Id = seat2Id,
            EventId = eventId,
            TicketTierId = tierId,
            TicketTier = tier,
            RowName = "A",
            SeatNumber = "02",
            Status = SeatStatus.Locked,
            LockedUntil = DateTime.UtcNow.AddMinutes(-2),
            LockedBySessionId = "ORD-OLD-EXP"
        };
        var ev = new Event
        {
            Id = eventId,
            Title = "Concert",
            Status = EventStatus.Published,
            TicketingMode = TicketingMode.SeatedOnly,
            SalesStartTime = DateTime.UtcNow.AddDays(-1),
            SalesEndTime = DateTime.UtcNow.AddDays(1),
            TicketTiers = new List<TicketTier> { tier }
        };

        var orders = new List<Order> { oldOrder };
        var (db, _) = CreateDb(events: new List<Event> { ev }, tiers: new List<TicketTier> { tier }, seats: new List<Seat> { seat1, seat2Sibling }, orders: orders);
        db.Setup(x => x.TryTransitionOrderStatusAsync(oldOrder.Id, PaymentStatus.Pending, PaymentStatus.Failed, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        db.Setup(x => x.TryAcquireSeatLocksAsync(eventId, It.IsAny<IReadOnlyList<Guid>>(), customerId, It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var lockMock = new Mock<ILockService>();
        lockMock.Setup(l => l.LockSeatAsync(eventId, seat1Id, It.IsAny<string>(), It.IsAny<TimeSpan?>())).ReturnsAsync(true);
        var hubMock = new Mock<ISeatHubService>();
        var standingMock = new Mock<IStandingHoldService>();
        standingMock.Setup(s => s.RevertStandingHoldsAsync(oldOrder, It.IsAny<CancellationToken>())).ReturnsAsync(new List<TicketTier>());

        var handler = new ReserveSeatsCommandHandler(
            db.Object, MockUser(customerId, UserRole.Customer).Object, lockMock.Object,
            hubMock.Object, standingMock.Object, _qrService, Mock.Of<ILogger<ReserveSeatsCommandHandler>>());

        var res = await handler.Handle(new ReserveSeatsCommand
        {
            EventId = eventId,
            SeatIds = new List<Guid> { seat1Id },
            CustomerName = "New Buyer",
            CustomerEmail = "new@test.vn"
        }, CancellationToken.None);

        res.Success.Should().BeTrue();
        seat2Sibling.Status.Should().Be(SeatStatus.Available, "ghế anh em của đơn cũ phải được giải phóng để tránh kẹt vĩnh viễn");
        seat2Sibling.LockedBySessionId.Should().BeNull();
        seat2Sibling.LockedByUserId.Should().BeNull();
        lockMock.Verify(l => l.ReleaseSeatLockAsync(eventId, seat2Id, "ORD-OLD-EXP"), Times.Once, "phải lưu OwnerCode trước khi xóa LockedBySessionId để gỡ đúng khóa Redis");
        hubMock.Verify(h => h.NotifySeatsReleasedAsync(eventId, It.Is<IEnumerable<Guid>>(ids => ids.Contains(seat2Id)), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task PaymentWebhook_HybridOrderMissingSeatedSeats_MustRejectWith409AndRollback()
    {
        var eventId = Guid.NewGuid();
        var standingTierId = Guid.NewGuid();
        var standingTier = new TicketTier { Id = standingTierId, EventId = eventId, Name = "Fanzone", Price = 500000m, TotalQuantity = 100, HoldQuantity = 1, IsStanding = true };
        var order = new Order
        {
            Id = Guid.NewGuid(),
            OrderCode = "ORD-HYBRID-PARTIAL",
            EventId = eventId,
            CustomerId = Guid.NewGuid(),
            CustomerEmail = "buyer@test.vn",
            TotalAmount = 1500000m, // 1M seat + 500k standing, seat was reclaimed elsewhere!
            PaymentStatus = PaymentStatus.Pending,
            ReservedItemsJson = JsonSerializer.Serialize(new List<StandingHoldSnapshot>
            {
                new(standingTierId, "Fanzone", 1, 500000m)
            })
        };

        var tickets = new List<Ticket>();
        var (db, tx) = CreateDb(tiers: new List<TicketTier> { standingTier }, seats: new List<Seat>(), orders: new List<Order> { order }, tickets: tickets);
        db.Setup(x => x.TryTransitionOrderStatusAsync(order.Id, PaymentStatus.Pending, PaymentStatus.Paid, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        db.Setup(x => x.TryCommitStandingTierHoldAsync(standingTierId, 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var standingService = new StandingHoldService(db.Object, Mock.Of<ISeatHubService>(), Mock.Of<ILogger<StandingHoldService>>());
        var handler = new PaymentWebhookCommandHandler(
            db.Object, _qrService, Mock.Of<ILockService>(), Mock.Of<IEmailService>(),
            Mock.Of<ISeatHubService>(), standingService, MockUser(null).Object, Mock.Of<ILogger<PaymentWebhookCommandHandler>>());

        var ex = await Assert.ThrowsAsync<AppException>(() => handler.Handle(new PaymentWebhookCommand
        {
            OrderId = order.Id,
            TransactionId = "TX-PARTIAL",
            Status = "SUCCESS",
            RequireOrderAccessCheck = false
        }, CancellationToken.None));

        ex.StatusCode.Should().Be(409);
        tx.Verify(t => t.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task PaymentWebhook_HybridSuccess_MustUseAtomicTierIncrementWithoutMutatingRowVersion()
    {
        var eventId = Guid.NewGuid();
        var seatTierId = Guid.NewGuid();
        var standingTierId = Guid.NewGuid();

        var ev = new Event { Id = eventId, Title = "Hybrid Live", VenueName = "Stadium", StartTime = DateTime.UtcNow.AddDays(5) };
        var seatTier = new TicketTier { Id = seatTierId, EventId = eventId, Name = "VIP", Price = 1000000m, TotalQuantity = 10, IsStanding = false };
        var standingTier = new TicketTier { Id = standingTierId, EventId = eventId, Name = "Fanzone", Price = 500000m, TotalQuantity = 50, HoldQuantity = 2, IsStanding = true };

        var seat = new Seat { Id = Guid.NewGuid(), EventId = eventId, Event = ev, TicketTierId = seatTierId, TicketTier = seatTier, RowName = "A", SeatNumber = "01", Status = SeatStatus.Locked, LockedBySessionId = "ORD-HYBRID-OK" };
        var order = new Order
        {
            Id = Guid.NewGuid(),
            OrderCode = "ORD-HYBRID-OK",
            EventId = eventId,
            Event = ev,
            CustomerId = Guid.NewGuid(),
            CustomerName = "Buyer",
            CustomerEmail = "buyer@test.vn",
            TotalAmount = 2000000m, // 1M seat + 2x 500k standing
            PaymentStatus = PaymentStatus.Pending,
            ReservedItemsJson = JsonSerializer.Serialize(new List<StandingHoldSnapshot>
            {
                new(standingTierId, "Fanzone", 2, 500000m)
            })
        };

        var tickets = new List<Ticket>();
        var (db, tx) = CreateDb(events: new List<Event> { ev }, tiers: new List<TicketTier> { seatTier, standingTier }, seats: new List<Seat> { seat }, orders: new List<Order> { order }, tickets: tickets);
        db.Setup(x => x.TryTransitionOrderStatusAsync(order.Id, PaymentStatus.Pending, PaymentStatus.Paid, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        db.Setup(x => x.TryCommitStandingTierHoldAsync(standingTierId, 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        db.Setup(x => x.IncrementTierSoldQuantityAsync(seatTierId, 1, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var standingService = new StandingHoldService(db.Object, Mock.Of<ISeatHubService>(), Mock.Of<ILogger<StandingHoldService>>());
        var handler = new PaymentWebhookCommandHandler(
            db.Object, _qrService, Mock.Of<ILockService>(), Mock.Of<IEmailService>(),
            Mock.Of<ISeatHubService>(), standingService, MockUser(null).Object, Mock.Of<ILogger<PaymentWebhookCommandHandler>>());

        var res = await handler.Handle(new PaymentWebhookCommand
        {
            OrderId = order.Id,
            TransactionId = "TX-OK-123",
            Status = "SUCCESS",
            RequireOrderAccessCheck = false
        }, CancellationToken.None);

        res.Success.Should().BeTrue();
        tickets.Should().HaveCount(3);
        seat.Status.Should().Be(SeatStatus.Sold);
        seatTier.SoldQuantity.Should().Be(0, "không được mutate trực tiếp tracked entity gây xmin conflict");
        db.Verify(x => x.IncrementTierSoldQuantityAsync(seatTierId, 1, It.IsAny<CancellationToken>()), Times.Once);
        db.Verify(x => x.TryCommitStandingTierHoldAsync(standingTierId, 2, It.IsAny<CancellationToken>()), Times.Once);
        tx.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateEventFromBooking_FallbackWithoutLayout_AndHybridStanding_ShouldRespectConfiguredPrices()
    {
        var orgId = Guid.NewGuid();
        var venue = new Venue
        {
            Id = Guid.NewGuid(),
            Name = "Stadium",
            Address = "1 Le Loi",
            City = "Hanoi",
            VenueType = VenueType.Hybrid,
            SeatedCapacity = 100,
            StandingCapacity = 300,
            TotalCapacity = 400,
            MasterLayoutJson = "{}"
        };
        var booking = new VenueBooking
        {
            Id = Guid.NewGuid(),
            VenueId = venue.Id,
            Venue = venue,
            OrganizerId = orgId,
            Status = VenueBookingStatus.Confirmed,
            StartTime = DateTime.UtcNow.AddDays(10),
            EndTime = DateTime.UtcNow.AddDays(10).AddHours(4)
        };

        var tiers = new List<TicketTier>();
        var events = new List<Event>();
        var (db, _) = CreateDb(events: events, tiers: tiers, venues: new List<Venue> { venue }, bookings: new List<VenueBooking> { booking });

        var mediator = new Mock<ISender>();
        mediator.Setup(m => m.Send(It.IsAny<GetEventDetailQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResponse<EventDetailDto>.Ok(null!));

        var handler = new CreateEventFromBookingCommandHandler(
            db.Object, MockUser(orgId, UserRole.Organizer).Object, mediator.Object, Mock.Of<ILogger<CreateEventFromBookingCommandHandler>>());

        await handler.Handle(new CreateEventFromBookingCommand
        {
            VenueBookingId = booking.Id,
            Title = "Booking Hybrid Show",
            SalesStartTime = DateTime.UtcNow,
            SalesEndTime = DateTime.UtcNow.AddDays(9),
            TicketingMode = TicketingMode.Hybrid,
            ZonePricings = new List<ZonePricingInput>
            {
                new("General Admission", 750000m, "#00f0ff"),
                new("Fanzone Sân Cỏ (Vé Đứng)", 420000m, "#10b981")
            }
        }, CancellationToken.None);

        tiers.Should().ContainSingle(t => !t.IsStanding && t.Price == 750000m);
        tiers.Should().ContainSingle(t => t.IsStanding && t.Price == 420000m);
    }

    [Fact]
    public async Task CreateEventCommand_SeatedOnlyWithMasterLayout_MustForceNonStandingAndSyncQuantity()
    {
        var orgId = Guid.NewGuid();
        var layoutJson = JsonSerializer.Serialize(new
        {
            rows = new[] { "A" },
            seatsPerRow = 3,
            seats = new[]
            {
                new { id = "A01", row = "A", number = "01", zone = "VIP Zone" },
                new { id = "A02", row = "A", number = "02", zone = "Aisle" },
                new { id = "A03", row = "A", number = "03", zone = "VIP Zone" }
            }
        });
        var venue = new Venue
        {
            Id = Guid.NewGuid(),
            Name = "Theater",
            VenueType = VenueType.SeatedOnly,
            Status = VenueStatus.Approved,
            SeatedCapacity = 2,
            TotalCapacity = 2,
            MasterLayoutJson = layoutJson
        };

        var seats = new List<Seat>();
        var events = new List<Event>();
        var (db, _) = CreateDb(events: events, seats: seats, venues: new List<Venue> { venue });

        var mediator = new Mock<ISender>();
        mediator.Setup(m => m.Send(It.IsAny<GetEventDetailQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResponse<EventDetailDto>.Ok(null!));

        var handler = new CreateEventCommandHandler(
            db.Object, MockUser(orgId, UserRole.Admin).Object, mediator.Object, Mock.Of<ILogger<CreateEventCommandHandler>>());

        await handler.Handle(new CreateEventCommand
        {
            Title = "Theater Layout Show",
            VenueId = venue.Id,
            VenueName = venue.Name,
            StartTime = DateTime.UtcNow.AddDays(5),
            EndTime = DateTime.UtcNow.AddDays(5).AddHours(2),
            SalesStartTime = DateTime.UtcNow,
            SalesEndTime = DateTime.UtcNow.AddDays(4),
            TicketingMode = TicketingMode.SeatedOnly,
            TicketTiers = new List<CreateTicketTierInput>
            {
                new("VIP Zone", 900000m, 99, "#00f0ff", IsStanding: true) // wrong IsStanding & mismatched qty
            }
        }, CancellationToken.None);

        var createdTier = events.Single().TicketTiers.Single();
        createdTier.IsStanding.Should().BeFalse("SeatedOnly phải ép IsStanding = false");
        createdTier.TotalQuantity.Should().Be(2, "TotalQuantity phải đồng bộ đúng số ghế thực tế sau khi bỏ Aisle");
        seats.Should().HaveCount(2);
    }
}
