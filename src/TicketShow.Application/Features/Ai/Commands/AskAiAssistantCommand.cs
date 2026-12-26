using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketShow.Application.Common.Helpers;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.Ai.DTOs;
using TicketShow.Application.Features.Ai.Helpers;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.Ai.Commands;

public record AskAiAssistantCommand(
    string Message,
    string? CurrentRoute = null,
    List<AiChatHistoryItemDto>? History = null) : IRequest<ApiResponse<AiChatResponseDto>>;

public class AskAiAssistantCommandValidator : AbstractValidator<AskAiAssistantCommand>
{
    public AskAiAssistantCommandValidator()
    {
        RuleFor(x => x.Message)
            .Must(m => !string.IsNullOrWhiteSpace(m))
            .WithMessage("Vui lòng nhập câu hỏi hoặc nội dung cần hỗ trợ.")
            .Must(m => string.IsNullOrWhiteSpace(m) || m.Trim().Length <= 500)
            .WithMessage("Câu hỏi không được vượt quá 500 ký tự.");

        RuleFor(x => x.CurrentRoute)
            .MaximumLength(200)
            .WithMessage("Đường dẫn ngữ cảnh không được vượt quá 200 ký tự.");

        RuleFor(x => x.History)
            .Must(h => h == null || h.Count <= 8)
            .WithMessage("Lịch sử hội thoại gửi kèm tối đa 8 lượt gần nhất.");

        RuleForEach(x => x.History)
            .ChildRules(item =>
            {
                item.RuleFor(i => i.Role)
                    .Must(r => string.Equals(r, "user", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(r, "assistant", StringComparison.OrdinalIgnoreCase))
                    .WithMessage("Vai trò lịch sử hội thoại phải là 'user' hoặc 'assistant'.");

                item.RuleFor(i => i.Content)
                    .Must(c => !string.IsNullOrWhiteSpace(c))
                    .WithMessage("Nội dung lịch sử hội thoại không được để trống.")
                    .Must(c => string.IsNullOrWhiteSpace(c) || c.Trim().Length <= 600)
                    .WithMessage("Mỗi lượt lịch sử hội thoại tối đa 600 ký tự.");
            });
    }
}

public class AskAiAssistantCommandHandler : IRequestHandler<AskAiAssistantCommand, ApiResponse<AiChatResponseDto>>
{
    private const int MaxCatalogEvents = 18;
    private const int MaxSuggestedEvents = 3;
    private const int MaxQuickActions = 3;
    private const int MaxFollowUpPrompts = 3;

    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly IAiAssistantService _aiService;
    private readonly IUserAccessCacheService? _accessCache;
    private readonly IAiCatalogCacheService? _catalogCache;

    public AskAiAssistantCommandHandler(
        IAppDbContext context,
        ICurrentUserService currentUser,
        IAiAssistantService aiService,
        IUserAccessCacheService? accessCache = null,
        IAiCatalogCacheService? catalogCache = null)
    {
        _context = context;
        _currentUser = currentUser;
        _aiService = aiService;
        _accessCache = accessCache;
        _catalogCache = catalogCache;
    }

