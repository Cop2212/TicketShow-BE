using Microsoft.Extensions.Diagnostics.HealthChecks;
using TicketShow.Infrastructure.Data;

namespace TicketShow.Infrastructure.HealthChecks;

public class DatabaseHealthCheck : IHealthCheck
{
    private readonly AppDbContext _dbContext;

    public DatabaseHealthCheck(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var canConnect = await _dbContext.Database.CanConnectAsync(cancellationToken);
            return canConnect
                ? HealthCheckResult.Healthy("Connected")
                : HealthCheckResult.Unhealthy("Disconnected");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("Disconnected", ex);
        }
    }
}
