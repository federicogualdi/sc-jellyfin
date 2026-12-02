using Jellyfin.Plugin.ExternalCatalog.Networking;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.ExternalCatalog.Api;

/// <summary>Admin-only helper endpoints used by the configuration page.</summary>
[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("ExternalCatalog")]
public class ExternalCatalogController : ControllerBase
{
    private readonly CatalogSearchService _search;
    private readonly IHostResolver _resolver;

    public ExternalCatalogController(CatalogSearchService search, IHostResolver resolver)
    {
        _search = search;
        _resolver = resolver;
    }

    /// <summary>Returns the host that would currently be used (or 503 if none is reachable).</summary>
    [HttpGet("Host")]
    public async Task<ActionResult<object>> GetHost(CancellationToken cancellationToken)
    {
        var host = await _resolver.GetActiveHostAsync(null, cancellationToken).ConfigureAwait(false);
        return host is null ? StatusCode(503, new { error = "No reachable host" }) : new { host };
    }

    /// <summary>Runs a search with the saved configuration and returns the mapped items.</summary>
    [HttpGet("Search")]
    public async Task<ActionResult<object>> Search([FromQuery] string q, CancellationToken cancellationToken)
    {
        try
        {
            var items = await _search.SearchAsync(q, cancellationToken).ConfigureAwait(false);
            return new { count = items.Count, items };
        }
        catch (HttpRequestException ex)
        {
            return StatusCode(502, new { error = ex.Message });
        }
    }
}
