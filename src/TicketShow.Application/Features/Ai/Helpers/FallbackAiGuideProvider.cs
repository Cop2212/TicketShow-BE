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

        // 0. Nhận diện yêu cầu đổi phong cách / màu sắc / cỡ chữ / hiệu ứng UI động
        var uiResult = TryBuildUiCustomizationGuidance(normalized);
        if (uiResult != null)
        {
            return uiResult;
        }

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

    private sealed record UiMatchRule(string Value, params string[] Keywords);

    private static readonly UiMatchRule[] StyleRules =
    {
        new("brutalist-grid", "brutalist", "goc canh", "cung nhac", "ky thuat", "vuong sac"),
        new("edm-festival", "phong cach edm", "giao dien edm", "rave", "dien tu", "le hoi edm"),
        new("rock-metal", "phong cach rock", "giao dien rock", "sang rock", "metal", "punk", "gai goc"),
        new("acoustic-lounge", "phong cach acoustic", "giao dien acoustic", "sang acoustic", "indie", "jazz", "phong tra", "am ap"),
        new("classical-symphony", "phong cach giao huong", "giao dien giao huong", "sang giao huong", "co dien", "symphony", "phong cach opera"),
        new("modern-stage", "phong cach hien dai", "giao dien hien dai", "modern")
    };

    private static readonly UiMatchRule[] PaletteRules =
    {
        new("royal-violet", "mau tim", "tim neon", "violet", "purple"),
        new("crimson-rock", "mau do", "do san ho", "crimson", "hong do"),
        new("sunset-amber", "ho phach", "mau cam", "vang cam", "amber"),
        new("champagne-gold", "vang kim", "gold", "mau vang"),
        new("emerald-pulse", "xanh ngoc", "xanh la", "emerald", "teal"),
        new("arctic-ice", "trang bac", "mau bac", "don sac", "arctic", "mau trang"),
        new("cyber-cyan", "xanh cyan", "cyan", "xanh duong", "xanh bien")
    };

    private static readonly UiMatchRule[] HeaderRules =
    {
        new("floating", "dao noi", "header dao noi", "menu dao noi"),
        new("stage-hud", "laser hud", "header laser", "menu laser"),
        new("opera-double", "vien kep", "header co dien", "menu co dien"),
        new("edge-bar", "tran vien", "sat mep", "header tran vien", "menu tran vien")
    };

    private static readonly UiMatchRule[] BackdropRules =
    {
        new("blueprint", "blueprint", "luoi toa do", "nen luoi"),
        new("diagonal", "soc cheo", "nen cheo", "nen rock"),
        new("laser", "nen laser", "tia sang", "anh sang san khau"),
        new("clean", "nen tron", "tat hoa tiet", "nen toi gian"),
        new("ambient", "quang sang", "nen diu", "nen ambient")
    };

    private static readonly UiMatchRule[] HeroRules =
    {
        new("brutalist-split", "hero thong so", "hero 2 cot", "hero brutalist"),
        new("edm-stage", "hero equalizer", "hero edm", "hero mainstage"),
        new("rock-poster", "hero poster", "hero rock", "hero tour"),
        new("acoustic-editorial", "hero dia than", "hero acoustic", "hero editorial"),
        new("symphony-playbill", "hero playbill", "hero giao huong", "hero opera"),
        new("spotlight", "hero spotlight", "hero giua")
    };

    private static readonly UiMatchRule[] CardRules =
    {
        new("ticket-strip", "ve ngang", "dai ve", "danh sach ngang", "ticket strip"),
        new("bento-headliner", "bento", "headliner"),
        new("rock-poster", "ap phich", "the poster", "the rock"),
        new("editorial-split", "tap chi", "the ngang 2 cot", "the editorial"),
        new("opera-program", "khung opera", "chuong trinh co dien", "the opera"),
        new("grid-3", "luoi 3 cot", "3 cot")
    };

    private static readonly UiMatchRule[] FontStyleRules =
    {
        new("mono", "chu mono", "font mono", "phong chu mono", "chu ky thuat"),
        new("serif", "chu serif", "font serif", "phong chu serif", "chu co dien"),
        new("sans", "chu sans", "font sans", "chu hien dai")
    };

    private static readonly UiMatchRule[] ShapeRules =
    {
        new("sharp", "vuong cung", "vuong sac", "khong bo goc", "goc vuong"),
        new("pill", "bo tron", "bo mem", "mem mai"),
        new("balanced", "bo can bang", "can bang")
    };

    private static readonly UiMatchRule[] FontScaleRules =
    {
        new("xlarge", "rat to", "cuc to", "toi da", "xlarge"),
        new("large", "chu to", "chu lon", "phong to", "mat mo", "kho doc", "de doc", "tang co chu"),
        new("normal", "chu nho", "chu chuan", "co chu binh thuong", "giam co chu", "co chu mac dinh", "chu ve mac dinh", "co chu ve mac dinh")
    };

    private static AiRawGuidanceResult? TryBuildUiCustomizationGuidance(string normalized)
    {
        // Từ khóa thuần UI không thể trùng với câu tìm sự kiện
        var hasPureUiCue = ContainsAny(normalized,
            "giao dien", "theme", "bo cuc", "mau sac", "mau chu dao", "doi mau",
            "hoa tiet nen", "thanh menu", "thanh dieu huong", "header", "backdrop",
            "blueprint", "brutalist", "goc canh", "cung nhac", "ve ngang", "dai ve", "bento",
            "phong chu", "kieu chu", "font ", "serif", "mono",
            "co chu", "phong to chu", "chu to", "chu lon", "chu nho", "mat mo", "kho doc",
            "tat hieu ung", "giam hieu ung", "giam lag", "tuong phan", "bo tron", "vuong cung", "vuong sac");

        // Từ khóa dễ trùng tên sự kiện phải đi kèm động từ/ngữ cảnh đổi UI
        var hasUiVerb = ContainsAny(normalized,
            "doi", "chuyen", "bat", "tat", "chinh", "ap dung", "thu ", "sang ", "dua ", "ve mac dinh", "reset", "khoi phuc");

        var hasContextualUiTarget = ContainsAny(normalized,
            "phong cach", "style", "edm", "rave", "rock", "metal", "acoustic", "indie", "jazz",
            "phong tra", "giao huong", "co dien", "opera", "hien dai", "nen ", "hero",
            "danh sach show", "the show", "ap phich", "tap chi", "dao noi", "tran vien", "vien kep",
            "laser", "soc cheo", "mac dinh", "nhu cu");

        if (!hasPureUiCue && !(hasUiVerb && hasContextualUiTarget))
        {
            return null;
        }

        var isPartialReset = ContainsAny(normalized,
            "co chu", "chu ", "kieu chu", "font", "phong chu",
            "hieu ung", "tuong phan", "mau sac", "mau chu dao", "goc canh", "bo goc",
            "thanh menu", "header", "dieu huong", "nen ", "backdrop", "hero", "danh sach", "the show");

        if (!isPartialReset && ContainsAny(normalized, "mac dinh", "reset", "nhu cu", "quay lai ban dau", "khoi phuc"))
        {
            return new AiRawGuidanceResult(
                Reply: "Mình đã khôi phục giao diện TicketShow về mặc định (Sân Khấu Hiện Đại • Electric Cyan). Bạn muốn thử chọn 1 phong cách mẫu hay tự phối từng phần không?",
                SuggestedEventSlugs: Array.Empty<string>(),
                QuickActions: Array.Empty<AiQuickActionDto>(),
                FollowUpPrompts: new[] { "Đổi giao diện phong cách Rock", "Đổi danh sách show sang vé ngang & nền blueprint", "Đổi sang phong cách Acoustic ấm áp" },
                Model: "fallback-guide",
                UiAction: new AiUiPreferenceActionDto(ResetToDefault: true));
        }

        var style = MatchFirst(normalized, StyleRules);
        var palette = MatchFirst(normalized, PaletteRules);
        var headerStyle = MatchFirst(normalized, HeaderRules);
        var backdrop = MatchFirst(normalized, BackdropRules);
        var heroLayout = MatchFirst(normalized, HeroRules);
        var cardLayout = MatchFirst(normalized, CardRules);
        var fontStyle = MatchFirst(normalized, FontStyleRules);
        var shape = MatchFirst(normalized, ShapeRules);
        var fontScale = MatchFirst(normalized, FontScaleRules);

        // Nếu nói trực tiếp "góc cạnh cứng nhắc" mà không chọn shape riêng → giữ sharp đồng bộ
        if (style == "brutalist-grid" && shape == null)
        {
            shape = "sharp";
        }

        // Hỗ trợ đưa riêng từng trục phụ về 'auto' ("đưa danh sách show về mặc định", "thanh menu về mặc định"...)
        if (isPartialReset && ContainsAny(normalized, "mac dinh", "ve mac dinh", "theo phong cach"))
        {
            if (headerStyle == null && ContainsAny(normalized, "thanh menu", "header", "dieu huong")) headerStyle = "auto";
            if (backdrop == null && ContainsAny(normalized, "nen ", "backdrop", "hoa tiet")) backdrop = "auto";
            if (heroLayout == null && ContainsAny(normalized, "hero")) heroLayout = "auto";
            if (cardLayout == null && ContainsAny(normalized, "danh sach", "the show")) cardLayout = "auto";
            if (fontStyle == null && ContainsAny(normalized, "kieu chu", "font", "phong chu")) fontStyle = "auto";
            if (shape == null && ContainsAny(normalized, "goc canh", "bo goc", "hinh khoi")) shape = "auto";
        }

        bool? reducedMotion = null;
        if (ContainsAny(normalized, "tat hieu ung", "giam hieu ung", "giam lag", "muot hon", "may yeu", "do choi"))
        {
            reducedMotion = true;
        }
        else if (ContainsAny(normalized, "bat hieu ung", "hieu ung day du", "hieu ung mac dinh", "hieu ung ve mac dinh"))
        {
            reducedMotion = false;
        }

        bool? highContrast = null;
        if (ContainsAny(normalized, "tuong phan cao", "bat tuong phan", "de nhin hon"))
        {
            highContrast = true;
        }
        else if (ContainsAny(normalized, "tat tuong phan", "tuong phan mac dinh", "tuong phan ve mac dinh"))
        {
            highContrast = false;
        }

        var action = AiUiActionSanitizer.Sanitize(new AiUiPreferenceActionDto(
            Style: style,
            Palette: palette,
            Shape: shape,
            FontScale: fontScale,
            ReducedMotion: reducedMotion,
            HighContrast: highContrast,
            ResetToDefault: false,
            HeaderStyle: headerStyle,
            Backdrop: backdrop,
            HeroLayout: heroLayout,
            CardLayout: cardLayout,
            FontStyle: fontStyle));

        if (action == null)
        {
            return new AiRawGuidanceResult(
                Reply: "Mình có thể đổi trọn bộ 6 phong cách (Brutalist, EDM, Rock, Acoustic, Giao hưởng, Hiện đại) hoặc tự phối từng phần: Thanh menu, Họa tiết nền, Hero, Danh sách Show (Vé ngang / Bento / Tạp chí...), Kiểu chữ (Sans/Mono/Serif), 7 màu chủ đạo và cỡ chữ. Bạn muốn chỉnh phần nào?",
                SuggestedEventSlugs: Array.Empty<string>(),
                QuickActions: Array.Empty<AiQuickActionDto>(),
                FollowUpPrompts: new[] { "Đổi danh sách show sang vé ngang & nền blueprint", "Đổi sang phong cách Rock nhưng giữ chữ Serif", "Phóng to cỡ chữ & bật tương phản cao" },
                Model: "fallback-guide");
        }

        return new AiRawGuidanceResult(
            Reply: "Đã cập nhật giao diện theo đúng yêu cầu của bạn! Bạn có thể bấm Hoàn tác / Về mặc định ngay bên dưới, hoặc mở Tab 'Tự chỉnh chi tiết' trong nút Studio bảng màu góc phải để tinh chỉnh thêm từng trục.",
            SuggestedEventSlugs: Array.Empty<string>(),
            QuickActions: Array.Empty<AiQuickActionDto>(),
            FollowUpPrompts: new[] { "Đổi nền sang lưới Blueprint", "Đổi danh sách show sang Bento Headliner", "Khôi phục giao diện mặc định" },
            Model: "fallback-guide",
            UiAction: action);
    }

    private static string? MatchFirst(string normalized, UiMatchRule[] rules)
    {
        foreach (var rule in rules)
        {
            if (ContainsAny(normalized, rule.Keywords))
            {
                return rule.Value;
            }
        }
        return null;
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
