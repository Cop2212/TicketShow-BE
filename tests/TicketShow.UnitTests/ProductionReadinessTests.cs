using System.Data;
using System.Security.Claims;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using TicketShow.Api.Authorization;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.Admin.Queries;
using TicketShow.Application.Features.CheckIn.Commands;
using TicketShow.Application.Features.CheckIn.DTOs;
using TicketShow.Application.Features.Events.Commands;
using TicketShow.Application.Features.Events.DTOs;
using TicketShow.Application.Features.Events.Queries;
using TicketShow.Application.Features.Orders.Commands;
using TicketShow.Application.Features.Orders.Queries;
using TicketShow.Application.Features.Payments.Commands;
using TicketShow.Application.Features.VenueBookings.Queries;
using TicketShow.Application.Features.Venues.Queries;
using TicketShow.Domain.Entities;
using TicketShow.Domain.Enums;
using TicketShow.Infrastructure.Data;
using TicketShow.Infrastructure.Services;
using Xunit;

namespace TicketShow.UnitTests;

public class ProductionReadinessTests
{
    private readonly QrSignatureService _qrService;

    public ProductionReadinessTests()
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
        mock.Setup(u => u.Roles).Returns(roles.Select(r => r.ToString()).ToList());
        mock.Setup(u => u.IsInRole(It.IsAny<string>())).Returns((string role) => roleSet.Contains(role));
        return mock;
    }

    private static (Mock<IAppDbContext> Db, Mock<IDbContextTransaction> Tx) CreateDb(
        List<Event>? events = null,
        List<Seat>? seats = null,
        List<Order>? orders = null,
        List<Venue>? venues = null,
        List<VenueBooking>? bookings = null,
        List<Ticket>? tickets = null,
        List<TicketTier>? tiers = null)
    {
        var db = new Mock<IAppDbContext>();
        db.Setup(x => x.Events).Returns(AsyncQueryHelper.CreateMockDbSet(events ?? new List<Event>()).Object);
        db.Setup(x => x.Seats).Returns(AsyncQueryHelper.CreateMockDbSet(seats ?? new List<Seat>()).Object);
        db.Setup(x => x.Orders).Returns(AsyncQueryHelper.CreateMockDbSet(orders ?? new List<Order>()).Object);
        db.Setup(x => x.Venues).Returns(AsyncQueryHelper.CreateMockDbSet(venues ?? new List<Venue>()).Object);
        db.Setup(x => x.VenueBookings).Returns(AsyncQueryHelper.CreateMockDbSet(bookings ?? new List<VenueBooking>()).Object);
        db.Setup(x => x.TicketTiers).Returns(AsyncQueryHelper.CreateMockDbSet(tiers ?? new List<TicketTier>()).Object);
        db.Setup(x => x.Tickets).Returns(AsyncQueryHelper.CreateMockDbSet(tickets ?? new List<Ticket>()).Object);
        db.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var tx = new Mock<IDbContextTransaction>();
        tx.Setup(t => t.CommitAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        tx.Setup(t => t.RollbackAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        db.Setup(x => x.BeginTransactionAsync(It.IsAny<IsolationLevel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tx.Object);

        return (db, tx);
    }

    [Fact]
    public void CancelReservation_BuildOrderMetaQuery_WithNullUserId_MustTranslateCleanlyOnNpgsql()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=ticketshow_test_translation_only")
            .UseSnakeCaseNamingConvention()
            .Options;

        using var dbContext = new AppDbContext(options);

        var sql = CancelReservationCommandHandler
            .BuildOrderMetaQuery(dbContext, "ORD-GUEST-001", currentUserId: null)
            .ToQueryString();

        sql.Should().Contain("orders");
        sql.Should().Contain("order_code");
    }

    [Fact]
    public async Task CancelReservation_GuestWithValidToken_Succeeds_AndInvalidTokenGets403()
    {
        var order = new Order
        {
            Id = Guid.NewGuid(),
            OrderCode = "ORD-GUEST-99",
            CustomerId = Guid.NewGuid(),
            CustomerEmail = "guest.buyer@test.vn",
            PaymentStatus = PaymentStatus.Pending,
            Tickets = new List<Ticket>()
        };

        var (db, _) = CreateDb(orders: new List<Order> { order });
        db.Setup(x => x.TryTransitionOrderStatusAsync(order.Id, PaymentStatus.Pending, PaymentStatus.Failed, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var standingMock = new Mock<IStandingHoldService>();
        standingMock.Setup(s => s.RevertStandingHoldsAsync(It.IsAny<Order>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<TicketTier>());

        var handler = new CancelReservationCommandHandler(
            db.Object,
            Mock.Of<ILockService>(),
            Mock.Of<ISeatHubService>(),
            standingMock.Object,
            MockUser(null).Object,
            _qrService,
            Mock.Of<ILogger<CancelReservationCommandHandler>>());

        var ex = await Assert.ThrowsAsync<AppException>(() =>
            handler.Handle(new CancelReservationCommand("ORD-GUEST-99", "invalid-token"), CancellationToken.None));
        ex.StatusCode.Should().Be(403);

        var validToken = _qrService.GenerateOrderAccessToken("ORD-GUEST-99", "guest.buyer@test.vn", DateTime.UtcNow.AddHours(1));
        var res = await handler.Handle(new CancelReservationCommand("ORD-GUEST-99", validToken), CancellationToken.None);
        res.Success.Should().BeTrue();
    }

    [Fact]
    public async Task CancelReservation_CustomSupportRoleWithPermission_CanCancel_WhileOtherOrganizerGets403()
    {
        var supportUserId = Guid.NewGuid();
        var otherOrgId = Guid.NewGuid();
        var ev = new Event { Id = Guid.NewGuid(), Title = "Show", OrganizerId = Guid.NewGuid() };
        var order = new Order
        {
            Id = Guid.NewGuid(),
            OrderCode = "ORD-SUPPORT-01",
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

        var cacheMock = new Mock<IUserAccessCacheService>();
        cacheMock.Setup(c => c.GetUserAccessAsync(otherOrgId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserAccessSnapshot(
                UserId: otherOrgId,
                IsActive: true,
                RoleCodes: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ORGANIZER" },
                Permissions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "orders.cancel" }));
        cacheMock.Setup(c => c.GetUserAccessAsync(supportUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserAccessSnapshot(
                UserId: supportUserId,
                IsActive: true,
                RoleCodes: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "SUPPORT" },
                Permissions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "orders.cancel" }));

        var otherOrgHandler = new CancelReservationCommandHandler(
            db.Object, Mock.Of<ILockService>(), Mock.Of<ISeatHubService>(), standingMock.Object,
            MockUser(otherOrgId, UserRole.Organizer).Object, _qrService,
            Mock.Of<ILogger<CancelReservationCommandHandler>>(), cacheMock.Object);

        var ex = await Assert.ThrowsAsync<AppException>(() =>
            otherOrgHandler.Handle(new CancelReservationCommand("ORD-SUPPORT-01"), CancellationToken.None));
        ex.StatusCode.Should().Be(403);

        var supportHandler = new CancelReservationCommandHandler(
            db.Object, Mock.Of<ILockService>(), Mock.Of<ISeatHubService>(), standingMock.Object,
            MockUser(supportUserId, UserRole.Customer).Object, _qrService,
            Mock.Of<ILogger<CancelReservationCommandHandler>>(), cacheMock.Object);

        var res = await supportHandler.Handle(new CancelReservationCommand("ORD-SUPPORT-01"), CancellationToken.None);
        res.Success.Should().BeTrue();
    }

    [Fact]
    public async Task PermissionAuthorizationHandler_EnforcesIsActiveAndDynamicPermissions()
    {
        var lockedUserId = Guid.NewGuid();
        var customRoleUserId = Guid.NewGuid();
        var superAdminId = Guid.NewGuid();

        var cacheMock = new Mock<IUserAccessCacheService>();
        cacheMock.Setup(c => c.GetUserAccessAsync(lockedUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserAccessSnapshot(
                UserId: lockedUserId,
                IsActive: false,
                RoleCodes: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "SUPER_ADMIN" },
                Permissions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "orders.view" }));
        cacheMock.Setup(c => c.GetUserAccessAsync(customRoleUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserAccessSnapshot(
                UserId: customRoleUserId,
                IsActive: true,
                RoleCodes: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "AUDITOR" },
                Permissions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "orders.view" }));
        cacheMock.Setup(c => c.GetUserAccessAsync(superAdminId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserAccessSnapshot(
                UserId: superAdminId,
                IsActive: true,
                RoleCodes: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "SUPER_ADMIN" },
                Permissions: new HashSet<string>(StringComparer.OrdinalIgnoreCase)));

        var handler = new PermissionAuthorizationHandler(cacheMock.Object);
        var requirement = new PermissionRequirement("orders.view");

        var lockedPrincipal = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, lockedUserId.ToString()) }, "Bearer"));
        var lockedCtx = new AuthorizationHandlerContext(new[] { requirement }, lockedPrincipal, null);
        await handler.HandleAsync(lockedCtx);
        lockedCtx.HasSucceeded.Should().BeFalse("tài khoản bị khóa IsActive=false phải bị từ chối ngay lập tức");

        var customPrincipal = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, customRoleUserId.ToString()) }, "Bearer"));
        var customCtx = new AuthorizationHandlerContext(new[] { requirement }, customPrincipal, null);
        await handler.HandleAsync(customCtx);
        customCtx.HasSucceeded.Should().BeTrue("custom role có permission orders.view phải được phép truy cập");

        var adminPrincipal = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, superAdminId.ToString()) }, "Bearer"));
        var adminCtx = new AuthorizationHandlerContext(new[] { requirement }, adminPrincipal, null);
        await handler.HandleAsync(adminCtx);
        adminCtx.HasSucceeded.Should().BeTrue("SUPER_ADMIN luôn vượt qua kiểm tra quyền");
    }

    [Fact]
    public void BatchSyncCheckInValidator_AndPaymentWebhookValidator_RejectInvalidInputs()
    {
        var batchValidator = new BatchSyncCheckInCommandValidator();

        batchValidator.Validate(new BatchSyncCheckInCommand(Guid.NewGuid(), null!)).IsValid.Should().BeFalse();

        var overLimitItems = Enumerable.Range(0, 501)
            .Select(i => new OfflineCheckInItem($"TKT-{i}", DateTime.UtcNow))
            .ToList();
        batchValidator.Validate(new BatchSyncCheckInCommand(Guid.NewGuid(), overLimitItems)).IsValid.Should().BeFalse();

        var emptyCodeItems = new List<OfflineCheckInItem> { new("", DateTime.UtcNow) };
        batchValidator.Validate(new BatchSyncCheckInCommand(Guid.NewGuid(), emptyCodeItems)).IsValid.Should().BeFalse();

        var paymentValidator = new PaymentWebhookCommandValidator();
        paymentValidator.Validate(new PaymentWebhookCommand
        {
            OrderId = Guid.Empty,
            OrderCode = "",
            TransactionId = "",
            Status = "UNKNOWN"
        }).IsValid.Should().BeFalse();

        paymentValidator.Validate(new PaymentWebhookCommand
        {
            OrderCode = "ORD-123",
            TransactionId = "TX-123",
            Status = "SUCCESS",
            PaidAmount = 500000m
        }).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task CreateEventCommand_WithoutMasterLayout_ExceedingSeatedCapacity_Throws400()
    {
        var orgId = Guid.NewGuid();
        var venue = new Venue
        {
            Id = Guid.NewGuid(),
            Name = "Small Hall",
            VenueType = VenueType.SeatedOnly,
            Status = VenueStatus.Approved,
            SeatedCapacity = 20,
            TotalCapacity = 20,
            MasterLayoutJson = "{}"
        };

        var (db, _) = CreateDb(venues: new List<Venue> { venue });
        var handler = new CreateEventCommandHandler(
            db.Object,
            MockUser(orgId, UserRole.Organizer).Object,
            Mock.Of<ISender>(),
            Mock.Of<ILogger<CreateEventCommandHandler>>());

        var ex = await Assert.ThrowsAsync<AppException>(() => handler.Handle(new CreateEventCommand
        {
            Title = "Over Capacity Show",
            VenueId = venue.Id,
            VenueName = venue.Name,
            StartTime = DateTime.UtcNow.AddDays(5),
            EndTime = DateTime.UtcNow.AddDays(5).AddHours(2),
            SalesStartTime = DateTime.UtcNow,
            SalesEndTime = DateTime.UtcNow.AddDays(4),
            TicketingMode = TicketingMode.SeatedOnly,
            TicketTiers = new List<CreateTicketTierInput>
            {
                new("VIP", 500000m, 50, "#00f0ff", IsStanding: true) // SeatedOnly -> effective seated = 50 > 20!
            }
        }, CancellationToken.None));

        ex.StatusCode.Should().Be(400);
    }

    [Fact]
    public async Task CreateEventCommand_NonAdminRequestingPublished_IsForcedToPendingApproval()
    {
        var orgId = Guid.NewGuid();
        var venue = new Venue
        {
            Id = Guid.NewGuid(),
            Name = "Arena",
            VenueType = VenueType.StandingOnly,
            Status = VenueStatus.Approved,
            StandingCapacity = 500,
            TotalCapacity = 500
        };

        var events = new List<Event>();
        var (db, _) = CreateDb(events: events, venues: new List<Venue> { venue });
        var mediator = new Mock<ISender>();
        mediator.Setup(m => m.Send(It.IsAny<GetEventDetailQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResponse<EventDetailDto>.Ok(null!));

        var handler = new CreateEventCommandHandler(
            db.Object,
            MockUser(orgId, UserRole.Organizer).Object,
            mediator.Object,
            Mock.Of<ILogger<CreateEventCommandHandler>>());

        await handler.Handle(new CreateEventCommand
        {
            Title = "Organizer Show",
            VenueId = venue.Id,
            VenueName = venue.Name,
            StartTime = DateTime.UtcNow.AddDays(5),
            EndTime = DateTime.UtcNow.AddDays(5).AddHours(2),
            SalesStartTime = DateTime.UtcNow,
            SalesEndTime = DateTime.UtcNow.AddDays(4),
            TicketingMode = TicketingMode.StandingOnly,
            InitialStatus = EventStatus.Published,
            TicketTiers = new List<CreateTicketTierInput>
            {
                new("GA", 300000m, 100, "#10b981", IsStanding: true)
            }
        }, CancellationToken.None);

        events.Single().Status.Should().Be(EventStatus.PendingApproval);
    }

    [Fact]
    public void QrSignatureService_OrderAccessToken_ValidatesDomainBoundSignature()
    {
        var token = _qrService.GenerateOrderAccessToken("ORD-2026-01", "buyer@test.vn", DateTime.UtcNow.AddHours(1));
        _qrService.VerifyOrderAccessToken(token, "ORD-2026-01", "buyer@test.vn").Should().BeTrue();
        _qrService.VerifyOrderAccessToken(token, "ORD-2026-02", "buyer@test.vn").Should().BeFalse();
        _qrService.VerifyOrderAccessToken(token, "ORD-2026-01", "attacker@test.vn").Should().BeFalse();
    }

    [Fact]
    public async Task DemotedAdminWithStaleJwt_LosesGlobalAccessImmediatelyAcrossHandlers()
    {
        var demotedUserId = Guid.NewGuid();
        var otherOrgId = Guid.NewGuid();

        var myEvent = new Event { Id = Guid.NewGuid(), Title = "My Show", OrganizerId = demotedUserId, Status = EventStatus.Published };
        var otherEvent = new Event { Id = Guid.NewGuid(), Title = "Other Show", OrganizerId = otherOrgId, Status = EventStatus.Published };

        var myOrder = new Order { Id = Guid.NewGuid(), OrderCode = "ORD-MY-01", EventId = myEvent.Id, Event = myEvent, CustomerName = "A", CustomerEmail = "a@test.vn", TotalAmount = 100000m, PaymentStatus = PaymentStatus.Paid };
        var otherOrder = new Order { Id = Guid.NewGuid(), OrderCode = "ORD-OTHER-01", EventId = otherEvent.Id, Event = otherEvent, CustomerName = "B", CustomerEmail = "b@test.vn", TotalAmount = 200000m, PaymentStatus = PaymentStatus.Paid };

        var (db, _) = CreateDb(
            events: new List<Event> { myEvent, otherEvent },
            orders: new List<Order> { myOrder, otherOrder });

        // JWT cũ vẫn mang claim Admin, nhưng cache đã bị hạ xuống ORGANIZER
        var staleAdminUser = MockUser(demotedUserId, UserRole.Admin).Object;
        var cacheMock = new Mock<IUserAccessCacheService>();
        cacheMock.Setup(c => c.GetUserAccessAsync(demotedUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserAccessSnapshot(
                UserId: demotedUserId,
                IsActive: true,
                RoleCodes: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ORGANIZER" },
                Permissions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "orders.view", "dashboard.view", "checkin.scan" }));

        // 1. GetOrdersQuery chỉ được thấy đơn của chính mình
        var ordersHandler = new GetOrdersQueryHandler(db.Object, staleAdminUser, cacheMock.Object);
        var ordersRes = await ordersHandler.Handle(new GetOrdersQuery(), CancellationToken.None);
        ordersRes.Data.Should().ContainSingle(o => o.OrderCode == "ORD-MY-01");

        // 2. GetAdminDashboardStatsQuery chỉ tính doanh thu sự kiện của mình
        var statsHandler = new GetAdminDashboardStatsQueryHandler(db.Object, staleAdminUser, cacheMock.Object);
        var statsRes = await statsHandler.Handle(new GetAdminDashboardStatsQuery(), CancellationToken.None);
        statsRes.Data!.TotalEvents.Should().Be(1);
        statsRes.Data!.TotalRevenue.Should().Be(100000m);

        // 3. VerifyCheckInCommand cho show của Organizer khác phải bị 403
        var checkInHandler = new VerifyCheckInCommandHandler(db.Object, _qrService, staleAdminUser, cacheMock.Object);
        var ex = await Assert.ThrowsAsync<AppException>(() =>
            checkInHandler.Handle(new VerifyCheckInCommand("fake", otherEvent.Id), CancellationToken.None));
        ex.StatusCode.Should().Be(403);
    }

    [Fact]
    public async Task PromotedCustomerToOrganizerOrVenueOwner_WorksImmediatelyWithoutRelogin()
    {
        var userId = Guid.NewGuid();
        var otherOrgId = Guid.NewGuid();

        var myVenue = new Venue { Id = Guid.NewGuid(), Name = "My Hall", OwnerId = userId, Status = VenueStatus.Approved };
        var myBooking = new VenueBooking { Id = Guid.NewGuid(), BookingCode = "VBK-1", VenueId = myVenue.Id, Venue = myVenue, OrganizerId = otherOrgId, Status = VenueBookingStatus.Pending };
        var myEvent = new Event { Id = Guid.NewGuid(), Title = "Promoted Show", OrganizerId = userId, Status = EventStatus.Published };
        var myEventOrder = new Order { Id = Guid.NewGuid(), OrderCode = "ORD-PROMO-1", EventId = myEvent.Id, Event = myEvent, CustomerId = Guid.NewGuid(), CustomerEmail = "c@test.vn", PaymentStatus = PaymentStatus.Pending };
        var otherEvent = new Event { Id = Guid.NewGuid(), Title = "Foreign Show", OrganizerId = otherOrgId, Status = EventStatus.Published };
        var otherOrder = new Order { Id = Guid.NewGuid(), OrderCode = "ORD-FOREIGN-1", EventId = otherEvent.Id, Event = otherEvent, CustomerId = Guid.NewGuid(), CustomerEmail = "d@test.vn", PaymentStatus = PaymentStatus.Pending };

        var (db, _) = CreateDb(
            events: new List<Event> { myEvent, otherEvent },
            orders: new List<Order> { myEventOrder, otherOrder },
            venues: new List<Venue> { myVenue },
            bookings: new List<VenueBooking> { myBooking });
        db.Setup(x => x.TryTransitionOrderStatusAsync(myEventOrder.Id, PaymentStatus.Pending, PaymentStatus.Failed, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // JWT cũ vẫn mang claim Customer, nhưng cache đã gán động ORGANIZER + VENUE_OWNER
        var staleCustomerUser = MockUser(userId, UserRole.Customer).Object;
        var cacheMock = new Mock<IUserAccessCacheService>();
        cacheMock.Setup(c => c.GetUserAccessAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserAccessSnapshot(
                UserId: userId,
                IsActive: true,
                RoleCodes: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ORGANIZER", "VENUE_OWNER" },
                Permissions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "dashboard.view", "venue_bookings.view", "orders.cancel" }));

        var statsHandler = new GetAdminDashboardStatsQueryHandler(db.Object, staleCustomerUser, cacheMock.Object);
        var statsRes = await statsHandler.Handle(new GetAdminDashboardStatsQuery(), CancellationToken.None);
        statsRes.Success.Should().BeTrue();
        statsRes.Data!.TotalEvents.Should().Be(1);

        var bookingsHandler = new GetVenueBookingsQueryHandler(db.Object, staleCustomerUser, cacheMock.Object);
        var bookingsRes = await bookingsHandler.Handle(new GetVenueBookingsQuery(), CancellationToken.None);
        bookingsRes.Data.Should().ContainSingle(b => b.BookingCode == "VBK-1");

        var standingMock = new Mock<IStandingHoldService>();
        standingMock.Setup(s => s.RevertStandingHoldsAsync(It.IsAny<Order>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<TicketTier>());
        var cancelHandler = new CancelReservationCommandHandler(
            db.Object, Mock.Of<ILockService>(), Mock.Of<ISeatHubService>(), standingMock.Object,
            staleCustomerUser, _qrService, Mock.Of<ILogger<CancelReservationCommandHandler>>(), cacheMock.Object);

        // Hủy đơn thuộc show của chính mình -> thành công
        var cancelOwn = await cancelHandler.Handle(new CancelReservationCommand("ORD-PROMO-1"), CancellationToken.None);
        cancelOwn.Success.Should().BeTrue();

        // Hủy đơn thuộc show của người khác -> vẫn bị 403
        var ex = await Assert.ThrowsAsync<AppException>(() =>
            cancelHandler.Handle(new CancelReservationCommand("ORD-FOREIGN-1"), CancellationToken.None));
        ex.StatusCode.Should().Be(403);
    }

    [Fact]
    public async Task LockedUserInInternalHandlers_MustThrow403Explicitly()
    {
        var lockedUserId = Guid.NewGuid();
        var (db, _) = CreateDb();

        var cacheMock = new Mock<IUserAccessCacheService>();
        cacheMock.Setup(c => c.GetUserAccessAsync(lockedUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserAccessSnapshot(
                UserId: lockedUserId,
                IsActive: false,
                RoleCodes: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "SUPER_ADMIN" },
                Permissions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "orders.view", "dashboard.view" }));

        var staleAdmin = MockUser(lockedUserId, UserRole.Admin).Object;

        var ordersEx = await Assert.ThrowsAsync<AppException>(() =>
            new GetOrdersQueryHandler(db.Object, staleAdmin, cacheMock.Object).Handle(new GetOrdersQuery(), CancellationToken.None));
        ordersEx.StatusCode.Should().Be(403);

        var statsEx = await Assert.ThrowsAsync<AppException>(() =>
            new GetAdminDashboardStatsQueryHandler(db.Object, staleAdmin, cacheMock.Object).Handle(new GetAdminDashboardStatsQuery(), CancellationToken.None));
        statsEx.StatusCode.Should().Be(403);
    }

    [Fact]
    public async Task CustomRoleWithApproveOrOrdersView_CanReadPendingEntitiesAndOrderDetail()
    {
        var auditorId = Guid.NewGuid();
        var pendingEvent = new Event { Id = Guid.NewGuid(), Title = "Pending Show", Slug = "pending-show", OrganizerId = Guid.NewGuid(), Status = EventStatus.PendingApproval };
        var pendingVenue = new Venue { Id = Guid.NewGuid(), Name = "Pending Venue", Slug = "pending-venue", OwnerId = Guid.NewGuid(), Status = VenueStatus.PendingApproval };
        var order = new Order { Id = Guid.NewGuid(), OrderCode = "ORD-AUDIT-01", CustomerId = Guid.NewGuid(), CustomerName = "Guest", CustomerEmail = "g@test.vn", PaymentStatus = PaymentStatus.Paid, TotalAmount = 500000m };

        var (db, _) = CreateDb(
            events: new List<Event> { pendingEvent },
            venues: new List<Venue> { pendingVenue },
            orders: new List<Order> { order });

        var auditorUser = MockUser(auditorId, UserRole.Customer).Object;
        var cacheMock = new Mock<IUserAccessCacheService>();
        cacheMock.Setup(c => c.GetUserAccessAsync(auditorId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserAccessSnapshot(
                UserId: auditorId,
                IsActive: true,
                RoleCodes: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "MODERATOR" },
                Permissions: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "events.approve", "venues.approve", "orders.view" }));

        var eventsRes = await new GetEventsQueryHandler(db.Object, auditorUser, cacheMock.Object)
            .Handle(new GetEventsQuery(null, null), CancellationToken.None);
        eventsRes.Data.Should().ContainSingle(e => e.Slug == "pending-show");

        var venuesRes = await new GetVenuesQueryHandler(db.Object, auditorUser, cacheMock.Object)
            .Handle(new GetVenuesQuery(), CancellationToken.None);
        venuesRes.Data.Should().ContainSingle(v => v.Slug == "pending-venue");

        var orderRes = await new GetOrderByCodeQueryHandler(db.Object, _qrService, Mock.Of<IStandingHoldService>(), auditorUser, cacheMock.Object)
            .Handle(new GetOrderByCodeQuery("ORD-AUDIT-01"), CancellationToken.None);
        orderRes.Success.Should().BeTrue();
        orderRes.Data!.OrderCode.Should().Be("ORD-AUDIT-01");
    }

    [Fact]
    public void PaymentWebhookValidator_AcceptsPaidStatus()
    {
        var validator = new PaymentWebhookCommandValidator();
        validator.Validate(new PaymentWebhookCommand
        {
            OrderCode = "ORD-PAID-01",
            TransactionId = "TX-999",
            Status = "PAID",
            PaidAmount = 300000m
        }).IsValid.Should().BeTrue();
    }
}