    public async Task<ApiResponse<AiChatResponseDto>> Handle(
        AskAiAssistantCommand request,
        CancellationToken cancellationToken)
    {
        var access = await UserAccessResolver.ResolveAsync(_currentUser, _accessCache, cancellationToken);
        var isAuthenticated = access.UserId.HasValue && access.IsActive;
        var allowedAdminRoutes = BuildAllowedAdminRoutes(access);
        var roleSummary = BuildRoleSummary(access, isAuthenticated);

        var normalizedRoute = NormalizeIncomingRoute(request.CurrentRoute);

        IReadOnlyList<AiCatalogEventInfo> catalogEvents;
        if (_catalogCache != null)
        {
            catalogEvents = await _catalogCache.GetPublishedCatalogAsync(cancellationToken);
        }
        else
        {
            var nowUtc = DateTime.UtcNow;
            catalogEvents = await _context.Events
                .AsNoTracking()
                .Where(e => e.Status == EventStatus.Published)
                .OrderByDescending(e => e.EndTime >= nowUtc)
                .ThenBy(e => e.StartTime)
                .Take(MaxCatalogEvents)
                .Select(e => new AiCatalogEventInfo(
                    e.Id,
                    e.Title,
                    e.Slug,
                    e.VenueName,
                    e.VenueAddress ?? string.Empty,
                    e.StartTime,
                    e.EndTime,
                    e.TicketTiers.Any() ? e.TicketTiers.Min(t => t.Price) : 0m,
                    e.TicketTiers.Any() ? e.TicketTiers.Max(t => t.Price) : 0m,
                    e.TicketTiers.Sum(t => t.TotalQuantity - t.SoldQuantity - t.HoldQuantity > 0
                        ? t.TotalQuantity - t.SoldQuantity - t.HoldQuantity
                        : 0),
                    e.BannerUrl,
                    e.TicketingMode,
                    e.TicketTiers
                        .OrderBy(t => t.Price)
                        .Select(t => new AiCatalogTierInfo(
                            t.Name,
                            t.Price,
                            t.TotalQuantity - t.SoldQuantity - t.HoldQuantity > 0
                                ? t.TotalQuantity - t.SoldQuantity - t.HoldQuantity
                                : 0,
                            t.IsStanding))
                        .ToList()))
                .ToListAsync(cancellationToken);
        }

        var catalogBySlug = new Dictionary<string, AiCatalogEventInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var ev in catalogEvents)
        {
            catalogBySlug[ev.Slug] = ev;
        }

        // Luôn đọc live khi user đang đứng tại trang chi tiết /events/{slug} để khớp tồn kho thời gian thực với SignalR
        AiCatalogEventInfo? currentEvent = null;
        var routeEventSlug = TryExtractEventSlug(normalizedRoute);
        if (!string.IsNullOrWhiteSpace(routeEventSlug))
        {
            var targetSlugLower = routeEventSlug.ToLowerInvariant();
            currentEvent = await _context.Events
                .AsNoTracking()
                .Where(e => e.Status == EventStatus.Published && e.Slug.ToLower() == targetSlugLower)
                .Select(e => new AiCatalogEventInfo(
                    e.Id,
                    e.Title,
                    e.Slug,
                    e.VenueName,
                    e.VenueAddress ?? string.Empty,
                    e.StartTime,
                    e.EndTime,
                    e.TicketTiers.Any() ? e.TicketTiers.Min(t => t.Price) : 0m,
                    e.TicketTiers.Any() ? e.TicketTiers.Max(t => t.Price) : 0m,
                    e.TicketTiers.Sum(t => t.TotalQuantity - t.SoldQuantity - t.HoldQuantity > 0
                        ? t.TotalQuantity - t.SoldQuantity - t.HoldQuantity
                        : 0),
                    e.BannerUrl,
                    e.TicketingMode,
                    e.TicketTiers
                        .OrderBy(t => t.Price)
                        .Select(t => new AiCatalogTierInfo(
                            t.Name,
                            t.Price,
                            t.TotalQuantity - t.SoldQuantity - t.HoldQuantity > 0
                                ? t.TotalQuantity - t.SoldQuantity - t.HoldQuantity
                                : 0,
                            t.IsStanding))
                        .ToList()))
                .FirstOrDefaultAsync(cancellationToken);

            if (currentEvent != null)
            {
                catalogBySlug[currentEvent.Slug] = currentEvent;
            }
            else if (catalogBySlug.TryGetValue(routeEventSlug, out var cachedFallback))
            {
                currentEvent = cachedFallback;
            }
        }

        var sanitizedHistory = (request.History ?? new List<AiChatHistoryItemDto>())
            .TakeLast(8)
            .Select(h => new AiChatHistoryItemDto(
                string.Equals(h.Role, "assistant", StringComparison.OrdinalIgnoreCase) ? "assistant" : "user",
                h.Content.Trim()))
            .ToList();

