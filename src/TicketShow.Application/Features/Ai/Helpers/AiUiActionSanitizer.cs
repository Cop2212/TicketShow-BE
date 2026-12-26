using TicketShow.Application.Features.Ai.DTOs;

namespace TicketShow.Application.Features.Ai.Helpers;

public static class AiUiActionSanitizer
{
    public static string[] StyleList => UiThemeCatalog.Styles;
    public static string[] PaletteList => UiThemeCatalog.Palettes;
    public static string[] ShapeList => UiThemeCatalog.Shapes;
    public static string[] FontScaleList => UiThemeCatalog.FontScales;

    public static AiUiPreferenceActionDto? Sanitize(AiUiPreferenceActionDto? raw)
    {
        if (raw == null)
        {
            return null;
        }

        if (raw.ResetToDefault)
        {
            return new AiUiPreferenceActionDto(ResetToDefault: true);
        }

        var style = NormalizeAllowed(raw.Style, UiThemeCatalog.ValidStyles);
        var palette = NormalizeAllowed(raw.Palette, UiThemeCatalog.ValidPalettes);
        var headerStyle = NormalizeAllowed(raw.HeaderStyle, UiThemeCatalog.ValidHeaders);
        var backdrop = NormalizeAllowed(raw.Backdrop, UiThemeCatalog.ValidBackdrops);
        var heroLayout = NormalizeAllowed(raw.HeroLayout, UiThemeCatalog.ValidHeroLayouts);
        var cardLayout = NormalizeAllowed(raw.CardLayout, UiThemeCatalog.ValidCardLayouts);
        var fontStyle = NormalizeAllowed(raw.FontStyle, UiThemeCatalog.ValidFontStyles);
        var shape = NormalizeAllowed(raw.Shape, UiThemeCatalog.ValidShapes);
        var fontScale = NormalizeAllowed(raw.FontScale, UiThemeCatalog.ValidFontScales);

        var hasAnyChange = style != null
            || palette != null
            || headerStyle != null
            || backdrop != null
            || heroLayout != null
            || cardLayout != null
            || fontStyle != null
            || shape != null
            || fontScale != null
            || raw.ReducedMotion.HasValue
            || raw.HighContrast.HasValue;

        if (!hasAnyChange)
        {
            return null;
        }

        return new AiUiPreferenceActionDto(
            Style: style,
            Palette: palette,
            Shape: shape,
            FontScale: fontScale,
            ReducedMotion: raw.ReducedMotion,
            HighContrast: raw.HighContrast,
            ResetToDefault: false,
            HeaderStyle: headerStyle,
            Backdrop: backdrop,
            HeroLayout: heroLayout,
            CardLayout: cardLayout,
            FontStyle: fontStyle);
    }

    private static string? NormalizeAllowed(string? value, IReadOnlySet<string> allowed)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim().ToLowerInvariant();
        return allowed.Contains(trimmed) ? trimmed : null;
    }
}
