using TicketShow.Domain.Entities;

namespace TicketShow.Application.Common.Interfaces;

public interface IStandingHoldService
{
    /// <summary>
    /// Deserialize danh sách vé đứng đang giữ chỗ từ ReservedItemsJson.
    /// </summary>
    List<TicketShow.Application.Features.Orders.DTOs.StandingHoldSnapshot> DeserializeHolds(string? reservedItemsJson);

    /// <summary>
    /// Hoàn trả HoldQuantity của các hạng vé đứng trong đơn (chạy bên trong DB transaction trước SaveChangesAsync).
    /// Trả về danh sách TicketTier đã cập nhật để broadcast SignalR sau khi commit.
    /// </summary>
    Task<List<TicketTier>> RevertStandingHoldsAsync(Order order, CancellationToken cancellationToken = default);

    /// <summary>
    /// Chuyển đổi HoldQuantity sang SoldQuantity cho các hạng vé đứng khi đơn thanh toán thành công (chạy bên trong DB transaction).
    /// </summary>
    Task<(List<TicketShow.Application.Features.Orders.DTOs.StandingHoldSnapshot> Holds, List<TicketTier> UpdatedTiers)> CommitStandingHoldsToSoldAsync(
        Order order,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Broadcast biến động quota vé đứng qua SignalR (chạy SAU KHI DB commit thành công, không throw lỗi làm rollback giao dịch).
    /// </summary>
    Task BroadcastStandingQuotasAsync(Guid eventId, IEnumerable<TicketTier> updatedTiers, CancellationToken cancellationToken = default);
}
