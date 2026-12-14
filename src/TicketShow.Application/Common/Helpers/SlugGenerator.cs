using System.Text.RegularExpressions;

namespace TicketShow.Application.Common.Helpers;

public static class SlugGenerator
{
    private static readonly Regex InvalidCharsRegex = new(@"[^a-z0-9\s-]", RegexOptions.Compiled);
    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex MultipleHyphensRegex = new(@"-+", RegexOptions.Compiled);

    public static string Generate(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return "item";

        var str = input.ToLowerInvariant().Trim();
        str = str.Replace("đ", "d");
        str = str.Normalize(System.Text.NormalizationForm.FormD);
        var chars = str.Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray();
        str = new string(chars).Normalize(System.Text.NormalizationForm.FormC);
        str = InvalidCharsRegex.Replace(str, "");
        str = WhitespaceRegex.Replace(str, "-");
        str = MultipleHyphensRegex.Replace(str, "-").Trim('-');
        return string.IsNullOrEmpty(str) ? "item" : str;
    }

    public static async Task<string> GenerateUniqueAsync(
        string input,
        Func<string, CancellationToken, Task<bool>> existsAsync,
        CancellationToken cancellationToken = default)
    {
        var baseSlug = Generate(input);
        if (baseSlug.Length > 240)
        {
            baseSlug = baseSlug[..240].TrimEnd('-');
        }

        var slug = baseSlug;
        var count = 1;
        while (await existsAsync(slug, cancellationToken))
        {
            slug = $"{baseSlug}-{count++}";
        }
        return slug;
    }
}
