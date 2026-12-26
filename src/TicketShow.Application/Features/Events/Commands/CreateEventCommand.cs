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

public record CreateEventCommand : IRequest<ApiResponse<EventDetailDto>>
{
    public string Title { get; init; } = string.Empty;
    public string? Description { get; init; }
    public string? BannerUrl { get; init; }
    public string VenueName { get; init; } = string.Empty;
    public string? VenueAddress { get; init; }
    public DateTime StartTime { get; init; }
    public DateTime EndTime { get; init; }
    public DateTime SalesStartTime { get; init; }
    public DateTime SalesEndTime { get; init; }
    public List<CreateTicketTierInput> TicketTiers { get; init; } = new();
    public int? GenerateRowsCount { get; init; }
    public int? GenerateSeatsPerRow { get; init; }
    public Guid? VenueId { get; init; }
    public Guid? VenueBookingId { get; init; }
    public bool IsSeated { get; init; } = true;
    public TicketingMode TicketingMode { get; init; } = TicketingMode.SeatedOnly;
    public EventStatus InitialStatus { get; init; } = EventStatus.Published;
}

public class CreateEventCommandValidator : AbstractValidator<CreateEventCommand>
{
    public CreateEventCommandValidator()
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(255);
        RuleFor(x => x.VenueName).NotEmpty().MaximumLength(255);
        RuleFor(x => x.StartTime)
            .Must(dt => DateTimeHelper.ToUtc(dt) > DateTime.UtcNow.AddMinutes(-5))
            .WithMessage("Thời gian bắt đầu biểu diễn phải ở tương lai.");
        RuleFor(x => x.EndTime).GreaterThan(x => x.StartTime).WithMessage("Thời gian kết thúc phải sau thời gian bắt đầu.");
        RuleFor(x => x.SalesEndTime)
            .GreaterThan(x => x.SalesStartTime).WithMessage("Thời gian đóng bán phải sau thời gian mở bán.")
            .LessThanOrEqualTo(x => x.StartTime).WithMessage("Thời gian đóng bán không được sau giờ bắt đầu show.");
        RuleFor(x => x.TicketTiers).NotEmpty().WithMessage("Phải có ít nhất 1 hạng vé.");
        RuleForEach(x => x.TicketTiers).ChildRules(tier =>
        {
            tier.RuleFor(t => t.Name).NotEmpty().MaximumLength(100);
            tier.RuleFor(t => t.Price).GreaterThanOrEqualTo(0);
            tier.RuleFor(t => t.TotalQuantity).GreaterThan(0);
            tier.RuleFor(t => t.ColorHex).MaximumLength(20).When(t => !string.IsNullOrWhiteSpace(t.ColorHex));
        });
    }
}

