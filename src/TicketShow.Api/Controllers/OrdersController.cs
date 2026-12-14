using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using TicketShow.Api.Authorization;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.Orders.Commands;
using TicketShow.Application.Features.Orders.DTOs;
using TicketShow.Application.Features.Orders.Queries;
using TicketShow.Domain.Enums;

namespace TicketShow.Api.Controllers;

public class OrdersController : BaseApiController
{
    /// <summary>
    /// Lấy danh sách đơn đặt vé (Admin xem toàn sàn, Organizer chỉ xem đơn thuộc sự kiện của mình)
    /// </summary>
    [HttpGet]
    [RequirePermission("orders.view")]
    public async Task<ActionResult<ApiResponse<List<OrderListItemDto>>>> GetOrders(
        [FromQuery] string? search = null,
        [FromQuery] PaymentStatus? status = null,
        [FromQuery] Guid? eventId = null)
    {
        var result = await Mediator.Send(new GetOrdersQuery(search, status, eventId));
        return Ok(result);
    }

    [HttpPost("reserve-seats")]
    [EnableRateLimiting("booking")]
    public async Task<ActionResult<ApiResponse<ReservationResultDto>>> ReserveSeats([FromBody] ReserveSeatsCommand command)
    {
        var result = await Mediator.Send(command);
        return Ok(result);
    }

    [HttpDelete("{orderCode}/cancel")]
    public async Task<ActionResult<ApiResponse<bool>>> CancelReservation(
        string orderCode,
        [FromHeader(Name = "X-Order-Token")] string? orderAccessToken = null)
    {
        var result = await Mediator.Send(new CancelReservationCommand(orderCode, orderAccessToken));
        return Ok(result);
    }

    [HttpGet("{orderCode}")]
    [EnableRateLimiting("lookup")]
    public async Task<ActionResult<ApiResponse<OrderDetailDto>>> GetOrderByCode(
        string orderCode,
        [FromHeader(Name = "X-Order-Token")] string? orderAccessToken = null)
    {
        var result = await Mediator.Send(new GetOrderByCodeQuery(orderCode, orderAccessToken));
        return Ok(result);
    }

    [HttpGet("my-tickets")]
    [EnableRateLimiting("lookup")]
    public async Task<ActionResult<ApiResponse<List<UserTicketDto>>>> GetMyTickets(
        [FromQuery] string? email = null,
        [FromQuery] string? orderCode = null,
        [FromHeader(Name = "X-Order-Token")] string? orderAccessToken = null)
    {
        var result = await Mediator.Send(new GetMyTicketsQuery(email, orderCode, orderAccessToken));
        return Ok(result);
    }
}
