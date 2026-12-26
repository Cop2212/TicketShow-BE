using System.Text.Json;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Helpers;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.Events.DTOs;
using TicketShow.Application.Features.Events.Queries;
using TicketShow.Domain.Entities;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.Events.Commands;

public record CreateEventFromBookingCommand : IRequest<ApiResponse<EventDetailDto>>
{
    public Guid VenueBookingId { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? Description { get; init; }
    public string? BannerUrl { get; init; }
    public DateTime SalesStartTime { get; init; }
    public DateTime SalesEndTime { get; init; }
    public List<ZonePricingInput> ZonePricings { get; init; } = new();
    public TicketingMode TicketingMode { get; init; } = TicketingMode.SeatedOnly;
    public bool SubmitForApproval { get; init; } = false;
}

public class CreateEventFromBookingCommandValidator : AbstractValidator<CreateEventFromBookingCommand>
{
    public CreateEventFromBookingCommandValidator()
    {
        RuleFor(x => x.VenueBookingId).NotEmpty();
        RuleFor(x => x.Title).NotEmpty().MaximumLength(255);
        RuleFor(x => x.SalesEndTime).GreaterThan(x => x.SalesStartTime).WithMessage("Thời gian đóng bán phải sau thời gian mở bán.");
        RuleForEach(x => x.ZonePricings).ChildRules(zp =>
        {
            zp.RuleFor(z => z.ZoneName).NotEmpty().MaximumLength(100);
            zp.RuleFor(z => z.Price).GreaterThanOrEqualTo(0).WithMessage("Giá vé phân khu không được âm.");
            zp.RuleFor(z => z.ColorHex)
                .MaximumLength(20)
                .When(z => !string.IsNullOrWhiteSpace(z.ColorHex))
                .WithMessage("Mã màu hạng vé tối đa 20 ký tự.");
        });
    }
}

public class CreateEventFromBookingCommandHandler : IRequestHandler<CreateEventFromBookingCommand, ApiResponse<EventDetailDto>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly ISender _mediator;
    private readonly ILogger<CreateEventFromBookingCommandHandler> _logger;
    private readonly IUserAccessCacheService? _accessCache;
    private readonly IAiCatalogCacheService? _aiCatalogCache;

    public CreateEventFromBookingCommandHandler(
        IAppDbContext context,
        ICurrentUserService currentUser,
        ISender mediator,
        ILogger<CreateEventFromBookingCommandHandler> logger,
        IUserAccessCacheService? accessCache = null,
        IAiCatalogCacheService? aiCatalogCache = null)
    {
        _context = context;
        _currentUser = currentUser;
        _mediator = mediator;
        _logger = logger;
        _accessCache = accessCache;
        _aiCatalogCache = aiCatalogCache;
    }

