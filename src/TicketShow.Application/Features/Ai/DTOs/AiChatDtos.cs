using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.Ai.DTOs;

public record AiChatHistoryItemDto(
    string Role,
    string Content);

public record AiChatRequestDto(
    string Message,
    string? CurrentRoute = null,
    List<AiChatHistoryItemDto>? History = null);

public record AiSuggestedEventDto(
    Guid Id,
    string Title,
    string Slug,
    string VenueName,
    DateTime StartTime,
    decimal MinPrice,
    decimal MaxPrice,
    int RemainingTickets,
    string? BannerUrl,
    TicketingMode TicketingMode);

public record AiQuickActionDto(
    string Label,
    string Route);

public record AiUiPreferenceActionDto(
    string? Style = null,
    string? Palette = null,
    string? Shape = null,
    string? FontScale = null,
    bool? ReducedMotion = null,
    bool? HighContrast = null,
    bool ResetToDefault = false,
    string? HeaderStyle = null,
    string? Backdrop = null,
    string? HeroLayout = null,
    string? CardLayout = null,
    string? FontStyle = null);

public record AiChatResponseDto(
    string Reply,
    List<AiSuggestedEventDto> SuggestedEvents,
    List<AiQuickActionDto> QuickActions,
    List<string> FollowUpPrompts,
    bool IsFallback,
    string Model,
    AiUiPreferenceActionDto? UiAction = null);
