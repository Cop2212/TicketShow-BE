using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using TicketShow.Api.Authorization;
using TicketShow.Api.Controllers;
using Xunit;

namespace TicketShow.UnitTests;

public class AuthorizationAttributesTests
{
    [Fact]
    public void AdminController_ClassAuthorize_MustNotRestrictToAdminOnlyRole()
    {
        var classAuth = typeof(AdminController).GetCustomAttribute<AuthorizeAttribute>(inherit: true);
        classAuth.Should().NotBeNull("AdminController bắt buộc yêu cầu đăng nhập");
        classAuth!.Roles.Should().BeNullOrWhiteSpace(
            "ASP.NET Core cộng gộp [Authorize(Roles)] ở class + action theo phép AND, nếu class đặt Roles=\"Admin\" sẽ làm Organizer/VenueOwner/CustomRole bị 403");
    }

    [Fact]
    public void AdminController_PrivilegedAdminEndpoints_MustRequireDynamicPermissions()
    {
        var adminActions = typeof(AdminController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName);

        foreach (var action in adminActions)
        {
            if (action.Name == nameof(AdminController.GetUserNavigation))
            {
                var navAuth = action.GetCustomAttribute<AuthorizeAttribute>(inherit: true);
                navAuth.Should().NotBeNull("GetUserNavigation phải yêu cầu đăng nhập");
                continue;
            }

            var permAttr = action.GetCustomAttribute<RequirePermissionAttribute>(inherit: true);
            permAttr.Should().NotBeNull($"Action AdminController.{action.Name} phải khai báo [RequirePermission(...)] rõ ràng");
            permAttr!.Permission.Should().NotBeNullOrWhiteSpace();
        }
    }

    [Fact]
    public void CheckInController_MustUseDynamicCheckInPermissions()
    {
        var classAuth = typeof(CheckInController).GetCustomAttribute<AuthorizeAttribute>(inherit: true);
        classAuth.Should().NotBeNull();
        classAuth!.Roles.Should().BeNullOrWhiteSpace("CheckInController dùng Dynamic RBAC [RequirePermission] ở từng action");

        typeof(CheckInController).GetMethod(nameof(CheckInController.ScanTicket))!
            .GetCustomAttribute<RequirePermissionAttribute>()!.Permission.Should().Be("checkin.scan");
        typeof(CheckInController).GetMethod(nameof(CheckInController.GetOfflineManifest))!
            .GetCustomAttribute<RequirePermissionAttribute>()!.Permission.Should().Be("checkin.manifest");
        typeof(CheckInController).GetMethod(nameof(CheckInController.BatchSyncOffline))!
            .GetCustomAttribute<RequirePermissionAttribute>()!.Permission.Should().Be("checkin.sync");
        typeof(CheckInController).GetMethod(nameof(CheckInController.GetCheckInStats))!
            .GetCustomAttribute<RequirePermissionAttribute>()!.Permission.Should().Be("checkin.stats");
    }

    [Fact]
    public void OrdersController_GetOrdersRequiresPermission_AndCancelRemainsAccessibleToGuests()
    {
        var getOrdersPerm = typeof(OrdersController)
            .GetMethod(nameof(OrdersController.GetOrders))!
            .GetCustomAttribute<RequirePermissionAttribute>(inherit: true);

        getOrdersPerm.Should().NotBeNull();
        getOrdersPerm!.Permission.Should().Be("orders.view");

        var cancelAuth = typeof(OrdersController)
            .GetMethod(nameof(OrdersController.CancelReservation))!
            .GetCustomAttribute<AuthorizeAttribute>(inherit: true);

        cancelAuth.Should().BeNull("CancelReservation phải mở công khai để khách vãng lai dùng X-Order-Token và Customer tự hủy giữ chỗ");
    }

    [Fact]
    public void DomainControllers_MustUseRequirePermissionAttributes()
    {
        typeof(EventsController).GetMethod(nameof(EventsController.CreateEvent))!
            .GetCustomAttribute<RequirePermissionAttribute>()!.Permission.Should().Be("events.create");
        typeof(EventsController).GetMethod(nameof(EventsController.ApproveEvent))!
            .GetCustomAttribute<RequirePermissionAttribute>()!.Permission.Should().Be("events.approve");
        typeof(EventsController).GetMethod(nameof(EventsController.CloseEventSales))!
            .GetCustomAttribute<RequirePermissionAttribute>()!.Permission.Should().Be("events.close");

        typeof(VenuesController).GetMethod(nameof(VenuesController.CreateVenue))!
            .GetCustomAttribute<RequirePermissionAttribute>()!.Permission.Should().Be("venues.create");
        typeof(VenuesController).GetMethod(nameof(VenuesController.UpdateVenue))!
            .GetCustomAttribute<RequirePermissionAttribute>()!.Permission.Should().Be("venues.update");
        typeof(VenuesController).GetMethod(nameof(VenuesController.ApproveVenue))!
            .GetCustomAttribute<RequirePermissionAttribute>()!.Permission.Should().Be("venues.approve");

        typeof(VenueBookingsController).GetMethod(nameof(VenueBookingsController.GetBookings))!
            .GetCustomAttribute<RequirePermissionAttribute>()!.Permission.Should().Be("venue_bookings.view");
        typeof(VenueBookingsController).GetMethod(nameof(VenueBookingsController.RequestBooking))!
            .GetCustomAttribute<RequirePermissionAttribute>()!.Permission.Should().Be("venue_bookings.create");
        typeof(VenueBookingsController).GetMethod(nameof(VenueBookingsController.RespondBooking))!
            .GetCustomAttribute<RequirePermissionAttribute>()!.Permission.Should().Be("venue_bookings.respond");
    }
}
