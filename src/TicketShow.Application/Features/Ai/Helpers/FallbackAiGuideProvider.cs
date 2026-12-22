using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TicketShow.Application.Common.Helpers;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Features.Ai.DTOs;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.Ai.Helpers;

public static class FallbackAiGuideProvider
{
    private static readonly Regex PriceShortRegex = new(
        @"(?<num>\d+(?:[.,]\d+)?)\s*(?<unit>tr|triệu|trieu|k|nghìn|nghin|đ|vnd)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex PricePlainRegex = new(
        @"\b(?<num>\d{5,8})\b",
        RegexOptions.Compiled);

    public static AiRawGuidanceResult BuildFallback(AiPromptContext context)
    {
        var message = context.UserMessage.Trim();
        var normalized = NormalizeForSearch(message);
        var route = context.CurrentRoute;

        // 1. Hướng dẫn quản trị / soát vé nếu user có quyền tương ứng
        if (context.AllowedAdminRoutes.Count > 0 && ContainsAny(normalized,
            "tao su kien", "them su kien", "tao show", "duyet", "dia diem", "thue dia diem",
            "booking", "soat ve", "scanner", "check-in", "checkin", "quan tri", "admin", "doanh thu", "phan quyen"))
        {
            return BuildManagementGuidance(context, normalized);
        }

        // 2. Câu hỏi về sự kiện đang xem (/events/:slug)
        if (context.CurrentEvent != null && ContainsAny(normalized,
            "show nay", "su kien nay", "hang ve", "gia ve", "con ve", "may gio", "o dau", "dia chi", "chon ghe"))
        {
            return BuildCurrentEventGuidance(context.CurrentEvent);
        }

        // 3. Câu hỏi về giữ chỗ / thanh toán / hủy đơn
        if (route.StartsWith("/checkout", StringComparison.OrdinalIgnoreCase)
            || ContainsAny(normalized, "giu cho", "thanh toan", "huy don", "huy giu", "het han", "hoan tien", "checkout"))
        {
            return BuildCheckoutGuidance(context);
        }

        // 4. Câu hỏi về tra cứu vé / QR
        if (route.StartsWith("/my-tickets", StringComparison.OrdinalIgnoreCase)
            || ContainsAny(normalized, "tra cuu", "ve cua toi", "ma qr", "tai qr", "in ve", "khong dang nhap", "email", "ma don"))
        {
            return BuildMyTicketsGuidance(context);
        }

        // 5. Hướng dẫn cách đặt vé chung
        if (ContainsAny(normalized, "cach dat ve", "huong dan dat", "mua ve nhu the nao", "quy trinh mua", "lam sao mua"))
        {
            return BuildBookingFlowGuidance(context);
        }

        // 6. Tìm show thật từ DB theo mức giá hoặc từ khóa
        return BuildCatalogSearchGuidance(context, message, normalized);
    }

