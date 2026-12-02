using Jellyfin.Plugin.ExternalCatalog.Api.Dto;
using Jellyfin.Plugin.ExternalCatalog.Configuration;
using Jellyfin.Plugin.ExternalCatalog.Mapping;

namespace Jellyfin.Plugin.ExternalCatalog.Api;

/// <summary>Runs a catalog search using the configured endpoint and mapping.</summary>
public sealed class CatalogSearchService
{
    private readonly IExternalCatalogClient _client;
    private readonly IPluginConfigProvider _config;

    public CatalogSearchService(IExternalCatalogClient client, IPluginConfigProvider config)
    {
        _client = client;
        _config = config;
    }

    public async Task<IReadOnlyList<ExternalItem>> SearchAsync(string term, CancellationToken cancellationToken)
    {
        var cfg = _config.Current;
        if (string.IsNullOrWhiteSpace(cfg.Endpoints.SearchPath) || string.IsNullOrWhiteSpace(term))
        {
            return Array.Empty<ExternalItem>();
        }

        var tokens = new Dictionary<string, string>(UrlHelper.PagingTokens(0, cfg.Endpoints.PageSize)) { ["query"] = term };
        var response = await _client.GetJsonAsync(UrlHelper.ApplyTemplate(cfg.Endpoints.SearchPath, tokens), cancellationToken).ConfigureAwait(false);
        return response is null ? Array.Empty<ExternalItem>() : ExternalResponseParser.ParseItems(response.Root, cfg.ItemMapping).Items;
    }
}
