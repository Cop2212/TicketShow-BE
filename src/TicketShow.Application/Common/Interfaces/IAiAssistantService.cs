using TicketShow.Application.Features.Ai.DTOs;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Common.Interfaces;

public record AiCatalogTierInfo(
    string Name,
    decimal Price,
    int RemainingQuantity,
    bool IsStanding);

public record AiCatalogEventInfo(
    Guid Id,
    string Title,
    string Slug,
    string VenueName,
    string VenueAddress,
    DateTime StartTime,
    DateTime EndTime,
    decimal MinPrice,
    decimal MaxPrice,
    int RemainingTickets,
    string? BannerUrl,
    TicketingMode TicketingMode,
    IReadOnlyList<AiCatalogTierInfo> Tiers);

public record AiPromptContext(
    string CurrentRoute,
    string RoleSummary,
    bool IsAuthenticated,
    IReadOnlyList<string> AllowedAdminRoutes,
    AiCatalogEventInfo? CurrentEvent,
    IReadOnlyList<AiCatalogEventInfo> CatalogEvents,
    string UserMessage,
    IReadOnlyList<AiChatHistoryItemDto> History);

public record AiRawGuidanceResult(
    string Reply,
    IReadOnlyList<string> SuggestedEventSlugs,
    IReadOnlyList<AiQuickActionDto> QuickActions,
    IReadOnlyList<string> FollowUpPrompts,
    string Model,
    AiUiPreferenceActionDto? UiAction = null);

public interface IAiAssistantService
{
    Task<AiRawGuidanceResult?> GenerateGuidanceAsync(
        AiPromptContext context,
        CancellationToken cancellationToken = default);
}