public class CreateEventCommandHandler : IRequestHandler<CreateEventCommand, ApiResponse<EventDetailDto>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly ISender _mediator;
    private readonly ILogger<CreateEventCommandHandler> _logger;
    private readonly IUserAccessCacheService? _accessCache;
    private readonly IAiCatalogCacheService? _aiCatalogCache;

    public CreateEventCommandHandler(
        IAppDbContext context,
        ICurrentUserService currentUser,
        ISender mediator,
        ILogger<CreateEventCommandHandler> logger,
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

    public async Task<ApiResponse<EventDetailDto>> Handle(CreateEventCommand request, CancellationToken cancellationToken)
    {
        var organizerId = _currentUser.UserId
            ?? throw new AppException("Vui lòng đăng nhập để tạo sự kiện.", 401);

        var access = await UserAccessResolver.ResolveAsync(_currentUser, _accessCache, cancellationToken);
        if (!access.IsActive)
            throw new AppException("Tài khoản đã bị khóa hoặc không có quyền tạo sự kiện.", 403);

        var isAdmin = access.IsAdmin;

        Venue? venue = null;
        if (request.VenueId.HasValue)
        {
            venue = await _context.Venues.FirstOrDefaultAsync(v => v.Id == request.VenueId.Value, cancellationToken)
                ?? throw new NotFoundException("Địa điểm", request.VenueId.Value);

            if (venue.Status != VenueStatus.Approved)
                throw new AppException("Địa điểm này chưa được phê duyệt để tổ chức sự kiện.", 400);

            ValidateVenueCompatibility(venue, request);
        }

        VenueBooking? booking = null;
        if (request.VenueBookingId.HasValue)
        {
            booking = await _context.VenueBookings.FirstOrDefaultAsync(b => b.Id == request.VenueBookingId.Value, cancellationToken)
                ?? throw new NotFoundException("Đơn đặt thuê địa điểm", request.VenueBookingId.Value);

            if (!isAdmin && booking.OrganizerId != organizerId)
                throw new AppException("Bạn không có quyền liên kết đơn thuê địa điểm của đơn vị khác.", 403);

            if (booking.Status != VenueBookingStatus.Confirmed)
                throw new AppException("Đơn đặt thuê địa điểm chưa được xác nhận.", 400);

            if (booking.EventId.HasValue)
                throw new AppException("Đơn đặt thuê địa điểm này đã liên kết với show diễn khác.", 409);

            if (request.VenueId.HasValue && booking.VenueId != request.VenueId.Value)
                throw new AppException("Địa điểm sự kiện không khớp với đơn đặt thuê địa điểm.", 400);
        }

        var slug = await SlugGenerator.GenerateUniqueAsync(
            request.Title,
            (candidate, ct) => _context.Events.AnyAsync(e => e.Slug == candidate, ct),
            cancellationToken);

        var effectiveStatus = request.InitialStatus;
        if (!isAdmin && effectiveStatus != EventStatus.Draft && effectiveStatus != EventStatus.PendingApproval)
        {
            effectiveStatus = EventStatus.PendingApproval;
        }

        Event ev;
        using (var transaction = await _context.BeginTransactionAsync(cancellationToken: cancellationToken))
        {
            try
            {
                ev = new Event
                {
                    OrganizerId = organizerId,
                    VenueId = request.VenueId,
                    VenueBookingId = request.VenueBookingId,
                    IsSeated = request.TicketingMode != TicketingMode.StandingOnly,
                    TicketingMode = request.TicketingMode,
                    Title = request.Title.Trim(),
                    Slug = slug,
                    Description = request.Description,
                    BannerUrl = request.BannerUrl,
                    VenueName = request.VenueName.Trim(),
                    VenueAddress = request.VenueAddress?.Trim(),
                    StartTime = DateTimeHelper.ToUtc(request.StartTime),
                    EndTime = DateTimeHelper.ToUtc(request.EndTime),
                    SalesStartTime = DateTimeHelper.ToUtc(request.SalesStartTime),
                    SalesEndTime = DateTimeHelper.ToUtc(request.SalesEndTime),
                    Status = effectiveStatus
                };

                _context.Events.Add(ev);

                foreach (var tierInput in request.TicketTiers)
                {
                    ev.TicketTiers.Add(new TicketTier
                    {
                        EventId = ev.Id,
                        Name = tierInput.Name,
                        Price = tierInput.Price,
                        TotalQuantity = tierInput.TotalQuantity,
                        SoldQuantity = 0,
                        ColorHex = string.IsNullOrWhiteSpace(tierInput.ColorHex) ? "#00f0ff" : tierInput.ColorHex,
                        IsStanding = request.TicketingMode == TicketingMode.StandingOnly
                                     || (request.TicketingMode == TicketingMode.Hybrid && tierInput.IsStanding)
                    });
                }

                await _context.SaveChangesAsync(cancellationToken);

                if (booking != null)
                {
                    booking.EventId = ev.Id;
                    await _context.SaveChangesAsync(cancellationToken);
                }

                if (ev.IsSeated)
                {
                    await GenerateSeatsAsync(ev, venue, request, cancellationToken);
                }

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

    private static void ValidateVenueCompatibility(Venue venue, CreateEventCommand request)
    {
        if (venue.VenueType == VenueType.SeatedOnly && request.TicketingMode != TicketingMode.SeatedOnly)
        {
            throw new AppException($"Địa điểm '{venue.Name}' là cơ sở thuần ghế ngồi, không hỗ trợ tổ chức show có vé đứng.", 400);
        }
        if (venue.VenueType == VenueType.StandingOnly && request.TicketingMode != TicketingMode.StandingOnly)
        {
            throw new AppException($"Địa điểm '{venue.Name}' là khu vực thuần vé đứng ngoài trời, không hỗ trợ tổ chức show có ghế ngồi.", 400);
        }

        bool IsEffectiveStanding(CreateTicketTierInput t) =>
            request.TicketingMode == TicketingMode.StandingOnly ||
            (request.TicketingMode == TicketingMode.Hybrid && t.IsStanding);

        int totalStandingRequested = request.TicketTiers
            .Where(IsEffectiveStanding)
            .Sum(t => t.TotalQuantity);

        if (venue.StandingCapacity > 0 && totalStandingRequested > venue.StandingCapacity)
        {
            throw new AppException($"Tổng số vé đứng phát hành ({totalStandingRequested:N0} vé) vượt quá hạn mức tối đa cho phép của địa điểm ({venue.StandingCapacity:N0} vé).", 400);
        }

        bool hasMasterLayout = HasValidSeatLayout(venue.MasterLayoutJson);
        if (!hasMasterLayout)
        {
            int totalSeatedRequested = request.TicketTiers
                .Where(t => !IsEffectiveStanding(t))
                .Sum(t => t.TotalQuantity);

            if (venue.SeatedCapacity > 0 && totalSeatedRequested > venue.SeatedCapacity)
            {
                throw new AppException($"Tổng số ghế phát hành ({totalSeatedRequested:N0} ghế) vượt quá số ghế thiết kế của địa điểm ({venue.SeatedCapacity:N0} ghế).", 400);
            }
        }
    }

    private static bool HasValidSeatLayout(string? masterLayoutJson)
    {
        if (string.IsNullOrWhiteSpace(masterLayoutJson)) return false;
        try
        {
            var layout = JsonSerializer.Deserialize<VenueLayoutModel>(masterLayoutJson, JsonDefaults.CaseInsensitive);
            return (layout?.Seats != null && layout.Seats.Count > 0) ||
                   (layout?.Zones != null && layout.Zones.Count > 0);
        }
        catch
        {
            return false;
        }
    }

    private async Task GenerateSeatsAsync(Event ev, Venue? venue, CreateEventCommand request, CancellationToken cancellationToken)
    {
        var seatedTiers = ev.TicketTiers.Where(t => !t.IsStanding).ToList();
        if (seatedTiers.Count == 0) return;

        bool layoutGenerated = false;

        if (venue != null && !string.IsNullOrWhiteSpace(venue.MasterLayoutJson))
        {
            VenueLayoutModel? layout = null;
            try
            {
                layout = JsonSerializer.Deserialize<VenueLayoutModel>(venue.MasterLayoutJson, JsonDefaults.CaseInsensitive);
            }
            catch (JsonException ex)
            {
                _logger.LogWarning(ex, "Không thể parse MasterLayoutJson của địa điểm {VenueId}, chuyển sang tạo ma trận mặc định.", venue.Id);
            }

            if (layout?.Seats != null && layout.Seats.Count > 0)
            {
                var validSeats = layout.Seats.Where(s => !IsSpacerZone(s.Zone)).ToList();
                var fallbackTier = seatedTiers.First();
                var tierMap = seatedTiers
                    .GroupBy(t => t.Name.ToLower().Trim())
                    .ToDictionary(g => g.Key, g => g.First());
                var tierCounts = new Dictionary<Guid, int>();

                foreach (var s in validSeats)
                {
                    tierMap.TryGetValue(s.Zone.ToLower().Trim(), out var assignedTier);
                    var targetTier = assignedTier ?? fallbackTier;
                    tierCounts[targetTier.Id] = tierCounts.GetValueOrDefault(targetTier.Id) + 1;

                    _context.Seats.Add(new Seat
                    {
                        EventId = ev.Id,
                        TicketTierId = targetTier.Id,
                        RowName = s.Row,
                        SeatNumber = s.Number,
                        Status = SeatStatus.Available
                    });
                }

                foreach (var t in seatedTiers)
                {
                    if (tierCounts.TryGetValue(t.Id, out var actualCount) && actualCount > 0)
                    {
                        t.TotalQuantity = actualCount;
                    }
                }

                await _context.SaveChangesAsync(cancellationToken);
                layoutGenerated = true;
            }
            else if (layout?.Zones != null && layout.Zones.Count > 0)
            {
                var seatsPerRow = layout.SeatsPerRow > 0 ? layout.SeatsPerRow : 10;
                var fallbackTier = seatedTiers.First();
                var tierMap = seatedTiers
                    .GroupBy(t => t.Name.ToLower().Trim())
                    .ToDictionary(g => g.Key, g => g.First());
                var tierCounts = new Dictionary<Guid, int>();

                foreach (var zone in layout.Zones)
                {
                    tierMap.TryGetValue(zone.Name.ToLower().Trim(), out var assignedTier);
                    var targetTier = assignedTier ?? fallbackTier;

                    foreach (var rowName in zone.Rows)
                    {
                        for (int s = 1; s <= seatsPerRow; s++)
                        {
                            tierCounts[targetTier.Id] = tierCounts.GetValueOrDefault(targetTier.Id) + 1;
                            _context.Seats.Add(new Seat
                            {
                                EventId = ev.Id,
                                TicketTierId = targetTier.Id,
                                RowName = rowName,
                                SeatNumber = s.ToString("D2"),
                                Status = SeatStatus.Available
                            });
                        }
                    }
                }

                foreach (var t in seatedTiers)
                {
                    if (tierCounts.TryGetValue(t.Id, out var actualCount) && actualCount > 0)
                    {
                        t.TotalQuantity = actualCount;
                    }
                }

                await _context.SaveChangesAsync(cancellationToken);
                layoutGenerated = true;
            }
        }

        if (!layoutGenerated && request.GenerateRowsCount > 0 && request.GenerateSeatsPerRow > 0)
        {
            const string rows = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
            var rowCount = Math.Min(request.GenerateRowsCount.Value, 10);
            var seatsPerRow = Math.Min(request.GenerateSeatsPerRow.Value, 20);
            var fallbackTierCounts = new Dictionary<Guid, int>();

            for (int r = 0; r < rowCount; r++)
            {
                var rowName = rows[r].ToString();
                var assignedTier = seatedTiers.Count == 1
                    ? seatedTiers[0]
                    : (r < 2 ? seatedTiers[0] : seatedTiers[1 + ((r - 2) % (seatedTiers.Count - 1))]);

                for (int s = 1; s <= seatsPerRow; s++)
                {
                    fallbackTierCounts[assignedTier.Id] = fallbackTierCounts.GetValueOrDefault(assignedTier.Id) + 1;
                    _context.Seats.Add(new Seat
                    {
                        EventId = ev.Id,
                        TicketTierId = assignedTier.Id,
                        RowName = rowName,
                        SeatNumber = s.ToString("D2"),
                        Status = SeatStatus.Available
                    });
                }
            }

            foreach (var t in seatedTiers)
            {
                if (fallbackTierCounts.TryGetValue(t.Id, out var actualCount) && actualCount > 0)
                {
                    t.TotalQuantity = actualCount;
                }
            }

            await _context.SaveChangesAsync(cancellationToken);
        }
    }

    private static bool IsSpacerZone(string? zoneName)
    {
        if (string.IsNullOrWhiteSpace(zoneName)) return false;
        var lower = zoneName.Trim().ToLowerInvariant();
        return lower.Contains("space") || lower.Contains("aisle");
    }
}
