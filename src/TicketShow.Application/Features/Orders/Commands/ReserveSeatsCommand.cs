using System.Text.Json;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Helpers;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.Orders.DTOs;
using TicketShow.Domain.Entities;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.Orders.Commands;

public record StandingTicketOrderInput(Guid TicketTierId, int Quantity);

public record ReserveSeatsCommand : IRequest<ApiResponse<ReservationResultDto>>
{
    public Guid EventId { get; init; }
    public List<Guid> SeatIds { get; init; } = new();
    public List<StandingTicketOrderInput> StandingTickets { get; init; } = new();
    public string CustomerName { get; init; } = string.Empty;
    public string CustomerEmail { get; init; } = string.Empty;
    public string? CustomerPhone { get; init; }
}

public class ReserveSeatsCommandValidator : AbstractValidator<ReserveSeatsCommand>
{
    public ReserveSeatsCommandValidator()
    {
        RuleFor(x => x.EventId).NotEmpty();
        RuleFor(x => x)
            .Must(x => (x.SeatIds != null && x.SeatIds.Count > 0) || (x.StandingTickets != null && x.StandingTickets.Count > 0))
            .WithMessage("Vui lòng chọn ít nhất 1 vị trí ghế ngồi hoặc 1 vé đứng.");

        RuleForEach(x => x.StandingTickets)
            .ChildRules(st =>
            {
                st.RuleFor(x => x.Quantity).InclusiveBetween(1, 10).WithMessage("Số lượng mỗi hạng vé đứng phải từ 1 đến 10.");
            });

        RuleFor(x => (long)(x.SeatIds != null ? x.SeatIds.Count : 0) + (x.StandingTickets != null ? x.StandingTickets.Sum(s => (long)s.Quantity) : 0L))
            .InclusiveBetween(1L, 10L)
            .WithMessage("Mỗi lần đặt chỉ được chọn tối đa từ 1 đến 10 vé để chống đầu cơ vé.");

        RuleFor(x => x.CustomerName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.CustomerEmail).NotEmpty().EmailAddress().MaximumLength(150);
        RuleFor(x => x.CustomerPhone).MaximumLength(20).When(x => !string.IsNullOrWhiteSpace(x.CustomerPhone));
    }
}