    private static AiRawGuidanceResult BuildManagementGuidance(AiPromptContext context, string normalized)
    {
        var actions = new List<AiQuickActionDto>();
        var sb = new StringBuilder();

        if (ContainsAny(normalized, "soat ve", "scanner", "check-in", "checkin")
            && context.AllowedAdminRoutes.Contains("/admin/scanner"))
        {
            sb.Append("Để soát vé QR cho sự kiện:\n");
            sb.Append("1. Mở Cổng Soát Vé và chọn đúng sự kiện đang phụ trách.\n");
            sb.Append("2. Nếu mạng hội trường yếu, bấm tải Danh sách Offline (Manifest) trước khi mở cửa.\n");
            sb.Append("3. Quét mã QR bằng camera hoặc máy quét USB; khi có mạng lại bấm Đồng bộ hàng đợi.");
            actions.Add(new AiQuickActionDto("Mở Cổng Soát Vé", "/admin/scanner"));
            if (context.AllowedAdminRoutes.Contains("/admin/events"))
            {
                actions.Add(new AiQuickActionDto("Quản lý Sự kiện", "/admin/events"));
            }

            return new AiRawGuidanceResult(
                sb.ToString(),
                Array.Empty<string>(),
                actions,
                new[] { "Soát vé offline hoạt động thế nào?", "Cách xem danh sách đơn hàng?" },
                "fallback-guide");
        }

        if (ContainsAny(normalized, "tao su kien", "them su kien", "tao show")
            && context.AllowedAdminRoutes.Contains("/admin/events/create"))
        {
            sb.Append("Quy trình tạo sự kiện mới trên TicketShow:\n");
            sb.Append("1. Vào Tạo Sự Kiện Mới (có thể tạo độc lập hoặc tạo từ đơn thuê địa điểm đã được duyệt để thừa hưởng sơ đồ ghế Master).\n");
            sb.Append("2. Cấu hình thời gian diễn, mở bán, chế độ vé (Ngồi / Đứng / Kết hợp) và các hạng vé.\n");
            sb.Append("3. Gửi duyệt sự kiện để Quản trị viên xuất bản lên trang chủ.");
            actions.Add(new AiQuickActionDto("Tạo sự kiện mới", "/admin/events/create"));
            if (context.AllowedAdminRoutes.Contains("/admin/venue-bookings"))
            {
                actions.Add(new AiQuickActionDto("Đơn thuê địa điểm", "/admin/venue-bookings"));
            }

            return new AiRawGuidanceResult(
                sb.ToString(),
                Array.Empty<string>(),
                actions,
                new[] { "Cách đặt thuê địa điểm tổ chức?", "Xem danh sách sự kiện đang quản lý" },
                "fallback-guide");
        }

        if (ContainsAny(normalized, "dia diem", "thue dia diem", "booking")
            && (context.AllowedAdminRoutes.Contains("/admin/venues") || context.AllowedAdminRoutes.Contains("/admin/venue-bookings")))
        {
            sb.Append("Quy trình quản lý & đặt thuê địa điểm:\n");
            sb.Append("1. Chủ địa điểm đăng ký địa điểm kèm sức chứa & sơ đồ ghế Master tại mục Địa điểm.\n");
            sb.Append("2. Ban tổ chức gửi yêu cầu đặt thuê ngày diễn tại mục Đơn thuê địa điểm.\n");
            sb.Append("3. Sau khi Chủ địa điểm xác nhận, Ban tổ chức tạo sự kiện trực tiếp từ đơn thuê đó.");
            if (context.AllowedAdminRoutes.Contains("/admin/venues"))
            {
                actions.Add(new AiQuickActionDto("Quản lý Địa điểm", "/admin/venues"));
            }
            if (context.AllowedAdminRoutes.Contains("/admin/venue-bookings"))
            {
                actions.Add(new AiQuickActionDto("Đơn thuê địa điểm", "/admin/venue-bookings"));
            }

            return new AiRawGuidanceResult(
                sb.ToString(),
                Array.Empty<string>(),
                actions,
                new[] { "Hướng dẫn tạo sự kiện mới", "Xem tổng quan Dashboard" },
                "fallback-guide");
        }

        sb.Append($"Bạn đang truy cập với vai trò {context.RoleSummary}. Bạn có thể mở nhanh các khu vực quản trị được phân quyền bên dưới hoặc hỏi cụ thể về tạo show, duyệt địa điểm, đơn hàng hay soát vé QR.");
        if (context.AllowedAdminRoutes.Contains("/admin"))
        {
            actions.Add(new AiQuickActionDto("Mở Dashboard", "/admin"));
        }
        if (context.AllowedAdminRoutes.Contains("/admin/events"))
        {
            actions.Add(new AiQuickActionDto("Quản lý Sự kiện", "/admin/events"));
        }
        if (context.AllowedAdminRoutes.Contains("/admin/scanner"))
        {
            actions.Add(new AiQuickActionDto("Cổng Soát Vé", "/admin/scanner"));
        }

        return new AiRawGuidanceResult(
            sb.ToString(),
            Array.Empty<string>(),
            actions,
            new[] { "Hướng dẫn tạo sự kiện mới", "Quy trình đặt & duyệt địa điểm", "Cách soát vé QR offline?" },
            "fallback-guide");
    }