        var promptContext = new AiPromptContext(
            CurrentRoute: normalizedRoute,
            RoleSummary: roleSummary,
            IsAuthenticated: isAuthenticated,
            AllowedAdminRoutes: allowedAdminRoutes,
            CurrentEvent: currentEvent,
            CatalogEvents: catalogEvents,
            UserMessage: request.Message.Trim(),
            History: sanitizedHistory);

        var rawResult = await _aiService.GenerateGuidanceAsync(promptContext, cancellationToken);
        var isFallback = false;

        if (rawResult == null || string.IsNullOrWhiteSpace(rawResult.Reply))
        {
            isFallback = true;
            rawResult = FallbackAiGuideProvider.BuildFallback(promptContext);
        }

        // Grounding: chỉ giữ các sự kiện Published có thật từ DB
        var suggestedEvents = new List<AiSuggestedEventDto>();
        var seenSlugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var slug in rawResult.SuggestedEventSlugs)
        {
            if (string.IsNullOrWhiteSpace(slug))
            {
                continue;
            }

            var trimmedSlug = slug.Trim();
            if (seenSlugs.Add(trimmedSlug) && catalogBySlug.TryGetValue(trimmedSlug, out var ev))
            {
                suggestedEvents.Add(new AiSuggestedEventDto(
                    ev.Id,
                    ev.Title,
                    ev.Slug,
                    ev.VenueName,
                    ev.StartTime,
                    ev.MinPrice,
                    ev.MaxPrice,
                    ev.RemainingTickets,
                    ev.BannerUrl,
                    ev.TicketingMode));

                if (suggestedEvents.Count >= MaxSuggestedEvents)
                {
                    break;
                }
            }
        }

        // Whitelist & Sanitizer cho QuickActions
        var allowedAdminSet = new HashSet<string>(allowedAdminRoutes, StringComparer.OrdinalIgnoreCase);
        var quickActions = SanitizeQuickActions(
            rawResult.QuickActions,
            catalogBySlug,
            allowedAdminSet,
            isAuthenticated);

