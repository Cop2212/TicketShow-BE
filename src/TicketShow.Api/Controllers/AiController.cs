using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.Ai.Commands;
using TicketShow.Application.Features.Ai.DTOs;

namespace TicketShow.Api.Controllers;

[Route("api/v1/ai")]
public class AiController : BaseApiController
{
    /// <summary>
    /// Trò chuyện cùng Trợ lý AI TicketShow (hỗ trợ cả khách vãng lai lẫn tài khoản quản trị theo quyền thực tế)
    /// </summary>
    [HttpPost("chat")]
    [AllowAnonymous]
    [EnableRateLimiting("ai")]
    public async Task<ActionResult<ApiResponse<AiChatResponseDto>>> Chat(
        [FromBody] AiChatRequestDto request,
        CancellationToken cancellationToken)
    {
        var command = new AskAiAssistantCommand(
            request.Message,
            request.CurrentRoute,
            request.History);

        var result = await Mediator.Send(command, cancellationToken);
        return Ok(result);
    }
}