    private static AiRawGuidanceResult BuildCurrentEventGuidance(AiCatalogEventInfo ev)
    {
        var modeLabel = ev.TicketingMode switch
        {
            TicketingMode.SeatedOnly => "chọn ghế trên sơ đồ",
            TicketingMode.StandingOnly => "vé đứng chọn theo số lượng",
            _ => "kết hợp ghế ngồi và vé đứng"
        };

        var sb = new StringBuilder();
        sb.Append($"Thông tin nhanh về \"{ev.Title}\":\n");
        sb.Append($"• Địa điểm: {ev.VenueName}\n");
        sb.Append($"• Thời gian: {DateTimeHelper.ToVietnamTime(ev.StartTime):dd/MM/yyyy HH:mm} (GMT+7)\n");
        sb.Append($"• Hình thức vé: {modeLabel} (còn khoảng {ev.RemainingTickets} vé).\n");

        if (ev.Tiers.Count > 0)
        {
            sb.Append("• Các hạng vé hiện có:\n");
            foreach (var tier in ev.Tiers.Take(5))
            {
                var kind = tier.IsStanding ? "Đứng" : "Ghế ngồi";
                sb.Append($"  - {tier.Name} ({kind}): {FormatVnd(tier.Price)} — còn {tier.RemainingQuantity} vé\n");
            }
        }

        sb.Append("Bạn chỉ cần chọn ghế/số lượng mong muốn rồi bấm Giữ chỗ & Thanh toán (hệ thống giữ vé trong 5 phút).");

        return new AiRawGuidanceResult(
            sb.ToString().TrimEnd(),
            new[] { ev.Slug },
            new[]
            {
                new AiQuickActionDto("Tra cứu Vé Của Tôi", "/my-tickets"),
                new AiQuickActionDto("Xem thêm sự kiện khác", "/")
            },
            new[] { "Chính sách giữ chỗ 5 phút?", "Cách thanh toán & nhận mã QR?", "Gợi ý show khác sắp diễn" },
            "fallback-guide");
    }

    private static AiRawGuidanceResult BuildCheckoutGuidance(AiPromptContext context)
    {
        var reply = "Hướng dẫn bước Giữ chỗ & Thanh toán:\n"
            + "1. Sau khi chọn ghế/vé đứng, hệ thống tự khóa chỗ độc quyền cho bạn trong 5 phút (tránh trùng ghế theo thời gian thực).\n"
            + "2. Kiểm tra kỹ họ tên, email nhận vé và danh sách ghế trước khi bấm Xác nhận thanh toán.\n"
            + "3. Nếu muốn đổi ghế hoặc không tiếp tục, hãy bấm Hủy giữ chỗ để hệ thống mở khóa ghế ngay lập tức.\n"
            + "4. Thanh toán thành công xong, vé QR sẽ hiện ngay tại mục Vé Của Tôi.";

        var actions = new List<AiQuickActionDto>
        {
            new("Mở Vé Của Tôi", "/my-tickets"),
            new("Xem danh sách sự kiện", "/")
        };
        if (!context.IsAuthenticated)
        {
            actions.Add(new AiQuickActionDto("Đăng nhập tài khoản", "/auth/login"));
        }

        return new AiRawGuidanceResult(
            reply,
            Array.Empty<string>(),
            actions,
            new[] { "Cách tra cứu vé không cần đăng nhập?", "Gợi ý show sắp diễn" },
            "fallback-guide");
    }

    private static AiRawGuidanceResult BuildMyTicketsGuidance(AiPromptContext context)
    {
        var reply = "Cách xem & sử dụng vé điện tử tại Vé Của Tôi:\n"
            + "• Nếu đã đăng nhập: toàn bộ vé đã thanh toán tự động hiển thị kèm mã QR check-in.\n"
            + "• Nếu mua với tư cách khách vãng lai: chỉ cần nhập đúng Email đặt vé + Mã đơn hàng (TS-...) để tra cứu ngay.\n"
            + "• Bạn có thể tải ảnh mã QR về máy hoặc bấm In vé để xuất trình tại cổng soát vé.";

        var actions = new List<AiQuickActionDto>
        {
            new("Đi tới Vé Của Tôi", "/my-tickets"),
            new("Khám phá sự kiện", "/")
        };

        return new AiRawGuidanceResult(
            reply,
            Array.Empty<string>(),
            actions,
            new[] { "Cách đặt vé & giữ chỗ?", "Gợi ý show sắp diễn" },
            "fallback-guide");
    }

