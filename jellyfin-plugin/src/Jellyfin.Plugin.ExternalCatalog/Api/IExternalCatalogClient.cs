using System.Text.Json;

namespace Jellyfin.Plugin.ExternalCatalog.Api;

/// <summary>JSON payload plus the base URL that served it (needed to absolutize relative URLs).</summary>
public sealed record ApiResponse(JsonElement Root, string BaseUrl);

public interface IExternalCatalogClient
{
    /// <summary>
    /// GETs <paramref name="path"/> (tokens already applied) on the active host,
    /// rotating hosts on DNS/timeout/5xx/404-with-dead-host. Returns null if the resource does not exist.
    /// </summary>
    Task<ApiResponse?> GetJsonAsync(string path, CancellationToken cancellationToken);
}
