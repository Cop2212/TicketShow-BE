using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.Payments.Commands;

namespace TicketShow.Api.Controllers;

public class PaymentsController : BaseApiController
{
    private readonly IHostEnvironment _environment;
    private readonly IConfiguration _configuration;

    public PaymentsController(IHostEnvironment environment, IConfiguration configuration)
    {
        _environment = environment;
        _configuration = configuration;
    }

    /// <summary>
    /// Webhook callback từ cổng thanh toán (VNPay / Momo / QR Pay)
    /// </summary>
    [HttpPost("webhook")]
    public async Task<ActionResult<ApiResponse<PaymentProcessResultDto>>> HandleWebhook([FromBody] PaymentWebhookCommand command)
    {
        var configuredSecret = _configuration["Payment:WebhookSecret"];
        if (string.IsNullOrWhiteSpace(configuredSecret))
        {
            if (!_environment.IsDevelopment())
            {
                return StatusCode(StatusCodes.Status503ServiceUnavailable,
                    ApiResponse<PaymentProcessResultDto>.Fail("Cổng Webhook thanh toán chưa được cấu hình bảo mật."));
            }
        }
        else
        {
            var providedSecret = Request.Headers["X-Webhook-Secret"].FirstOrDefault() ?? string.Empty;
            var expectedBytes = Encoding.UTF8.GetBytes(configuredSecret);
            var providedBytes = Encoding.UTF8.GetBytes(providedSecret);

            if (!CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes))
            {
                return Unauthorized(ApiResponse<PaymentProcessResultDto>.Fail("Chữ ký Webhook không hợp lệ."));
            }
        }

        var safeCommand = command with { RequireOrderAccessCheck = false, OrderAccessToken = null };
        var result = await Mediator.Send(safeCommand);
        return Ok(result);
    }

    /// <summary>
    /// Mô phỏng thanh toán thành công tức thì (Chỉ bật ở môi trường Development hoặc khi cấu hình Payment:EnableSimulator=true)
    /// </summary>
    [HttpPost("simulate")]
    public async Task<ActionResult<ApiResponse<PaymentProcessResultDto>>> SimulatePayment(
        [FromBody] SimulatePaymentRequest request,
        [FromHeader(Name = "X-Order-Token")] string? orderAccessToken = null)
    {
        var simulatorAllowed = _environment.IsDevelopment() || _configuration.GetValue<bool>("Payment:EnableSimulator");
        if (!simulatorAllowed)
        {
            return StatusCode(StatusCodes.Status403Forbidden,
                ApiResponse<PaymentProcessResultDto>.Fail("Cổng mô phỏng thanh toán đã bị vô hiệu hóa ở môi trường Production."));
        }

        var command = new PaymentWebhookCommand
        {
            OrderId = request.OrderId,
            OrderCode = request.OrderCode,
            TransactionId = $"SIM-{DateTime.UtcNow:yyyyMMddHHmmss}-{Random.Shared.Next(100, 999)}",
            PaymentGateway = request.PaymentGateway ?? "QRPAY_SIMULATOR",
            Status = request.Success ? "SUCCESS" : "FAILED",
            RequireOrderAccessCheck = true,
            OrderAccessToken = orderAccessToken
        };

        var result = await Mediator.Send(command);
        return Ok(result);
    }
}

public record SimulatePaymentRequest(
    Guid? OrderId,
    string? OrderCode,
    string? PaymentGateway,
    bool Success = true
);
