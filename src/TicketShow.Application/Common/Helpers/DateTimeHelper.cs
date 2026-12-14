namespace TicketShow.Application.Common.Helpers;

public static class DateTimeHelper
{
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    /// <summary>
    /// Chuẩn hóa DateTime bất kỳ về UTC (chuyển đổi đúng Local -> UTC thay vì chỉ dán nhãn).
    /// </summary>
    public static DateTime ToUtc(DateTime value)
    {
        return value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
    }

    /// <summary>
    /// Chuyển đổi thời gian UTC sang Giờ Việt Nam (UTC+7) độc lập hệ điều hành Windows/Linux.
    /// </summary>
    public static DateTime ToVietnamTime(DateTime utcValue)
    {
        var utc = ToUtc(utcValue);
        return DateTime.SpecifyKind(utc + VietnamOffset, DateTimeKind.Unspecified);
    }
}
