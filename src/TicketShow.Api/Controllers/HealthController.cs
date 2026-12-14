using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using TicketShow.Application.Common.Models;

namespace TicketShow.Api.Controllers;

public class HealthController : BaseApiController
{
    private readonly HealthCheckService _healthCheckService;

    public HealthController(HealthCheckService healthCheckService)
    {
        _healthCheckService = healthCheckService;
    }

    [HttpGet]
    public async Task<ActionResult<ApiResponse<object>>> CheckHealth(CancellationToken cancellationToken)
    {
        var report = await _healthCheckService.CheckHealthAsync(cancellationToken);
        var dbConnected = report.Entries.TryGetValue("database", out var dbEntry) &&
                          dbEntry.Status == HealthStatus.Healthy;

        var payload = new
        {
            Status = dbConnected ? "Healthy" : "Unhealthy",
            Database = dbConnected ? "Connected" : "Disconnected",
            Timestamp = DateTime.UtcNow
        };

        if (!dbConnected)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                ApiResponse<object>.Fail("Không thể kết nối tới cơ sở dữ liệu."));
        }

        return Ok(ApiResponse<object>.Ok(payload, "Hệ thống hoạt động bình thường."));
    }
}
