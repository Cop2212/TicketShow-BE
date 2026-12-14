using Microsoft.EntityFrameworkCore;
using TicketShow.Api.Extensions;
using TicketShow.Api.Hubs;
using TicketShow.Api.Middlewares;
using TicketShow.Application;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Infrastructure;
using TicketShow.Infrastructure.Data;

var builder = WebApplication.CreateBuilder(args);

// 1. Register Clean Architecture Layers
builder.Services.AddApplicationServices();
builder.Services.AddInfrastructureServices(builder.Configuration);
builder.Services.AddPresentationServices(builder.Configuration);
builder.Services.AddJwtAuthentication(builder.Configuration, builder.Environment);

var app = builder.Build();

// 2. Configure the HTTP request pipeline
app.UseForwardedHeaders();
app.UseMiddleware<GlobalExceptionMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(c =>
    {
        c.SwaggerEndpoint("/swagger/v1/swagger.json", "Ticket Show API v1");
        c.RoutePrefix = "swagger";
    });
}
else
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseCors(PresentationExtensions.CorsPolicyName);
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

// 3. Migrate database and seed RBAC metadata / optional demo data
using (var scope = app.Services.CreateScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var passwordHasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    var autoMigrate = app.Configuration.GetValue<bool>("Database:AutoMigrate", app.Environment.IsDevelopment());
    var seedDemoData = app.Configuration.GetValue<bool>("Database:SeedDemoData", app.Environment.IsDevelopment());

    try
    {
        if (autoMigrate)
        {
            await dbContext.Database.MigrateAsync();
        }

        if (seedDemoData)
        {
            await DatabaseSeeder.SeedDemoDataAsync(dbContext, passwordHasher);
        }
        else
        {
            await DatabaseSeeder.SeedRbacMetadataAsync(dbContext, passwordHasher);
        }

        await DatabaseSeeder.SeedInitialAdminIfConfiguredAsync(dbContext, passwordHasher, app.Configuration, logger);
    }
    catch (Exception ex)
    {
        logger.LogWarning(ex, "Could not apply automatic migration/seeding on startup (Database may not be running yet).");
    }
}

app.MapControllers();
app.MapHub<SeatHub>("/hubs/seats");

app.Run();
