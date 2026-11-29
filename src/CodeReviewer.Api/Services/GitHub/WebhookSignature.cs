using System.Security.Cryptography;
using System.Text;

namespace CodeReviewer.Api.Services.GitHub;

/// <summary>Validates GitHub webhook payloads signed with HMAC-SHA256.</summary>
public static class WebhookSignature
{
    private const string Prefix = "sha256=";

    public static bool IsValid(string payload, string signatureHeader, string secret)
    {
        if (string.IsNullOrEmpty(signatureHeader) ||
            !signatureHeader.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        byte[] provided;

        try
        {
            provided = Convert.FromHexString(signatureHeader[Prefix.Length..].Trim());
        }
        catch (FormatException)
        {
            return false;
        }

        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(payload));
        return CryptographicOperations.FixedTimeEquals(expected, provided);
    }

    /// <summary>Produces the header value GitHub sends; used by tests and manual checks.</summary>
    public static string Compute(string payload, string secret)
        => Prefix + Convert.ToHexString(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
}
