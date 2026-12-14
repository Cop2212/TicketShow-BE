using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using QRCoder;
using TicketShow.Application.Common.Interfaces;

namespace TicketShow.Infrastructure.Services;

public class QrSignatureService : IQrSignatureService
{
    private const string FallbackSecret = "IndustrialSuperSecretKeyForTicketShowHMAC2026SecureHash999!";
    private readonly byte[] _secretKeyBytes;
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public QrSignatureService(IConfiguration configuration, IHostEnvironment? environment = null)
    {
        var secret = configuration["QrCode:SecretKey"];
        if (environment != null && !environment.IsDevelopment() && (string.IsNullOrWhiteSpace(secret) || secret == FallbackSecret))
        {
            throw new InvalidOperationException("QrCode:SecretKey không được sử dụng giá trị mặc định trong môi trường non-Development.");
        }

        _secretKeyBytes = Encoding.UTF8.GetBytes(string.IsNullOrWhiteSpace(secret) ? FallbackSecret : secret);
    }

    public string GenerateQRSignedData(string ticketCode, Guid eventId, string customerEmail)
    {
        var payload = new QrPayload(
            TicketCode: ticketCode,
            EventId: eventId,
            Email: customerEmail,
            Timestamp: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        );

        var payloadJson = JsonSerializer.Serialize(payload, _jsonOptions);
        var signature = ComputeHexHmac(payloadJson);

        var container = new
        {
            payload,
            signature
        };

        return JsonSerializer.Serialize(container, _jsonOptions);
    }

    public bool VerifyQRSignedData(string qrCodeString)
    {
        try
        {
            using var doc = JsonDocument.Parse(qrCodeString);
            var root = doc.RootElement;

            if (!root.TryGetProperty("payload", out var payloadElement) ||
                !root.TryGetProperty("signature", out var signatureElement))
            {
                return false;
            }

            var signature = signatureElement.GetString();
            if (string.IsNullOrWhiteSpace(signature)) return false;

            var payloadJson = payloadElement.GetRawText();
            var expectedSignature = ComputeHexHmac(payloadJson);

            var sigBytes = Encoding.UTF8.GetBytes(signature.ToLowerInvariant());
            var expBytes = Encoding.UTF8.GetBytes(expectedSignature);

            return CryptographicOperations.FixedTimeEquals(sigBytes, expBytes);
        }
        catch
        {
            return false;
        }
    }

    public QrPayload? ParseQrPayload(string qrCodeString)
    {
        try
        {
            using var doc = JsonDocument.Parse(qrCodeString);
            var root = doc.RootElement;
            if (root.TryGetProperty("payload", out var payloadElement))
            {
                return JsonSerializer.Deserialize<QrPayload>(payloadElement.GetRawText(), _jsonOptions);
            }
            return null;
        }
        catch
        {
            return null;
        }
    }

    public string GenerateQrBase64Image(string qrData)
    {
        using var qrGenerator = new QRCodeGenerator();
        using var qrCodeData = qrGenerator.CreateQrCode(qrData, QRCodeGenerator.ECCLevel.Q);
        using var pngQrCode = new PngByteQRCode(qrCodeData);
        var qrCodeImageBytes = pngQrCode.GetGraphic(20);
        return Convert.ToBase64String(qrCodeImageBytes);
    }

    private const string OrderAccessDomainPrefix = "ORDER_ACCESS|";

    public string GenerateOrderAccessToken(string orderCode, string customerEmail, DateTime expiresAtUtc)
    {
        var normalizedEmail = customerEmail.Trim().ToLowerInvariant();
        var expUnix = new DateTimeOffset(DateTime.SpecifyKind(expiresAtUtc, DateTimeKind.Utc)).ToUnixTimeSeconds();
        var rawPayload = $"{orderCode.Trim()}|{normalizedEmail}|{expUnix}";
        var sig = ComputeHexHmac(OrderAccessDomainPrefix + rawPayload);
        var encodedPayload = Convert.ToBase64String(Encoding.UTF8.GetBytes(rawPayload));
        return $"{encodedPayload}.{sig}";
    }

    public bool VerifyOrderAccessToken(string? token, string orderCode, string? expectedEmail = null)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;

        try
        {
            var dotIdx = token.IndexOf('.');
            if (dotIdx <= 0 || dotIdx >= token.Length - 1) return false;

            var encodedPayload = token[..dotIdx];
            var providedSig = token[(dotIdx + 1)..];
            var rawPayload = Encoding.UTF8.GetString(Convert.FromBase64String(encodedPayload));

            var expectedSig = ComputeHexHmac(OrderAccessDomainPrefix + rawPayload);
            var sigBytes = Encoding.UTF8.GetBytes(providedSig.ToLowerInvariant());
            var expBytes = Encoding.UTF8.GetBytes(expectedSig);
            if (!CryptographicOperations.FixedTimeEquals(sigBytes, expBytes)) return false;

            var parts = rawPayload.Split('|');
            if (parts.Length != 3) return false;

            if (!string.Equals(parts[0], orderCode.Trim(), StringComparison.OrdinalIgnoreCase))
                return false;

            if (!string.IsNullOrWhiteSpace(expectedEmail) &&
                !string.Equals(parts[1], expectedEmail.Trim(), StringComparison.OrdinalIgnoreCase))
                return false;

            if (!long.TryParse(parts[2], out var expUnix)) return false;
            var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return expUnix >= nowUnix;
        }
        catch
        {
            return false;
        }
    }

    private string ComputeHexHmac(string raw)
    {
        using var hmac = new HMACSHA256(_secretKeyBytes);
        var hashBytes = hmac.ComputeHash(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }
}
