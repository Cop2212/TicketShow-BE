using System.Data;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.CheckIn.Commands;
using TicketShow.Application.Features.CheckIn.Queries;
using TicketShow.Application.Features.Events.Commands;
using TicketShow.Application.Features.Events.DTOs;
using TicketShow.Application.Features.Events.Queries;
using TicketShow.Application.Features.Orders.Queries;
using TicketShow.Application.Features.Payments.Commands;
using TicketShow.Application.Features.VenueBookings.Queries;
using TicketShow.Domain.Entities;
using TicketShow.Domain.Enums;
using TicketShow.Infrastructure.Services;
using Xunit;

namespace TicketShow.UnitTests;

public class HandlerSecurityAndConcurrencyTests
{
    private readonly QrSignatureService _qrService;

    public HandlerSecurityAndConcurrencyTests()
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

    private static (Mock<IAppDbContext> Context, Mock<IDbContextTransaction> Tx) CreateDbContextMock(
        List<Event>? events = null,
        List<TicketTier>? tiers = null,
        List<Seat>? seats = null,
        List<Order>? orders = null,
        List<Ticket>? tickets = null,
        List<CheckInLog>? checkInLogs = null,
        List<Venue>? venues = null,
        List<VenueBooking>? venueBookings = null)
    {
        var db = new Mock<IAppDbContext>();
        db.Setup(x => x.Events).Returns(AsyncQueryHelper.CreateMockDbSet(events ?? new List<Event>()).Object);
        db.Setup(x => x.TicketTiers).Returns(AsyncQueryHelper.CreateMockDbSet(tiers ?? new List<TicketTier>()).Object);
        db.Setup(x => x.Seats).Returns(AsyncQueryHelper.CreateMockDbSet(seats ?? new List<Seat>()).Object);
        db.Setup(x => x.Orders).Returns(AsyncQueryHelper.CreateMockDbSet(orders ?? new List<Order>()).Object);
        db.Setup(x => x.Tickets).Returns(AsyncQueryHelper.CreateMockDbSet(tickets ?? new List<Ticket>()).Object);
        db.Setup(x => x.CheckInLogs).Returns(AsyncQueryHelper.CreateMockDbSet(checkInLogs ?? new List<CheckInLog>()).Object);
        db.Setup(x => x.Venues).Returns(AsyncQueryHelper.CreateMockDbSet(venues ?? new List<Venue>()).Object);
        db.Setup(x => x.VenueBookings).Returns(AsyncQueryHelper.CreateMockDbSet(venueBookings ?? new List<VenueBooking>()).Object);
        db.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var tx = new Mock<IDbContextTransaction>();
        tx.Setup(t => t.CommitAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        tx.Setup(t => t.RollbackAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        db.Setup(x => x.BeginTransactionAsync(It.IsAny<IsolationLevel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tx.Object);

        return (db, tx);
    }

    [Fact]
    public async Task GetMyTickets_GuestWithoutEmailOrValidToken_ShouldThrow400Or403()
    {
        var (db, _) = CreateDbContextMock();
        var guest = MockUser(null);
        var handler = new GetMyTicketsQueryHandler(db.Object, guest.Object, _qrService);

        // Neither email+orderCode nor valid token
        await Assert.ThrowsAsync<AppException>(() =>
            handler.Handle(new GetMyTicketsQuery(Email: "guest@test.vn"), CancellationToken.None));

        // Forged order access token -> 403
        var forgedEx = await Assert.ThrowsAsync<AppException>(() =>
            handler.Handle(new GetMyTicketsQuery(OrderCode: "ORD-123", OrderAccessToken: "forged.token"), CancellationToken.None));
        forgedEx.StatusCode.Should().Be(403);
    }

    [Fact]
    public async Task GetOrderByCode_UnownedUserWithoutToken_ShouldThrow403_AndWithTokenShouldSucceed()
    {
        var ownerId = Guid.NewGuid();
        var strangerId = Guid.NewGuid();
        var organizerId = Guid.NewGuid();

        var ev = new Event { Id = Guid.NewGuid(), Title = "Test Show", Slug = "test-show", OrganizerId = organizerId, VenueName = "Hanoi", StartTime = DateTime.UtcNow.AddDays(3) };
        var order = new Order
        {
            Id = Guid.NewGuid(),
            OrderCode = "ORD-SEC-01",
            CustomerId = ownerId,
            CustomerEmail = "owner@test.vn",
            CustomerName = "Owner",
            TotalAmount = 500000,
            PaymentStatus = PaymentStatus.Pending,
            ExpiresAt = DateTime.UtcNow.AddMinutes(4),
            EventId = ev.Id,
            Event = ev,
            Tickets = new List<Ticket>()
        };

        var (db, _) = CreateDbContextMock(orders: new List<Order> { order });
        var standingMock = new Mock<IStandingHoldService>();
        standingMock.Setup(s => s.DeserializeHolds(It.IsAny<string?>())).Returns(new List<Application.Features.Orders.DTOs.StandingHoldSnapshot>());

        // Stranger gets 403
        var strangerHandler = new GetOrderByCodeQueryHandler(db.Object, _qrService, standingMock.Object, MockUser(strangerId, UserRole.Customer).Object);
        var ex = await Assert.ThrowsAsync<AppException>(() =>
            strangerHandler.Handle(new GetOrderByCodeQuery("ORD-SEC-01"), CancellationToken.None));
        ex.StatusCode.Should().Be(403);

        // Guest with valid HMAC access token succeeds
        var token = _qrService.GenerateOrderAccessToken("ORD-SEC-01", "owner@test.vn", DateTime.UtcNow.AddMinutes(10));
        var guestWithTokenHandler = new GetOrderByCodeQueryHandler(db.Object, _qrService, standingMock.Object, MockUser(null).Object);
        var res = await guestWithTokenHandler.Handle(new GetOrderByCodeQuery("ORD-SEC-01", token), CancellationToken.None);
        res.Success.Should().BeTrue();
        res.Data!.OrderCode.Should().Be("ORD-SEC-01");
        res.Data.RemainingSeconds.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task GetOfflineManifest_OtherOrganizerGets403_OwningOrganizerSucceeds()
    {
        var ownerOrg = Guid.NewGuid();
        var otherOrg = Guid.NewGuid();
        var ev = new Event { Id = Guid.NewGuid(), Title = "Show", Slug = "show", OrganizerId = ownerOrg };
        var (db, _) = CreateDbContextMock(events: new List<Event> { ev });

        var otherHandler = new GetOfflineManifestQueryHandler(db.Object, MockUser(otherOrg, UserRole.Organizer).Object);
        var ex = await Assert.ThrowsAsync<AppException>(() =>
            otherHandler.Handle(new GetOfflineManifestQuery(ev.Id), CancellationToken.None));
        ex.StatusCode.Should().Be(403);

        var ownerHandler = new GetOfflineManifestQueryHandler(db.Object, MockUser(ownerOrg, UserRole.Organizer).Object);
        var res = await ownerHandler.Handle(new GetOfflineManifestQuery(ev.Id), CancellationToken.None);
        res.Success.Should().BeTrue();
    }

    [Fact]
    public async Task VerifyCheckIn_WhenAtomicCasFails_MustReturnAlreadyUsedAndLogAudit()
    {
        var eventId = Guid.NewGuid();
        var staffId = Guid.NewGuid();
        var ev = new Event { Id = eventId, Title = "Concert", Slug = "concert", OrganizerId = Guid.NewGuid() };
        var ticketCode = "TICK-CAS-001";
        var qrString = _qrService.GenerateQRSignedData(ticketCode, eventId, "buyer@test.vn");

        var ticket = new Ticket
        {
            Id = Guid.NewGuid(),
            EventId = eventId,
            Event = ev,
            TicketCode = ticketCode,
            QrCodeSignature = qrString,
            Status = TicketStatus.Valid,
            CheckedInAt = DateTime.UtcNow.AddSeconds(-2),
            Order = new Order { CustomerName = "Nguyen Van A", CustomerEmail = "buyer@test.vn", OrderCode = "ORD-1" },
            TicketTier = new TicketTier { Name = "VIP Zone" }
        };

        var checkInLogs = new List<CheckInLog>();
        var (db, _) = CreateDbContextMock(tickets: new List<Ticket> { ticket }, checkInLogs: checkInLogs);
        // Simulate concurrent gate already marking ticket CheckedIn atomically
        db.Setup(x => x.TryMarkTicketCheckedInAsync(ticket.Id, staffId, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var handler = new VerifyCheckInCommandHandler(db.Object, _qrService, MockUser(staffId, UserRole.Staff).Object);
        var result = await handler.Handle(new VerifyCheckInCommand(qrString, eventId), CancellationToken.None);

        result.Data!.Status.Should().Be("ALREADY_USED");
        checkInLogs.Should().ContainSingle(l => l.Status == CheckInStatus.AlreadyUsed && l.TicketId == ticket.Id);
    }

    [Fact]
    public async Task GetVenueBookings_OrganizerPassingAnotherOrganizerId_ShouldThrow403()
    {
        var (db, _) = CreateDbContextMock();
        var orgId = Guid.NewGuid();
        var otherOrgId = Guid.NewGuid();

        var orgHandler = new GetVenueBookingsQueryHandler(db.Object, MockUser(orgId, UserRole.Organizer).Object);
        var ex = await Assert.ThrowsAsync<AppException>(() =>
            orgHandler.Handle(new GetVenueBookingsQuery(OrganizerId: otherOrgId), CancellationToken.None));
        ex.StatusCode.Should().Be(403);

        var customerHandler = new GetVenueBookingsQueryHandler(db.Object, MockUser(Guid.NewGuid(), UserRole.Customer).Object);
        var custEx = await Assert.ThrowsAsync<AppException>(() =>
            customerHandler.Handle(new GetVenueBookingsQuery(), CancellationToken.None));
        custEx.StatusCode.Should().Be(403);
    }

    [Fact]
    public async Task GetOrders_NonAdminOrganizer_MustOnlySeeOwnEventOrders()
    {
        var myOrgId = Guid.NewGuid();
        var otherOrgId = Guid.NewGuid();
        var myEvent = new Event { Id = Guid.NewGuid(), Title = "My Show", OrganizerId = myOrgId };
        var otherEvent = new Event { Id = Guid.NewGuid(), Title = "Other Show", OrganizerId = otherOrgId };

        var orders = new List<Order>
        {
            new() { Id = Guid.NewGuid(), OrderCode = "ORD-MINE", EventId = myEvent.Id, Event = myEvent, CustomerName = "A", CustomerEmail = "a@test.vn", TotalAmount = 100000, CreatedAt = DateTime.UtcNow, Tickets = new List<Ticket>() },
            new() { Id = Guid.NewGuid(), OrderCode = "ORD-OTHER", EventId = otherEvent.Id, Event = otherEvent, CustomerName = "B", CustomerEmail = "b@test.vn", TotalAmount = 200000, CreatedAt = DateTime.UtcNow, Tickets = new List<Ticket>() }
        };

        var (db, _) = CreateDbContextMock(orders: orders);
        var handler = new GetOrdersQueryHandler(db.Object, MockUser(myOrgId, UserRole.Organizer).Object);
        var res = await handler.Handle(new GetOrdersQuery(), CancellationToken.None);

        res.Data.Should().ContainSingle(o => o.OrderCode == "ORD-MINE");
    }

    [Fact]
    public async Task SubmitEventForApproval_OtherOrganizerMustReceive403()
    {
        var ev = new Event
        {
            Id = Guid.NewGuid(),
            OrganizerId = Guid.NewGuid(),
            Status = EventStatus.Draft,
            TicketTiers = new List<TicketTier> { new() { Name = "VIP", Price = 100000, TotalQuantity = 10 } }
        };

        var (db, _) = CreateDbContextMock(events: new List<Event> { ev });
        var handler = new SubmitEventForApprovalCommandHandler(db.Object, MockUser(Guid.NewGuid(), UserRole.Organizer).Object);

        var ex = await Assert.ThrowsAsync<AppException>(() =>
            handler.Handle(new SubmitEventForApprovalCommand(ev.Id), CancellationToken.None));
        ex.StatusCode.Should().Be(403);
    }

    [Fact]
    public async Task PaymentWebhook_WhenOrderAlreadyFailedBeforeAtomicCas_ShouldThrow409Conflict()
    {
        var orderId = Guid.NewGuid();
        var orders = new List<Order>
        {
            new()
            {
                Id = orderId,
                OrderCode = "ORD-RACE-01",
                PaymentStatus = PaymentStatus.Pending, // initial snapshot before expiration worker ran
                CustomerId = Guid.NewGuid(),
                CustomerEmail = "buyer@test.vn"
            }
        };

        var (db, _) = CreateDbContextMock(orders: orders);
        // Simulate concurrent worker transitioning Pending -> Failed right before CAS,
        // and then subsequent read sees PaymentStatus.Failed!
        db.Setup(x => x.TryTransitionOrderStatusAsync(orderId, PaymentStatus.Pending, PaymentStatus.Paid, It.IsAny<CancellationToken>()))
            .Callback(() => orders[0].PaymentStatus = PaymentStatus.Failed)
            .ReturnsAsync(false);

        var handler = new PaymentWebhookCommandHandler(
            db.Object,
            _qrService,
            Mock.Of<ILockService>(),
            Mock.Of<IEmailService>(),
            Mock.Of<ISeatHubService>(),
            Mock.Of<IStandingHoldService>(),
            MockUser(null).Object,
            Mock.Of<ILogger<PaymentWebhookCommandHandler>>());

        var ex = await Assert.ThrowsAsync<AppException>(() =>
            handler.Handle(new PaymentWebhookCommand
            {
                OrderId = orderId,
                TransactionId = "TX-999",
                Status = "SUCCESS",
                RequireOrderAccessCheck = false
            }, CancellationToken.None));

        ex.StatusCode.Should().Be(409);
    }

    [Fact]
    public async Task CreateEventCommand_HybridFallbackGrid_MustOnlyAssignNonStandingTiersToSeats()
    {
        var orgId = Guid.NewGuid();
        var seats = new List<Seat>();
        var tiers = new List<TicketTier>();
        var events = new List<Event>();
        var (db, _) = CreateDbContextMock(events: events, tiers: tiers, seats: seats);

        var mediator = new Mock<ISender>();
        mediator.Setup(m => m.Send(It.IsAny<GetEventDetailQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResponse<EventDetailDto>.Ok(null!));

        var handler = new CreateEventCommandHandler(
            db.Object,
            MockUser(orgId, UserRole.Admin).Object,
            mediator.Object,
            Mock.Of<ILogger<CreateEventCommandHandler>>());

        await handler.Handle(new CreateEventCommand
        {
            Title = "Hybrid Test Concert",
            VenueName = "Stadium",
            StartTime = DateTime.UtcNow.AddDays(5),
            EndTime = DateTime.UtcNow.AddDays(5).AddHours(3),
            SalesStartTime = DateTime.UtcNow,
            SalesEndTime = DateTime.UtcNow.AddDays(4),
            IsSeated = true,
            TicketingMode = TicketingMode.Hybrid,
            GenerateRowsCount = 1,
            GenerateSeatsPerRow = 4,
            TicketTiers = new List<CreateTicketTierInput>
            {
                new("VIP Zone", 1000000m, 4, "#00f0ff", IsStanding: false),
                new("Standing Fanzone", 500000m, 100, "#10b981", IsStanding: true)
            }
        }, CancellationToken.None);

        var createdTiers = events.Single().TicketTiers;
        var standingTier = createdTiers.Single(t => t.IsStanding);
        var vipTier = createdTiers.Single(t => !t.IsStanding);

        seats.Should().HaveCount(4);
        seats.Should().OnlyContain(s => s.TicketTierId == vipTier.Id && s.TicketTierId != standingTier.Id);
    }
}
