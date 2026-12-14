using Jellyfin.Plugin.ExternalCatalog.Configuration;
using Jellyfin.Plugin.ExternalCatalog.Mapping;
using Jellyfin.Plugin.ExternalCatalog.Networking;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ExternalCatalog.Api;

/// <summary>
/// Pass-through for stream playlists and segments. The player opens an address on this server; the request is
/// handed to the catalog service (same machine as the provider's viewer), whose answer is relayed as it arrives.
/// No ffmpeg, nothing is decoded or re-encoded. Open to anyone holding a valid signed key in the address.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("ExternalCatalog/hls/{token}")]
public class HlsProxyController : ControllerBase
{
    private readonly IPluginConfigProvider _config;
    private readonly IHostResolver _resolver;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<HlsProxyController> _logger;

    public HlsProxyController(IPluginConfigProvider config, IHostResolver resolver, IHttpClientFactory http, ILogger<HlsProxyController> logger)
    {
        _config = config;
        _resolver = resolver;
        _http = http;
        _logger = logger;
    }

    [HttpGet("proxy")]
    public async Task<IActionResult> Proxy(string token, [FromQuery] string u, [FromQuery] bool master, CancellationToken cancellationToken)
    {
        var cfg = _config.Current;
        if (!cfg.ProxyStreams || !ProxyToken.IsValid(cfg.ProxySecret, token, DateTimeOffset.UtcNow) || string.IsNullOrWhiteSpace(u))
        {
            return NotFound();
        }

        var host = await _resolver.GetActiveHostAsync(null, cancellationToken).ConfigureAwait(false);
        if (host is null)
        {
            return StatusCode(503);
        }

        var target = new Uri($"{host.TrimEnd('/')}/api/v1/hls/proxy?master={(master ? "true" : "false")}&u={Uri.EscapeDataString(u)}");
        var client = _http.CreateClient(HttpClientNames.ExternalCatalog);
        var request = HttpRequestFactory.Create(target, cfg);
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning("Stream proxy could not reach the catalog service: {Message}", ex.Message);
            return StatusCode(502);
        }

        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;
            response.Dispose();
            return StatusCode(status == 404 ? 404 : 502);
        }

        HttpContext.Response.RegisterForDispose(response);
        var contentType = response.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";
        if (contentType.Contains("mpegurl", StringComparison.OrdinalIgnoreCase))
        {
            Response.Headers.CacheControl = "no-store";
        }

        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return new FileStreamResult(stream, contentType);
    }
}