        var followUpPrompts = rawResult.FollowUpPrompts
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .Select(p => p.Length > 80 ? p[..80].TrimEnd() : p)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxFollowUpPrompts)
            .ToList();

        var sanitizedUiAction = AiUiActionSanitizer.Sanitize(rawResult.UiAction);

        var response = new AiChatResponseDto(
            Reply: rawResult.Reply.Trim(),
            SuggestedEvents: suggestedEvents,
            QuickActions: quickActions,
            FollowUpPrompts: followUpPrompts,
            IsFallback: isFallback,
            Model: rawResult.Model,
            UiAction: sanitizedUiAction);

        return ApiResponse<AiChatResponseDto>.Ok(response, "Phản hồi trợ lý AI thành công.");
    }

    private static List<string> BuildAllowedAdminRoutes(EffectiveUserAccess access)
    {
        if (!access.UserId.HasValue || !access.IsActive)
        {
            return new List<string>();
        }

        var routes = new List<string>();

        if (access.HasPermission("dashboard.view") || access.IsAdmin || access.IsOrganizer || access.IsVenueOwner)
        {
            routes.Add("/admin");
        }
        if (access.HasPermission("events.view"))
        {
            routes.Add("/admin/events");
        }
        if (access.HasPermission("events.create"))
        {
            routes.Add("/admin/events/create");
        }
        if (access.HasPermission("venues.view"))
        {
            routes.Add("/admin/venues");
        }
        if (access.HasPermission("venue_bookings.view"))
        {
            routes.Add("/admin/venue-bookings");
        }
        if (access.HasPermission("orders.view"))
        {
            routes.Add("/admin/orders");
        }
        if (access.HasPermission("checkin.scan"))
        {
            routes.Add("/admin/scanner");
            routes.Add("/scanner");
        }
        if (access.HasPermission("users.view"))
        {
            routes.Add("/admin/users");
        }
        if (access.HasPermission("roles.view"))
        {
            routes.Add("/admin/roles");
        }
        if (access.HasPermission("menus.view"))
        {
            routes.Add("/admin/menus");
        }

        return routes;
    }

    private static string BuildRoleSummary(EffectiveUserAccess access, bool isAuthenticated)
    {
        if (!isAuthenticated)
        {
            return "Khách vãng lai";
        }
        if (access.IsAdmin)
        {
            return "Quản trị viên hệ thống";
        }
        if (access.IsOrganizer)
        {
            return "Ban tổ chức sự kiện (Organizer)";
        }
        if (access.IsVenueOwner)
        {
            return "Chủ địa điểm (Venue Owner)";
        }
        if (access.IsStaff)
        {
            return "Nhân viên soát vé (Staff)";
        }
        if (access.Permissions.Count > 0)
        {
            return "Nhân sự vận hành";
        }
        return "Khách hàng";
    }

    private static List<AiQuickActionDto> SanitizeQuickActions(
        IReadOnlyList<AiQuickActionDto> rawActions,
        Dictionary<string, AiCatalogEventInfo> publishedCatalog,
        HashSet<string> allowedAdminRoutes,
        bool isAuthenticated)
    {
        var sanitized = new List<AiQuickActionDto>();
        var seenRoutes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var action in rawActions)
        {
            if (string.IsNullOrWhiteSpace(action.Label) || string.IsNullOrWhiteSpace(action.Route))
            {
                continue;
            }

            var route = action.Route.Trim();
            if (!IsSafeInternalRoute(route, publishedCatalog, allowedAdminRoutes, isAuthenticated))
            {
                continue;
            }

            if (seenRoutes.Add(route))
            {
                var label = action.Label.Trim();
                if (label.Length > 48)
                {
                    label = label[..48].TrimEnd();
                }
                sanitized.Add(new AiQuickActionDto(label, route));

                if (sanitized.Count >= MaxQuickActions)
                {
                    break;
                }
            }
        }

        return sanitized;
    }

    private static bool IsSafeInternalRoute(
        string route,
        Dictionary<string, AiCatalogEventInfo> publishedCatalog,
        HashSet<string> allowedAdminRoutes,
        bool isAuthenticated)
    {
        if (!route.StartsWith('/'))
        {
            return false;
        }

        // Chặn tuyệt đối URL ngoài, scheme, query/hash injection, path traversal
        if (route.Contains('?')
            || route.Contains('#')
            || route.Contains('\\')
            || route.Contains("//", StringComparison.Ordinal)
            || route.Contains("..", StringComparison.Ordinal)
            || route.Contains(':'))
        {
            return false;
        }

        var normalized = route.Length > 1 ? route.TrimEnd('/') : route;

        if (normalized is "/" or "/events" or "/my-tickets")
        {
            return true;
        }

        if (normalized is "/auth/login" or "/auth/register")
        {
            return !isAuthenticated;
        }

        if (allowedAdminRoutes.Contains(normalized))
        {
            return true;
        }

        if (normalized.StartsWith("/events/", StringComparison.OrdinalIgnoreCase))
        {
            var slug = normalized["/events/".Length..];
            if (!string.IsNullOrWhiteSpace(slug)
                && !slug.Contains('/')
                && publishedCatalog.ContainsKey(slug))
            {
                return true;
            }
        }

        return false;
    }

    private static string NormalizeIncomingRoute(string? route)
    {
        if (string.IsNullOrWhiteSpace(route))
        {
            return "/";
        }

        var trimmed = route.Trim();
        var cutIndex = trimmed.IndexOfAny(new[] { '?', '#' });
        if (cutIndex >= 0)
        {
            trimmed = trimmed[..cutIndex];
        }

        return trimmed.StartsWith('/') ? trimmed : "/";
    }

    private static string? TryExtractEventSlug(string normalizedRoute)
    {
        if (!normalizedRoute.StartsWith("/events/", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var slug = normalizedRoute["/events/".Length..].Trim('/');
        if (string.IsNullOrWhiteSpace(slug) || slug.Contains('/'))
        {
            return null;
        }

        return slug;
    }
}
