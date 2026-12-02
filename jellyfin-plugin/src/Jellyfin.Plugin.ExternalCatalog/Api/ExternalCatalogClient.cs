using System.Text.Json;
using Jellyfin.Plugin.ExternalCatalog.Configuration;
using Jellyfin.Plugin.ExternalCatalog.Networking;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ExternalCatalog.Api;

public sealed class ExternalCatalogClient : IExternalCatalogClient
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IHostResolver _resolver;
    private readonly IPluginConfigProvider _config;
    private readonly ILogger<ExternalCatalogClient> _logger;

    public ExternalCatalogClient(
        IHttpClientFactory httpClientFactory,
        IHostResolver resolver,
        IPluginConfigProvider config,
        ILogger<ExternalCatalogClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _resolver = resolver;
        _config = config;
        _logger = logger;
    }

    public async Task<ApiResponse?> GetJsonAsync(string path, CancellationToken cancellationToken)
    {
        var cfg = _config.Current;
        var tried = new List<string>();
        Exception? last = null;

        while (true)
        {
            var host = await _resolver.GetActiveHostAsync(tried, cancellationToken).ConfigureAwait(false);
            if (host is null)
            {
                throw new HttpRequestException("No reachable host configured.", last);
            }

            tried.Add(host);
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, cfg.RequestTimeoutSeconds)));

                var uri = new Uri(host + (path.StartsWith('/') ? path : "/" + path));
                using var request = HttpRequestFactory.Create(uri, cfg);
                using var response = await _httpClientFactory.CreateClient(HttpClientNames.ExternalCatalog)
                    .SendAsync(request, cts.Token).ConfigureAwait(false);

                var code = (int)response.StatusCode;
                if (code == 404 || code >= 500)
                {
                    // Re-probe: if the host is alive the error is resource-specific, otherwise rotate.
                    var alive = await _resolver.ReportFailureAsync(host, cancellationToken).ConfigureAwait(false);
                    if (alive)
                    {
                        if (code == 404)
                        {
                            return null;
                        }

                        throw new HttpRequestException($"Upstream returned {code} for {uri.AbsolutePath}.", null, response.StatusCode);
                    }

                    last = new HttpRequestException($"Host {host} returned {code} and failed its health probe.");
                    continue;
                }

                response.EnsureSuccessStatusCode();
                var body = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(body);
                return new ApiResponse(doc.RootElement.Clone(), host);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                if (ex is HttpRequestException { StatusCode: not null })
                {
                    throw; // real HTTP error from a live host (e.g. 401/403): do not rotate
                }

                _logger.LogWarning(ex, "Request to {Host} failed; rotating", host);
                _resolver.Invalidate(host);
                last = ex;
            }
        }
    }
}
