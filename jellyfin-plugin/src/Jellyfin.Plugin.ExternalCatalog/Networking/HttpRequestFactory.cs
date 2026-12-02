using Jellyfin.Plugin.ExternalCatalog.Configuration;

namespace Jellyfin.Plugin.ExternalCatalog.Networking;

/// <summary>Builds outgoing requests with the configured User-Agent and headers.</summary>
public static class HttpRequestFactory
{
    public static HttpRequestMessage Create(Uri uri, PluginConfiguration config)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (!string.IsNullOrWhiteSpace(config.UserAgent))
        {
            request.Headers.TryAddWithoutValidation("User-Agent", config.UserAgent);
        }

        foreach (var header in config.RequestHeaders.Where(h => !string.IsNullOrWhiteSpace(h.Name)))
        {
            request.Headers.TryAddWithoutValidation(header.Name.Trim(), header.Value);
        }

        return request;
    }
}
