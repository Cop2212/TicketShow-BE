using System.Security.Cryptography;
using System.Text;

namespace TicketShow.Application.Common.Helpers;

public static class TokenHashHelper
{
    public static string ComputeSha256Hex(string rawToken)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(rawToken));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
