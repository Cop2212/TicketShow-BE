using System.Security.Cryptography;

namespace TicketShow.Application.Common.Helpers;

public static class CodeGenerator
{
    private const string AlphanumericChars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static string GenerateOrderCode() =>
        $"ORD-{DateTime.UtcNow:yyyyMMdd}-{GenerateRandomToken(6)}";

    public static string GenerateBookingCode() =>
        $"VBK-{DateTime.UtcNow:yyyyMMdd}-{GenerateRandomToken(6)}";

    public static string GenerateTicketCode() =>
        $"TICK-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}-{GenerateRandomToken(5)}";

    private static string GenerateRandomToken(int length)
    {
        return RandomNumberGenerator.GetString(AlphanumericChars, length);
    }
}