    private static AiRawGuidanceResult BuildBookingFlowGuidance(AiPromptContext context)
    {
        var reply = "Quy trình đặt vé siêu nhanh trên TicketShow (4 bước):\n"
            + "1. Chọn sự kiện yêu thích từ Trang chủ.\n"
            + "2. Chọn vị trí ghế trên sơ đồ tương tác hoặc số lượng vé đứng (tối đa theo giới hạn đơn).\n"
            + "3. Điền thông tin liên hệ và hoàn tất thanh toán trong thời gian giữ chỗ 5 phút.\n"
            + "4. Nhận mã QR vé điện tử ngay trong mục Vé Của Tôi để quét vào cổng.";

        var topSlugs = context.CatalogEvents
            .Where(e => e.RemainingTickets > 0)
            .Take(2)
            .Select(e => e.Slug)
            .ToList();

        return new AiRawGuidanceResult(
            reply,
            topSlugs,
            new[]
            {
                new AiQuickActionDto("Khám phá Sự kiện Live", "/"),
                new AiQuickActionDto("Tra cứu Vé Của Tôi", "/my-tickets")
            },
            new[] { "Gợi ý show giá dưới 500k", "Cách tra cứu vé không cần đăng nhập?" },
            "fallback-guide");
    }

    private static AiRawGuidanceResult BuildCatalogSearchGuidance(
        AiPromptContext context,
        string originalMessage,
        string normalized)
    {
        var catalog = context.CatalogEvents;
        if (catalog.Count == 0)
        {
            return new AiRawGuidanceResult(
                "Hiện tại chưa có sự kiện nào đang mở bán trên hệ thống. Bạn có thể quay lại Trang chủ để cập nhật lịch diễn mới nhất hoặc kiểm tra lại vé đã mua tại mục Vé Của Tôi.",
                Array.Empty<string>(),
                new[]
                {
                    new AiQuickActionDto("Về Trang chủ", "/"),
                    new AiQuickActionDto("Vé Của Tôi", "/my-tickets")
                },
                new[] { "Cách đặt vé trên TicketShow?", "Cách tra cứu vé QR?" },
                "fallback-guide");
        }

        var maxPrice = TryExtractMaxPrice(originalMessage);
        var tokens = ExtractMeaningfulTokens(normalized);

        IEnumerable<AiCatalogEventInfo> candidates = catalog;
        if (maxPrice.HasValue)
        {
            candidates = candidates.Where(e => e.MinPrice > 0 && e.MinPrice <= maxPrice.Value);
        }

        var scored = candidates
            .Select(ev => new
            {
                Event = ev,
                Score = ScoreEvent(ev, tokens)
            })
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Event.RemainingTickets > 0)
            .ThenBy(x => x.Event.StartTime)
            .ToList();

        List<AiCatalogEventInfo> matched;
        if (maxPrice.HasValue)
        {
            matched = scored.Select(x => x.Event).Take(3).ToList();
        }
        else if (tokens.Count > 0 && scored.Any(x => x.Score > 0))
        {
            matched = scored.Where(x => x.Score > 0).Select(x => x.Event).Take(3).ToList();
        }
        else if (ContainsAny(normalized, "re", "thap nhat", "tiet kiem", "gia mem"))
        {
            matched = catalog.OrderBy(e => e.MinPrice).Take(3).ToList();
        }
        else
        {
            matched = catalog
                .OrderByDescending(e => e.RemainingTickets > 0)
                .ThenBy(e => e.StartTime)
                .Take(3)
                .ToList();
        }

