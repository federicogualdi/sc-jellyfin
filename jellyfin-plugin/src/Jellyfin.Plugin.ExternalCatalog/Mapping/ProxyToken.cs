using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Jellyfin.Plugin.ExternalCatalog.Mapping;

/// <summary>
/// Signed, expiring key placed in the address of the pass-through proxy. The player cannot send a Jellyfin
/// login with every segment, so the address itself proves it was handed out by this server.
/// </summary>
public static class ProxyToken
{
    public static string Create(string secret, DateTimeOffset expires)
    {
        var stamp = expires.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        return stamp + "-" + Sign(secret, stamp);
    }

    public static bool IsValid(string secret, string? token, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(token))
        {
            return false;
        }

        var dash = token.IndexOf('-', StringComparison.Ordinal);
        if (dash <= 0 || !long.TryParse(token.AsSpan(0, dash), NumberStyles.None, CultureInfo.InvariantCulture, out var expires))
        {
            return false;
        }

        var expected = Encoding.ASCII.GetBytes(Sign(secret, token[..dash]));
        var given = Encoding.ASCII.GetBytes(token[(dash + 1)..]);
        return CryptographicOperations.FixedTimeEquals(expected, given) && expires >= now.ToUnixTimeSeconds();
    }

    public static string NewSecret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private static string Sign(string secret, string stamp)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes("hls:" + stamp)));
    }
}
