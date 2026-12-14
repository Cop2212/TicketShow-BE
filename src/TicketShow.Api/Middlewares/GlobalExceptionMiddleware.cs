using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Models;

namespace TicketShow.Api.Middlewares;

public class GlobalExceptionMiddleware
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly RequestDelegate _next;
    private readonly ILogger<GlobalExceptionMiddleware> _logger;

    public GlobalExceptionMiddleware(RequestDelegate next, ILogger<GlobalExceptionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            _logger.LogDebug("Client aborted request {Path}.", context.Request.Path);
        }
        catch (Exception ex)
        {
            await HandleExceptionAsync(context, ex);
        }
    }

    private async Task HandleExceptionAsync(HttpContext context, Exception exception)
    {
        if (context.Response.HasStarted)
        {
            return;
        }

        context.Response.ContentType = "application/json";
        var response = new ApiResponse<object>();

        switch (exception)
        {
            case ValidationException validationEx:
                context.Response.StatusCode = (int)HttpStatusCode.BadRequest;
                response.Success = false;
                response.Message = "Dữ liệu gửi lên không hợp lệ.";
                response.Errors = validationEx.Errors.SelectMany(x => x.Value).ToList();
                break;

            case AppException appEx:
                context.Response.StatusCode = appEx.StatusCode;
                response.Success = false;
                response.Message = appEx.Message;
                break;

            case DbUpdateConcurrencyException concurrencyEx:
                _logger.LogWarning(concurrencyEx, "Concurrency conflict detected.");
                context.Response.StatusCode = (int)HttpStatusCode.Conflict;
                response.Success = false;
                response.Message = "Dữ liệu vừa được cập nhật bởi giao dịch khác, vui lòng thử lại.";
                break;

            case PostgresException pgEx when pgEx.SqlState == PostgresErrorCodes.SerializationFailure
                || pgEx.SqlState == PostgresErrorCodes.UniqueViolation
                || pgEx.SqlState == PostgresErrorCodes.DeadlockDetected:
                _logger.LogWarning(pgEx, "Database conflict (SqlState {SqlState}) detected.", pgEx.SqlState);
                context.Response.StatusCode = (int)HttpStatusCode.Conflict;
                response.Success = false;
                response.Message = "Giao dịch vừa phát sinh xung đột dữ liệu, vui lòng thử lại.";
                break;

            case DbUpdateException dbEx when dbEx.InnerException is PostgresException innerPg &&
                (innerPg.SqlState == PostgresErrorCodes.SerializationFailure
                 || innerPg.SqlState == PostgresErrorCodes.UniqueViolation
                 || innerPg.SqlState == PostgresErrorCodes.DeadlockDetected):
                _logger.LogWarning(dbEx, "Database update conflict (SqlState {SqlState}) detected.", innerPg.SqlState);
                context.Response.StatusCode = (int)HttpStatusCode.Conflict;
                response.Success = false;
                response.Message = "Giao dịch vừa phát sinh xung đột dữ liệu, vui lòng thử lại.";
                break;

            default:
                _logger.LogError(exception, "Unhandled Exception occurred: {Message}", exception.Message);
                context.Response.StatusCode = (int)HttpStatusCode.InternalServerError;
                response.Success = false;
                response.Message = "Đã xảy ra lỗi máy chủ nội bộ. Vui lòng thử lại sau.";
                break;
        }

        var json = JsonSerializer.Serialize(response, JsonOptions);
        await context.Response.WriteAsync(json);
    }
}