    public async Task<ApiResponse<EventDetailDto>> Handle(CreateEventFromBookingCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUser.UserId
            ?? throw new AppException("Vui lòng đăng nhập để tạo sự kiện từ đơn thuê địa điểm.", 401);

        var access = await UserAccessResolver.ResolveAsync(_currentUser, _accessCache, cancellationToken);
        if (!access.IsActive)
            throw new AppException("Tài khoản đã bị khóa hoặc không có quyền tạo sự kiện.", 403);

        var booking = await _context.VenueBookings
            .Include(b => b.Venue)
            .FirstOrDefaultAsync(b => b.Id == request.VenueBookingId, cancellationToken);

        if (booking == null)
            throw new NotFoundException("Đơn đặt thuê địa điểm", request.VenueBookingId);

        if (!access.IsAdmin && booking.OrganizerId != userId)
            throw new AppException("Bạn không có quyền tạo show diễn từ đơn thuê địa điểm của đơn vị khác.", 403);

        if (booking.Status != VenueBookingStatus.Confirmed)
            throw new AppException("Chỉ có thể tạo show diễn từ đơn thuê địa điểm đã được Chủ địa điểm XÁC NHẬN (Confirmed).", 400);

        if (booking.EventId.HasValue)
            throw new AppException("Đơn đặt địa điểm này đã được liên kết với một show diễn khác.", 400);

        var venue = booking.Venue ?? throw new AppException("Không tìm thấy thông tin địa điểm liên kết.", 404);

        if (venue.VenueType == VenueType.SeatedOnly && request.TicketingMode != TicketingMode.SeatedOnly)
            throw new AppException($"Địa điểm '{venue.Name}' là cơ sở thuần ghế ngồi, không hỗ trợ mô hình có vé đứng.", 400);

        if (venue.VenueType == VenueType.StandingOnly && request.TicketingMode != TicketingMode.StandingOnly)
            throw new AppException($"Địa điểm '{venue.Name}' là khu vực thuần vé đứng, không hỗ trợ mô hình ghế ngồi.", 400);

        var salesEndUtc = DateTimeHelper.ToUtc(request.SalesEndTime);
        if (salesEndUtc > booking.StartTime)
            throw new AppException("Thời gian đóng cổng bán vé không được sau thời gian bắt đầu sự kiện.", 400);

        var slug = await SlugGenerator.GenerateUniqueAsync(
            request.Title,
            (candidate, ct) => _context.Events.AnyAsync(e => e.Slug == candidate, ct),
            cancellationToken);

        Event ev;
        using (var transaction = await _context.BeginTransactionAsync(cancellationToken: cancellationToken))
        {
            try
            {
                ev = new Event
                {
                    OrganizerId = booking.OrganizerId,
                    VenueId = venue.Id,
                    VenueBookingId = booking.Id,
                    IsSeated = request.TicketingMode != TicketingMode.StandingOnly,
                    TicketingMode = request.TicketingMode,
                    Title = request.Title.Trim(),
                    Slug = slug,
                    Description = request.Description?.Trim(),
                    BannerUrl = request.BannerUrl?.Trim(),
                    VenueName = venue.Name,
                    VenueAddress = $"{venue.Address}, {venue.City}",
                    StartTime = booking.StartTime,
                    EndTime = booking.EndTime,
                    SalesStartTime = DateTimeHelper.ToUtc(request.SalesStartTime),
                    SalesEndTime = DateTimeHelper.ToUtc(request.SalesEndTime),
                    Status = request.SubmitForApproval ? EventStatus.PendingApproval : EventStatus.Draft
                };

                _context.Events.Add(ev);
                await _context.SaveChangesAsync(cancellationToken);

                booking.EventId = ev.Id;

                CloneVenueLayout(ev, venue, request);
                await _context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        }

        if (ev.Status == EventStatus.Published)
        {
            _aiCatalogCache?.Invalidate();
        }

        return await _mediator.Send(new GetEventDetailQuery(ev.Id.ToString()), cancellationToken);
    }

    private void CloneVenueLayout(Event ev, Venue venue, CreateEventFromBookingCommand request)
    {
        if (request.TicketingMode == TicketingMode.StandingOnly)
        {
            var defaultPrice = request.ZonePricings.FirstOrDefault()?.Price ?? 500000m;
            var standingCap = venue.StandingCapacity > 0 ? venue.StandingCapacity : venue.TotalCapacity;
            _context.TicketTiers.Add(new TicketTier
            {
                EventId = ev.Id,
                Name = "Standing General Admission",
                Price = defaultPrice,
                TotalQuantity = standingCap,
                SoldQuantity = 0,
                ColorHex = "#0284c7",
                IsStanding = true
            });
            return;
        }

        VenueLayoutModel? layout = null;
        if (!string.IsNullOrWhiteSpace(venue.MasterLayoutJson))
        {
            try
            {
                layout = JsonSerializer.Deserialize<VenueLayoutModel>(venue.MasterLayoutJson, JsonDefaults.CaseInsensitive);
            }
            catch (JsonException ex)
            {
                _logger.LogWarning(ex, "MasterLayoutJson không hợp lệ cho sự kiện {EventId}, chuyển sang hạng vé mặc định.", ev.Id);
            }
        }

        var pricingMap = request.ZonePricings
            .GroupBy(z => z.ZoneName.ToLower().Trim())
            .ToDictionary(g => g.Key, g => g.First());

        var seatedGenerated = false;

        if (layout?.Seats != null && layout.Seats.Count > 0)
        {
            var validSeats = layout.Seats.Where(s => !IsSpacerZone(s.Zone)).ToList();
            foreach (var group in validSeats.GroupBy(s => s.Zone))
            {
                pricingMap.TryGetValue(group.Key.ToLower().Trim(), out var customPricing);
                var tier = new TicketTier
                {
                    EventId = ev.Id,
                    Name = group.Key,
                    Price = customPricing?.Price ?? 500000m,
                    TotalQuantity = group.Count(),
                    SoldQuantity = 0,
                    ColorHex = !string.IsNullOrWhiteSpace(customPricing?.ColorHex) ? customPricing.ColorHex : "#00f0ff",
                    IsStanding = false
                };

                _context.TicketTiers.Add(tier);

                foreach (var s in group)
                {
                    _context.Seats.Add(new Seat
                    {
                        EventId = ev.Id,
                        TicketTier = tier,
                        TicketTierId = tier.Id,
                        RowName = s.Row,
                        SeatNumber = s.Number,
                        Status = SeatStatus.Available
                    });
                }
            }
            seatedGenerated = true;
        }
        else if (layout?.Zones != null && layout.Zones.Count > 0)
        {
            var seatsPerRow = layout.SeatsPerRow > 0 ? layout.SeatsPerRow : 10;
            foreach (var zone in layout.Zones)
            {
                pricingMap.TryGetValue(zone.Name.ToLower().Trim(), out var customPricing);
                var tier = new TicketTier
                {
                    EventId = ev.Id,
                    Name = zone.Name,
                    Price = customPricing?.Price ?? 500000m,
                    TotalQuantity = zone.Rows.Count * seatsPerRow,
                    SoldQuantity = 0,
                    ColorHex = !string.IsNullOrWhiteSpace(customPricing?.ColorHex)
                        ? customPricing.ColorHex
                        : (!string.IsNullOrWhiteSpace(zone.ColorHex) ? zone.ColorHex : "#00f0ff"),
                    IsStanding = false
                };

                _context.TicketTiers.Add(tier);

                foreach (var rowName in zone.Rows)
                {
                    for (int s = 1; s <= seatsPerRow; s++)
                    {
                        _context.Seats.Add(new Seat
                        {
                            EventId = ev.Id,
                            TicketTier = tier,
                            TicketTierId = tier.Id,
                            RowName = rowName,
                            SeatNumber = s.ToString("D2"),
                            Status = SeatStatus.Available
                        });
                    }
                }
            }
            seatedGenerated = true;
        }

        if (!seatedGenerated)
        {
            pricingMap.TryGetValue("general admission", out var gaPricing);
            gaPricing ??= request.ZonePricings.FirstOrDefault(z =>
                !z.ZoneName.Contains("fanzone", StringComparison.OrdinalIgnoreCase) &&
                !z.ZoneName.Contains("standing", StringComparison.OrdinalIgnoreCase));

            var fallbackSeatedCap = Math.Min(Math.Max(1, venue.SeatedCapacity > 0 ? venue.SeatedCapacity : venue.TotalCapacity), 200);
            var fallbackTier = new TicketTier
            {
                EventId = ev.Id,
                Name = gaPricing?.ZoneName ?? "General Admission",
                Price = gaPricing?.Price ?? 500000m,
                TotalQuantity = fallbackSeatedCap,
                SoldQuantity = 0,
                ColorHex = !string.IsNullOrWhiteSpace(gaPricing?.ColorHex) ? gaPricing.ColorHex : "#00f0ff",
                IsStanding = false
            };

            _context.TicketTiers.Add(fallbackTier);

            const string rows = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
            const int seatsPerRow = 10;
            int remaining = fallbackSeatedCap;
            int rIdx = 0;
            while (remaining > 0 && rIdx < rows.Length)
            {
                int inRow = Math.Min(seatsPerRow, remaining);
                var rowName = rows[rIdx].ToString();
                for (int s = 1; s <= inRow; s++)
                {
                    _context.Seats.Add(new Seat
                    {
                        EventId = ev.Id,
                        TicketTier = fallbackTier,
                        TicketTierId = fallbackTier.Id,
                        RowName = rowName,
                        SeatNumber = s.ToString("D2"),
                        Status = SeatStatus.Available
                    });
                }
                remaining -= inRow;
                rIdx++;
            }
        }

        if (request.TicketingMode == TicketingMode.Hybrid)
        {
            pricingMap.TryGetValue("fanzone", out var fzPricing);
            fzPricing ??= pricingMap.TryGetValue("standing", out var stPricing) ? stPricing : null;
            fzPricing ??= request.ZonePricings.FirstOrDefault(z =>
                z.ZoneName.Contains("fanzone", StringComparison.OrdinalIgnoreCase) ||
                z.ZoneName.Contains("standing", StringComparison.OrdinalIgnoreCase));
            var standingCap = venue.StandingCapacity > 0 ? venue.StandingCapacity : 200;

            _context.TicketTiers.Add(new TicketTier
            {
                EventId = ev.Id,
                Name = fzPricing?.ZoneName ?? "Fanzone Sân Cỏ (Vé Đứng)",
                Price = fzPricing?.Price ?? 550000m,
                TotalQuantity = standingCap,
                SoldQuantity = 0,
                ColorHex = !string.IsNullOrWhiteSpace(fzPricing?.ColorHex) ? fzPricing.ColorHex : "#10b981",
                IsStanding = true
            });
        }
    }

    private static bool IsSpacerZone(string? zoneName)
    {
        if (string.IsNullOrWhiteSpace(zoneName)) return false;
        var lower = zoneName.Trim().ToLowerInvariant();
        return lower.Contains("space") || lower.Contains("aisle");
    }
}
