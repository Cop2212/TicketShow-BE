using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;
using TicketShow.Api.Authorization;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Infrastructure.Identity;

namespace TicketShow.Api.Extensions;

public static class AuthenticationExtensions
{
    private const string DefaultDevJwtSecret = "TicketShowSuperSecretKeyForDevelopmentPhase2026SecureStringWith256BitsLength!";
    private const string FallbackQrSecret = "IndustrialSuperSecretKeyForTicketShowHMAC2026SecureHash999!";

    public static IServiceCollection AddJwtAuthentication(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        var jwtSection = configuration.GetSection(JwtSettings.SectionName);
        services.Configure<JwtSettings>(jwtSection);

        var jwtSettings = new JwtSettings();
        jwtSection.Bind(jwtSettings);

        if (!environment.IsDevelopment())
        {
            if (string.IsNullOrWhiteSpace(jwtSettings.Secret) ||
                jwtSettings.Secret.Length < 32 ||
                jwtSettings.Secret.Contains("Development", StringComparison.OrdinalIgnoreCase) ||
                jwtSettings.Secret == DefaultDevJwtSecret)
            {
                throw new InvalidOperationException("JwtSettings:Secret phải được cấu hình an toàn (>= 32 ký tự) ở môi trường non-Development.");
            }

            var qrSecret = configuration["QrCode:SecretKey"];
            if (string.IsNullOrWhiteSpace(qrSecret) || qrSecret.Length < 32 || qrSecret == FallbackQrSecret)
            {
                throw new InvalidOperationException("QrCode:SecretKey phải được cấu hình an toàn (>= 32 ký tự) ở môi trường non-Development.");
            }

            var webhookSecret = configuration["Payment:WebhookSecret"];
            if (string.IsNullOrWhiteSpace(webhookSecret) || webhookSecret.Length < 16)
            {
                throw new InvalidOperationException("Payment:WebhookSecret phải được cấu hình (>= 16 ký tự) ở môi trường non-Development.");
            }
        }

        services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        })
        .AddJwtBearer(options =>
        {
            options.RequireHttpsMetadata = !environment.IsDevelopment();
            options.SaveToken = true;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSettings.Secret)),
                ValidateIssuer = true,
                ValidIssuer = jwtSettings.Issuer,
                ValidateAudience = true,
                ValidAudience = jwtSettings.Audience,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.Zero
            };
            options.Events = new JwtBearerEvents
            {
                OnTokenValidated = async context =>
                {
                    var userIdClaim = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier)
                                      ?? context.Principal?.FindFirstValue("sub");
                    if (!Guid.TryParse(userIdClaim, out var userId))
                    {
                        context.Fail("Token không chứa định danh người dùng hợp lệ.");
                        return;
                    }

                    var accessCache = context.HttpContext.RequestServices.GetRequiredService<IUserAccessCacheService>();
                    var snapshot = await accessCache.GetUserAccessAsync(userId, context.HttpContext.RequestAborted);
                    if (snapshot == null || !snapshot.IsActive)
                    {
                        context.Fail("Tài khoản không tồn tại hoặc đã bị khóa.");
                    }
                }
            };
        });

        services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();

        return services;
    }
}
