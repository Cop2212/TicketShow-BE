using System.Text.Json;

namespace TicketShow.Application.Common.Helpers;

public static class JsonDefaults
{
    public static readonly JsonSerializerOptions CaseInsensitive = new()
    {
        PropertyNameCaseInsensitive = true
    };
}
