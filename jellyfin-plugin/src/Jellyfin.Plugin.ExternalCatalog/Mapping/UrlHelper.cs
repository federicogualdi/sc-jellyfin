using System.Globalization;

namespace Jellyfin.Plugin.ExternalCatalog.Mapping;

public static class UrlHelper
{
    /// <summary>Replaces {tokens} in a path template with URL-escaped values. Unknown tokens are left empty.</summary>
    public static string ApplyTemplate(string template, IReadOnlyDictionary<string, string> tokens)
    {
        var result = template;
        foreach (var (key, value) in tokens)
        {
            result = result.Replace("{" + key + "}", Uri.EscapeDataString(value), StringComparison.OrdinalIgnoreCase);
        }

        return result;
    }

    public static IReadOnlyDictionary<string, string> PagingTokens(int startIndex, int pageSize)
    {
        pageSize = Math.Max(1, pageSize);
        return new Dictionary<string, string>
        {
            ["page"] = (startIndex / pageSize + 1).ToString(CultureInfo.InvariantCulture),
            ["offset"] = startIndex.ToString(CultureInfo.InvariantCulture),
            ["limit"] = pageSize.ToString(CultureInfo.InvariantCulture)
        };
    }

    /// <summary>Makes a possibly-relative URL absolute against the active base URL.</summary>
    public static string? Absolutize(string baseUrl, string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        if (url.StartsWith("//", StringComparison.Ordinal))
        {
            return new Uri(baseUrl).Scheme + ":" + url;
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out var abs) && (abs.Scheme is "http" or "https"))
        {
            return url;
        }

        return baseUrl.TrimEnd('/') + "/" + url.TrimStart('/');
    }

    public static string NormalizeBase(string url) => url.Trim().TrimEnd('/');
}
