using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Infrastructure.BackgroundServices;
using TicketShow.Infrastructure.Data;
using TicketShow.Infrastructure.Identity;
using TicketShow.Infrastructure.Services;

namespace TicketShow.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructureServices(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("Connection string 'DefaultConnection' is missing or empty.");
        }

        services.AddDbContext<AppDbContext>(options =>
            options.UseNpgsql(connectionString, b =>
                {
                    b.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName);
                    b.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery);
                })
                .UseSnakeCaseNamingConvention());

        services.AddScoped<IAppDbContext>(provider => provider.GetRequiredService<AppDbContext>());

        // Identity & Security
        services.AddMemoryCache();
        services.AddSingleton<IUserAccessCacheService, UserAccessCacheService>();
        services.AddScoped<IJwtTokenGenerator, JwtTokenGenerator>();
        services.AddSingleton<IPasswordHasher, BCryptPasswordHasher>();
        services.AddSingleton<IQrSignatureService, QrSignatureService>();

        // Distributed Locking & Notifications
        services.AddSingleton<ILockService, RedisLockService>();
        services.AddSingleton<IEmailService, EmailService>();

        // Google Gemini AI Assistant (Interactions API v1 over IHttpClientFactory)
        services.Configure<GeminiSettings>(configuration.GetSection(GeminiSettings.SectionName));
        services.AddHttpClient(GeminiAiAssistantService.HttpClientName, (serviceProvider, client) =>
        {
            var settings = serviceProvider.GetRequiredService<IOptions<GeminiSettings>>().Value;
            var rawBaseUrl = string.IsNullOrWhiteSpace(settings.BaseUrl)
                ? "https://generativelanguage.googleapis.com/v1/"
                : settings.BaseUrl.Trim();
            if (!rawBaseUrl.EndsWith('/'))
            {
                rawBaseUrl += "/";
            }

            client.BaseAddress = new Uri(rawBaseUrl, UriKind.Absolute);
            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 5, 120));
        });
        services.AddSingleton<IAiCatalogCacheService, AiCatalogCacheService>();
        services.AddScoped<IAiAssistantService, GeminiAiAssistantService>();

        // Background Workers
        services.AddHostedService<EventSalesAutoCloserWorker>();
        services.AddHostedService<SeatHoldExpirationWorker>();

        return services;
    }
}
