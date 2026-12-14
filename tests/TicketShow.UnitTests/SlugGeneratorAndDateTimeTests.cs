using FluentAssertions;
using TicketShow.Application.Common.Helpers;

namespace TicketShow.UnitTests;

public class SlugGeneratorAndDateTimeTests
{
    [Theory]
    [InlineData("Đêm Nhạc Giao Hưởng Hà Nội 2026", "dem-nhac-giao-huong-ha-noi-2026")]
    [InlineData("  Live   Concert --- Sài Gòn! @#$  ", "live-concert-sai-gon")]
    [InlineData("   ", "item")]
    [InlineData("!!!???", "item")]
    [InlineData("Đà Nẵng - Cầu Rồng", "da-nang-cau-rong")]
    public void SlugGenerator_Generate_ShouldNormalizeVietnameseAndSymbols(string input, string expected)
    {
        var result = SlugGenerator.Generate(input);
        result.Should().Be(expected);
    }

    [Fact]
    public async Task SlugGenerator_GenerateUniqueAsync_ShouldAppendNumericSuffixOnCollision()
    {
        var existing = new HashSet<string> { "show-ha-noi", "show-ha-noi-1" };

        var slug = await SlugGenerator.GenerateUniqueAsync(
            "Show Hà Nội",
            (candidate, _) => Task.FromResult(existing.Contains(candidate)));

        slug.Should().Be("show-ha-noi-2");
    }

    [Fact]
    public async Task SlugGenerator_GenerateUniqueAsync_ShouldCapBaseSlugTo240Characters()
    {
        var longTitle = new string('a', 300);

        var slug = await SlugGenerator.GenerateUniqueAsync(
            longTitle,
            (_, _) => Task.FromResult(false));

        slug.Length.Should().Be(240);
    }

    [Fact]
    public void DateTimeHelper_ToUtc_ShouldPreserveUtcAndConvertUnspecifiedAndLocal()
    {
        var utc = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        DateTimeHelper.ToUtc(utc).Should().Be(utc);
        DateTimeHelper.ToUtc(utc).Kind.Should().Be(DateTimeKind.Utc);

        var unspecified = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Unspecified);
        var normalized = DateTimeHelper.ToUtc(unspecified);
        normalized.Kind.Should().Be(DateTimeKind.Utc);
        normalized.Hour.Should().Be(12);

        var local = new DateTime(2026, 6, 1, 19, 0, 0, DateTimeKind.Local);
        var fromLocal = DateTimeHelper.ToUtc(local);
        fromLocal.Kind.Should().Be(DateTimeKind.Utc);
        fromLocal.Should().Be(local.ToUniversalTime());
    }

    [Fact]
    public void DateTimeHelper_ToVietnamTime_ShouldAddSevenHoursIndependentlyOfOsTimezone()
    {
        var utc = new DateTime(2026, 12, 20, 12, 30, 0, DateTimeKind.Utc);
        var vnTime = DateTimeHelper.ToVietnamTime(utc);

        vnTime.Year.Should().Be(2026);
        vnTime.Month.Should().Be(12);
        vnTime.Day.Should().Be(20);
        vnTime.Hour.Should().Be(19);
        vnTime.Minute.Should().Be(30);
    }
}
