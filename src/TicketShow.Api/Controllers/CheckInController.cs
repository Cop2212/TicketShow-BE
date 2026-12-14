using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TicketShow.Api.Authorization;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.CheckIn.Commands;
using TicketShow.Application.Features.CheckIn.DTOs;
using TicketShow.Application.Features.CheckIn.Queries;

namespace TicketShow.Api.Controllers;

[Route("api/v1/check-in")]
[Authorize]
public class CheckInController : BaseApiController
{
    /// <summary>
    /// Quét mã QR trực tiếp tại cổng soát vé (Real-time Scan)
    /// </summary>
    [HttpPost("scan")]
    [RequirePermission("checkin.scan")]
    public async Task<ActionResult<ApiResponse<CheckInResultDto>>> ScanTicket([FromBody] VerifyCheckInCommand command)
    {
        var result = await Mediator.Send(command);
        return Ok(result);
    }

    /// <summary>
    /// Đồng bộ danh sách vé trước giờ diễn để chạy chế độ Offline
    /// </summary>
    [HttpGet("manifest/{eventId}")]
    [RequirePermission("checkin.manifest")]
    public async Task<ActionResult<ApiResponse<List<OfflineTicketManifestDto>>>> GetOfflineManifest(Guid eventId)
    {
        var result = await Mediator.Send(new GetOfflineManifestQuery(eventId));
        return Ok(result);
    }

    /// <summary>
    /// Đồng bộ hàng loạt lượt quét vé từ App soát vé Offline khi có mạng trở lại
    /// </summary>
    [HttpPost("sync-offline")]
    [RequirePermission("checkin.sync")]
    public async Task<ActionResult<ApiResponse<BatchSyncResultDto>>> BatchSyncOffline([FromBody] BatchSyncCheckInCommand command)
    {
        var result = await Mediator.Send(command);
        return Ok(result);
    }

    /// <summary>
    /// Thống kê soát vé thời gian thực của sự kiện
    /// </summary>
    [HttpGet("stats/{eventId}")]
    [RequirePermission("checkin.stats")]
    public async Task<ActionResult<ApiResponse<CheckInStatsDto>>> GetCheckInStats(Guid eventId)
    {
        var result = await Mediator.Send(new GetCheckInStatsQuery(eventId));
        return Ok(result);
    }
}