public class ReserveSeatsCommandHandler : IRequestHandler<ReserveSeatsCommand, ApiResponse<ReservationResultDto>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly ILockService _lockService;
    private readonly ISeatHubService _seatHubService;
    private readonly IStandingHoldService _standingHoldService;
    private readonly IQrSignatureService _qrService;
    private readonly ILogger<ReserveSeatsCommandHandler> _logger;

    public ReserveSeatsCommandHandler(
        IAppDbContext context,
        ICurrentUserService currentUser,
        ILockService lockService,
        ISeatHubService seatHubService,
        IStandingHoldService standingHoldService,
        IQrSignatureService qrService,
        ILogger<ReserveSeatsCommandHandler> logger)
    {
        _context = context;
        _currentUser = currentUser;
        _lockService = lockService;
        _seatHubService = seatHubService;
        _standingHoldService = standingHoldService;
        _qrService = qrService;
        _logger = logger;
    }

    public async Task<ApiResponse<ReservationResultDto>> Handle(ReserveSeatsCommand request, CancellationToken cancellationToken)
    {
        // Đảm bảo tài khoản khách hệ thống tồn tại trước khi biến đổi bất kỳ thực thể giữ chỗ nào
        var customerId = _currentUser.UserId;
        if (!customerId.HasValue)
        {
            const string guestSystemEmail = "guest@ticketshow.vn";
            var guestUser = await _context.Users.FirstOrDefaultAsync(u => u.Email == guestSystemEmail, cancellationToken);
            if (guestUser == null)
            {
                guestUser = new User
                {
                    Email = guestSystemEmail,
                    PasswordHash = "SYSTEM_GUEST_DISABLED",
                    FullName = "Khách Vãng Lai (System)",
                    Role = UserRole.Customer,
                    IsActive = false
                };
                _context.Users.Add(guestUser);
                await _context.SaveChangesAsync(cancellationToken);
            }
            customerId = guestUser.Id;
        }

        var ev = await _context.Events
            .Include(e => e.TicketTiers)
            .FirstOrDefaultAsync(e => e.Id == request.EventId, cancellationToken);

        if (ev == null)
            throw new NotFoundException("Sự kiện", request.EventId);

        if (ev.Status != EventStatus.Published)
            throw new AppException("Sự kiện này hiện chưa mở bán hoặc đã đóng cổng bán vé.", 400);

        var now = DateTime.UtcNow;
        if (ev.SalesStartTime > new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc) && now < ev.SalesStartTime)
            throw new AppException("Sự kiện này chưa tới thời gian mở bán vé.", 400);
        if (ev.SalesEndTime > new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc) && now > ev.SalesEndTime)
            throw new AppException("Đã quá thời gian mở bán vé của sự kiện này.", 400);

        var hasSeats = request.SeatIds != null && request.SeatIds.Count > 0;
        var hasStanding = request.StandingTickets != null && request.StandingTickets.Any(s => s.Quantity > 0);

        if (ev.TicketingMode == TicketingMode.SeatedOnly)
        {
            if (!hasSeats)
                throw new AppException("Sự kiện này là show thuần ghế ngồi. Vui lòng chọn ghế trên sơ đồ 2D.", 400);
            if (hasStanding)
                throw new AppException("Sự kiện này là show thuần ghế ngồi, không hỗ trợ đặt vé đứng.", 400);
        }
        if (ev.TicketingMode == TicketingMode.StandingOnly)
        {
            if (!hasStanding)
                throw new AppException("Sự kiện này là show thuần vé đứng tự do. Vui lòng chọn số lượng vé cần đặt.", 400);
            if (hasSeats)
                throw new AppException("Sự kiện này là show thuần vé đứng, không hỗ trợ chọn ghế ngồi.", 400);
        }

        var distinctSeatIds = new List<Guid>();
        var requestedSeats = new List<Seat>();
        if (request.SeatIds != null && request.SeatIds.Count > 0)
        {
            distinctSeatIds = request.SeatIds.Distinct().OrderBy(id => id).ToList();
            requestedSeats = await _context.Seats
                .AsNoTracking()
                .Include(s => s.TicketTier)
                .Where(s => s.EventId == ev.Id && distinctSeatIds.Contains(s.Id))
                .OrderBy(s => s.Id)
                .ToListAsync(cancellationToken);

            if (requestedSeats.Count != distinctSeatIds.Count)
                throw new AppException("Một số ghế yêu cầu không tồn tại trong sự kiện.", 400);
        }

        var orderCode = CodeGenerator.GenerateOrderCode();
        var lockOwnerId = orderCode;
        var lockedSuccessKeys = new List<Guid>();
        var standingSnapshot = new List<StandingHoldSnapshot>();
        var updatedStandingTiers = new List<TicketTier>();
        var reclaimedExtraSeats = new List<(Guid EventId, Guid SeatId, string OwnerCode)>();
        Order order;
        DateTime expiresAt;

        using (var transaction = await _context.BeginTransactionAsync(cancellationToken: cancellationToken))
        {
            try
            {
                // 1. Thu hồi dứt điểm các đơn hàng quá hạn (theo thứ tự xác định) trước khi giữ chỗ mới để giảm nguy cơ khóa chéo
                var staleOrderCodes = requestedSeats
                    .Where(s => s.Status == SeatStatus.Locked
                                && (!s.LockedUntil.HasValue || s.LockedUntil.Value <= now)
                                && !string.IsNullOrWhiteSpace(s.LockedBySessionId))
                    .Select(s => s.LockedBySessionId!)
                    .Distinct()
                    .OrderBy(c => c, StringComparer.Ordinal)
                    .ToList();

                foreach (var staleCode in staleOrderCodes)
                {
                    var staleOrderMeta = await _context.Orders
                        .AsNoTracking()
                        .Where(o => o.OrderCode == staleCode && o.PaymentStatus == PaymentStatus.Pending)
                        .Select(o => new { o.Id, o.OrderCode })
                        .FirstOrDefaultAsync(cancellationToken);

                    if (staleOrderMeta == null) continue;

                    var transitioned = await _context.TryTransitionOrderStatusAsync(
                        staleOrderMeta.Id, PaymentStatus.Pending, PaymentStatus.Failed, cancellationToken);

                    if (!transitioned) continue;

                    var trackedStaleOrder = await _context.Orders.FirstAsync(o => o.Id == staleOrderMeta.Id, cancellationToken);
                    var revertedTiers = await _standingHoldService.RevertStandingHoldsAsync(trackedStaleOrder, cancellationToken);
                    updatedStandingTiers.AddRange(revertedTiers);

                    var otherSeatsOfStale = await _context.Seats
                        .Where(s => s.LockedBySessionId == staleCode
                                    && s.Status == SeatStatus.Locked
                                    && !distinctSeatIds.Contains(s.Id))
                        .ToListAsync(cancellationToken);

                    foreach (var otherSeat in otherSeatsOfStale)
                    {
                        reclaimedExtraSeats.Add((otherSeat.EventId, otherSeat.Id, staleCode));
                        otherSeat.Status = SeatStatus.Available;
                        otherSeat.LockedUntil = null;
                        otherSeat.LockedBySessionId = null;
                        otherSeat.LockedByUserId = null;
                    }
                }

                // 2. Giữ chỗ vé đứng theo thứ tự TicketTierId tăng dần để ngăn deadlock 40P01
                decimal standingTotal = 0;

                if (request.StandingTickets != null && request.StandingTickets.Count > 0)
                {
                    var orderedStanding = request.StandingTickets
                        .Where(s => s.Quantity > 0)
                        .GroupBy(s => s.TicketTierId)
                        .Select(g => new StandingTicketOrderInput(g.Key, g.Sum(x => x.Quantity)))
                        .OrderBy(s => s.TicketTierId)
                        .ToList();

                    foreach (var st in orderedStanding)
                    {
                        var tier = ev.TicketTiers.FirstOrDefault(t => t.Id == st.TicketTierId);
                        if (tier == null)
                            throw new AppException("Hạng vé đứng yêu cầu không tồn tại.", 400);

                        if (ev.TicketingMode != TicketingMode.StandingOnly && !tier.IsStanding)
                            throw new AppException($"Hạng vé '{tier.Name}' là hạng ghế ngồi, vui lòng chọn trực tiếp trên sơ đồ 2D.", 400);

                        var reserved = await _context.TryReserveStandingTierHoldAsync(tier.Id, st.Quantity, cancellationToken);
                        if (!reserved)
                        {
                            var freshTier = await _context.TicketTiers
                                .AsNoTracking()
                                .Where(t => t.Id == tier.Id)
                                .Select(t => new { t.TotalQuantity, t.SoldQuantity, t.HoldQuantity })
                                .FirstOrDefaultAsync(cancellationToken);
                            var availableStock = freshTier != null
                                ? Math.Max(0, freshTier.TotalQuantity - (freshTier.SoldQuantity + freshTier.HoldQuantity))
                                : 0;
                            throw new AppException($"Hạng vé '{tier.Name}' chỉ còn {availableStock} vé khả dụng, không đủ số lượng yêu cầu.", 409);
                        }

                        updatedStandingTiers.Add(tier);

                        standingTotal += tier.Price * st.Quantity;
                        standingSnapshot.Add(new StandingHoldSnapshot(
                            TierId: tier.Id,
                            TierName: tier.Name,
                            Quantity: st.Quantity,
                            UnitPrice: tier.Price
                        ));
                    }
                }

                foreach (var seat in requestedSeats)
                {
                    if (seat.Status == SeatStatus.Sold)
                    {
                        throw new AppException($"Ghế {seat.RowName}{seat.SeatNumber} đã được bán.", 409);
                    }

                    if (seat.Status == SeatStatus.Locked && seat.LockedUntil.HasValue && seat.LockedUntil.Value > now)
                    {
                        throw new AppException($"Ghế {seat.RowName}{seat.SeatNumber} đang có người khác giữ chỗ. Vui lòng chọn ghế khác.", 409);
                    }

                    var acquired = await _lockService.LockSeatAsync(ev.Id, seat.Id, lockOwnerId, TimeSpan.FromMinutes(5));
                    if (!acquired)
                    {
                        throw new AppException($"Ghế {seat.RowName}{seat.SeatNumber} đang có người khác chọn giữ chỗ. Vui lòng chọn ghế khác.", 409);
                    }

                    lockedSuccessKeys.Add(seat.Id);
                }

                decimal seatsTotal = requestedSeats.Sum(s => s.TicketTier?.Price ?? 0);
                decimal totalAmount = seatsTotal + standingTotal;
                expiresAt = DateTime.UtcNow.AddMinutes(5);

                if (distinctSeatIds.Count > 0)
                {
                    var dbLocked = await _context.TryAcquireSeatLocksAsync(
                        ev.Id,
                        distinctSeatIds,
                        customerId.Value,
                        orderCode,
                        expiresAt,
                        now,
                        cancellationToken);

                    if (!dbLocked)
                    {
                        throw new AppException("Một hoặc nhiều ghế vừa có người khác chọn giữ chỗ. Vui lòng chọn ghế khác.", 409);
                    }
                }

                order = new Order
                {
                    EventId = ev.Id,
                    OrderCode = orderCode,
                    CustomerId = customerId.Value,
                    CustomerName = request.CustomerName.Trim(),
                    CustomerEmail = request.CustomerEmail.Trim().ToLower(),
                    CustomerPhone = request.CustomerPhone?.Trim(),
                    TotalAmount = totalAmount,
                    PaymentStatus = PaymentStatus.Pending,
                    ExpiresAt = expiresAt,
                    ReservedItemsJson = standingSnapshot.Count > 0 ? JsonSerializer.Serialize(standingSnapshot) : null
                };

                _context.Orders.Add(order);

                await _context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);

                foreach (var seatId in lockedSuccessKeys)
                {
                    try
                    {
                        await _lockService.ReleaseSeatLockAsync(ev.Id, seatId, lockOwnerId);
                    }
                    catch (Exception releaseEx)
                    {
                        _logger.LogWarning(releaseEx, "Không thể giải phóng khóa Redis cho ghế {SeatId} khi hoàn tác đơn {OrderCode}", seatId, orderCode);
                    }
                }

                throw;
            }
        }

        if (reclaimedExtraSeats.Count > 0)
        {
            foreach (var extraSeat in reclaimedExtraSeats)
            {
                try
                {
                    await _lockService.ReleaseSeatLockAsync(extraSeat.EventId, extraSeat.SeatId, extraSeat.OwnerCode);
                }
                catch
                {
                    // best effort cleanup
                }
            }

            try
            {
                await _seatHubService.NotifySeatsReleasedAsync(ev.Id, reclaimedExtraSeats.Select(s => s.SeatId), cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Lỗi phát sóng SignalR NotifySeatsReleased khi thu hồi ghế quá hạn cho sự kiện {EventId}", ev.Id);
            }
        }

        if (requestedSeats.Count > 0)
        {
            try
            {
                await _seatHubService.NotifySeatsLockedAsync(ev.Id, requestedSeats.Select(s => s.Id), 300, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Lỗi phát sóng SignalR NotifySeatsLocked cho sự kiện {EventId}", ev.Id);
            }
        }
        if (updatedStandingTiers.Count > 0)
        {
            await _standingHoldService.BroadcastStandingQuotasAsync(ev.Id, updatedStandingTiers.DistinctBy(t => t.Id), cancellationToken);
        }

        var resultSeats = new List<ReservedSeatItemDto>();
        foreach (var s in requestedSeats)
        {
            resultSeats.Add(new ReservedSeatItemDto(
                s.Id,
                $"{s.RowName}{s.SeatNumber}",
                s.TicketTier?.Name ?? "General",
                s.TicketTier?.Price ?? 0
            ));
        }

        foreach (var st in standingSnapshot)
        {
            resultSeats.Add(new ReservedSeatItemDto(
                st.TierId,
                $"{st.TierName} (Vé đứng x{st.Quantity})",
                st.TierName,
                st.UnitPrice * st.Quantity
            ));
        }

        var accessToken = _qrService.GenerateOrderAccessToken(
            order.OrderCode,
            order.CustomerEmail,
            DateTime.UtcNow.AddHours(24));

        var result = new ReservationResultDto(
            order.Id,
            order.OrderCode,
            order.TotalAmount,
            expiresAt,
            300,
            resultSeats,
            accessToken
        );

        return ApiResponse<ReservationResultDto>.Ok(result, "Giữ chỗ thành công. Vui lòng thanh toán trong vòng 5 phút.");
    }
}
