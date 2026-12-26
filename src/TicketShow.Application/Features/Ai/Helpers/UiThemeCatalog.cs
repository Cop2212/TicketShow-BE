namespace TicketShow.Application.Features.Ai.Helpers;

/// <summary>
/// Nguồn sự thật duy nhất (Single Source of Truth) cho toàn bộ 9 trục enum tùy biến UI trên Backend.
/// Lưu ý: chỉ 6 trục phụ (Headers, Backdrops, HeroLayouts, CardLayouts, FontStyles, Shapes) chấp nhận 'auto';
/// Styles, Palettes và FontScales không bao giờ chứa 'auto'.
/// </summary>
public static class UiThemeCatalog
{
    public static readonly string[] Styles =
    {
        "modern-stage",
        "brutalist-grid",
        "edm-festival",
        "rock-metal",
        "acoustic-lounge",
        "classical-symphony"
    };

    public static readonly string[] Palettes =
    {
        "cyber-cyan",
        "royal-violet",
        "crimson-rock",
        "sunset-amber",
        "champagne-gold",
        "emerald-pulse",
        "arctic-ice"
    };

    public static readonly string[] Headers =
    {
        "auto",
        "floating",
        "stage-hud",
        "edge-bar",
        "opera-double"
    };

    public static readonly string[] Backdrops =
    {
        "auto",
        "ambient",
        "blueprint",
        "diagonal",
        "laser",
        "clean"
    };

    public static readonly string[] HeroLayouts =
    {
        "auto",
        "spotlight",
        "brutalist-split",
        "edm-stage",
        "rock-poster",
        "acoustic-editorial",
        "symphony-playbill"
    };

    public static readonly string[] CardLayouts =
    {
        "auto",
        "grid-3",
        "ticket-strip",
        "bento-headliner",
        "rock-poster",
        "editorial-split",
        "opera-program"
    };

    public static readonly string[] FontStyles =
    {
        "auto",
        "sans",
        "mono",
        "serif"
    };

    public static readonly string[] Shapes =
    {
        "auto",
        "sharp",
        "balanced",
        "pill"
    };

    public static readonly string[] FontScales =
    {
        "normal",
        "large",
        "xlarge"
    };

    public static readonly IReadOnlySet<string> ValidStyles = ToSet(Styles);
    public static readonly IReadOnlySet<string> ValidPalettes = ToSet(Palettes);
    public static readonly IReadOnlySet<string> ValidHeaders = ToSet(Headers);
    public static readonly IReadOnlySet<string> ValidBackdrops = ToSet(Backdrops);
    public static readonly IReadOnlySet<string> ValidHeroLayouts = ToSet(HeroLayouts);
    public static readonly IReadOnlySet<string> ValidCardLayouts = ToSet(CardLayouts);
    public static readonly IReadOnlySet<string> ValidFontStyles = ToSet(FontStyles);
    public static readonly IReadOnlySet<string> ValidShapes = ToSet(Shapes);
    public static readonly IReadOnlySet<string> ValidFontScales = ToSet(FontScales);

    private static IReadOnlySet<string> ToSet(string[] values) =>
        new HashSet<string>(values, StringComparer.OrdinalIgnoreCase);
}