        if (matched.Count == 0 && maxPrice.HasValue)
        {
            var cheapest = catalog.OrderBy(e => e.MinPrice).Take(2).ToList();
            return new AiRawGuidanceResult(
                $"Hiện chưa có sự kiện mở bán nào có giá từ {FormatVnd(maxPrice.Value)} trở xuống. Mình gợi ý các sự kiện có mức giá tốt nhất đang mở bán để bạn tham khảo:",
                cheapest.Select(e => e.Slug).ToList(),
                new[] { new AiQuickActionDto("Xem tất cả sự kiện", "/") },
                new[] { "Gợi ý show sắp diễn", "Cách đặt vé & giữ chỗ?" },
                "fallback-guide");
        }

        var intro = maxPrice.HasValue
            ? $"Mình tìm thấy {matched.Count} sự kiện đang mở bán có hạng vé từ {FormatVnd(maxPrice.Value)} trở xuống:"
            : $"Dưới đây là {matched.Count} sự kiện nổi bật đang mở bán trên TicketShow phù hợp để bạn tham khảo (bấm trực tiếp vào thẻ bên dưới để xem sơ đồ ghế & giá vé):";

        return new AiRawGuidanceResult(
            intro,
            matched.Select(e => e.Slug).ToList(),
            new[]
            {
                new AiQuickActionDto("Xem tất cả Sự kiện", "/"),
                new AiQuickActionDto("Tra cứu Vé Của Tôi", "/my-tickets")
            },
            new[] { "Cách đặt vé & giữ chỗ 5 phút?", "Show giá mềm nhất hiện tại?", "Cách tra cứu vé QR?" },
            "fallback-guide");
    }

    private static decimal? TryExtractMaxPrice(string rawMessage)
    {
        var match = PriceShortRegex.Match(rawMessage);
        if (match.Success)
        {
            var numRaw = match.Groups["num"].Value.Replace(',', '.');
            var unit = match.Groups["unit"].Value.ToLowerInvariant();
            if (decimal.TryParse(numRaw, NumberStyles.Any, CultureInfo.InvariantCulture, out var val) && val > 0)
            {
                return unit switch
                {
                    "tr" or "triệu" or "trieu" => val * 1_000_000m,
                    "k" or "nghìn" or "nghin" => val * 1_000m,
                    _ => val
                };
            }
        }

        var plain = PricePlainRegex.Match(rawMessage);
        if (plain.Success && decimal.TryParse(plain.Groups["num"].Value, out var plainVal) && plainVal >= 50_000m)
        {
            return plainVal;
        }

        return null;
    }

    private static int ScoreEvent(AiCatalogEventInfo ev, List<string> tokens)
    {
        if (tokens.Count == 0)
        {
            return 0;
        }

        var haystack = NormalizeForSearch($"{ev.Title} {ev.VenueName} {ev.VenueAddress}");
        var score = 0;
        foreach (var token in tokens)
        {
            if (haystack.Contains(token, StringComparison.Ordinal))
            {
                score += token.Length >= 4 ? 2 : 1;
            }
        }
        return score;
    }

    private static List<string> ExtractMeaningfulTokens(string normalized)
    {
        var stopWords = new HashSet<string>(StringComparer.Ordinal)
        {
            "toi", "minh", "ban", "cho", "hoi", "muon", "tim", "xem", "goi", "show", "su", "kien",
            "ve", "gia", "duoi", "tren", "nao", "sap", "dien", "co", "khong", "la", "gi", "cach",
            "lam", "sao", "de", "tai", "o", "dau", "voi", "va", "hay", "nhung", "cac", "mot", "duoc"
        };

        return normalized
            .Split(new[] { ' ', ',', '.', '?', '!', ':', ';', '/', '-', '(', ')' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length >= 2 && !stopWords.Contains(t) && !t.All(char.IsDigit))
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private static bool ContainsAny(string haystack, params string[] needles) =>
        needles.Any(n => haystack.Contains(n, StringComparison.Ordinal));

    private static string FormatVnd(decimal amount) =>
        string.Format(CultureInfo.InvariantCulture, "{0:N0} ₫", amount);

    public static string NormalizeForSearch(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var decomposed = input.ToLowerInvariant()
            .Replace('đ', 'd')
            .Normalize(NormalizationForm.FormD);

        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(ch);
            }
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}
