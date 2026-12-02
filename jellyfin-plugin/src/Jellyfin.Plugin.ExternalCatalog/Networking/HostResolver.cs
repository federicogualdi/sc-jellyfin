using Jellyfin.Plugin.ExternalCatalog.Configuration;
using Jellyfin.Plugin.ExternalCatalog.Mapping;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ExternalCatalog.Networking;

/// <summary>
/// Host resolution strategy:
/// 1. candidates = configured BaseUrls + domains returned by the optional resolver endpoint (cached);
/// 2. the first candidate passing the health probe becomes the cached active host;
/// 3. failures quarantine a host for a while and the next candidate is tried.
/// </summary>
public sealed class HostResolver : IHostResolver, IDisposable
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IPluginConfigProvider _config;
    private readonly ILogger<HostResolver> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, DateTime> _quarantine = new(StringComparer.OrdinalIgnoreCase);

    private string? _activeHost;
    private DateTime _activeUntil = DateTime.MinValue;
    private IReadOnlyList<string> _resolverHosts = Array.Empty<string>();
    private DateTime _resolverUntil = DateTime.MinValue;

    public HostResolver(IHttpClientFactory httpClientFactory, IPluginConfigProvider config, ILogger<HostResolver> logger)
    {
        _httpClientFactory = httpClientFactory;
        _config = config;
        _logger = logger;
    }

    public async Task<string?> GetActiveHostAsync(IReadOnlyCollection<string>? exclude, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var cfg = _config.Current;
            var now = DateTime.UtcNow;

            if (_activeHost is not null && now < _activeUntil && exclude?.Contains(_activeHost, StringComparer.OrdinalIgnoreCase) != true)
            {
                return _activeHost;
            }

            var candidates = await GetCandidatesAsync(cfg, cancellationToken).ConfigureAwait(false);
            foreach (var candidate in candidates)
            {
                if (exclude?.Contains(candidate, StringComparer.OrdinalIgnoreCase) == true)
                {
                    continue;
                }

                if (_quarantine.TryGetValue(candidate, out var until) && until > now)
                {
                    continue;
                }

                if (await ProbeAsync(candidate, cfg, cancellationToken).ConfigureAwait(false))
                {
                    if (!string.Equals(_activeHost, candidate, StringComparison.OrdinalIgnoreCase))
                    {
                        _logger.LogInformation("Active host is now {Host}", candidate);
                    }

                    _activeHost = candidate;
                    _activeUntil = DateTime.UtcNow.AddMinutes(Math.Max(1, cfg.HostCacheMinutes));
                    return candidate;
                }

                Quarantine(candidate, cfg);
            }

            _logger.LogWarning("No healthy host found among {Count} candidates", candidates.Count);
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> ReportFailureAsync(string host, CancellationToken cancellationToken)
    {
        var cfg = _config.Current;
        var alive = await ProbeAsync(host, cfg, cancellationToken).ConfigureAwait(false);
        if (!alive)
        {
            Invalidate(host);
        }

        return alive;
    }

    public void Invalidate(string host)
    {
        lock (_quarantine)
        {
            Quarantine(host, _config.Current);
            if (string.Equals(_activeHost, host, StringComparison.OrdinalIgnoreCase))
            {
                _activeHost = null;
                _activeUntil = DateTime.MinValue;
            }
        }
    }

    public void Dispose() => _gate.Dispose();

    private void Quarantine(string host, PluginConfiguration cfg)
    {
        _quarantine[host] = DateTime.UtcNow.AddSeconds(Math.Max(5, cfg.HostQuarantineSeconds));
        _logger.LogWarning("Host {Host} marked unhealthy for {Seconds}s", host, cfg.HostQuarantineSeconds);
    }

    private async Task<IReadOnlyList<string>> GetCandidatesAsync(PluginConfiguration cfg, CancellationToken ct)
    {
        var all = new List<string>();

        // Resolver-provided domains first: they are the freshest source of truth.
        if (!string.IsNullOrWhiteSpace(cfg.ResolverEndpoint))
        {
            if (DateTime.UtcNow >= _resolverUntil)
            {
                try
                {
                    using var cts = CreateTimeout(cfg, ct);
                    using var request = HttpRequestFactory.Create(new Uri(cfg.ResolverEndpoint), cfg);
                    using var response = await _httpClientFactory.CreateClient(HttpClientNames.ExternalCatalog)
                        .SendAsync(request, cts.Token).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    var body = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                    _resolverHosts = ResolverResponseParser.Parse(body, cfg.ResolverJsonPath);
                    _resolverUntil = DateTime.UtcNow.AddMinutes(Math.Max(1, cfg.HostCacheMinutes));
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UriFormatException)
                {
                    _logger.LogWarning(ex, "Resolver endpoint failed; using configured hosts only");
                    _resolverUntil = DateTime.UtcNow.AddSeconds(30);
                }
            }

            all.AddRange(_resolverHosts);
        }

        all.AddRange(cfg.BaseUrls.Where(u => !string.IsNullOrWhiteSpace(u)).Select(UrlHelper.NormalizeBase));
        return all.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private async Task<bool> ProbeAsync(string host, PluginConfiguration cfg, CancellationToken ct)
    {
        try
        {
            using var cts = CreateTimeout(cfg, ct);
            var path = string.IsNullOrWhiteSpace(cfg.HealthCheckPath) ? "/" : cfg.HealthCheckPath;
            using var request = HttpRequestFactory.Create(new Uri(host + (path.StartsWith('/') ? path : "/" + path)), cfg);
            using var response = await _httpClientFactory.CreateClient(HttpClientNames.ExternalCatalog)
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            var code = (int)response.StatusCode;
            return code < 500 && code != 404;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UriFormatException)
        {
            if (ct.IsCancellationRequested)
            {
                throw;
            }

            _logger.LogDebug(ex, "Probe failed for {Host}", host);
            return false;
        }
    }

    private static CancellationTokenSource CreateTimeout(PluginConfiguration cfg, CancellationToken ct)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, cfg.RequestTimeoutSeconds)));
        return cts;
    }
}
