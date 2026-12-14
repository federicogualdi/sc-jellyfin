using Jellyfin.Plugin.ExternalCatalog.Api;
using Jellyfin.Plugin.ExternalCatalog.Configuration;
using Jellyfin.Plugin.ExternalCatalog.Mapping;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Channels;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ExternalCatalog.Channel;

/// <summary>
/// Thin Jellyfin channel: builds the request path from config, delegates HTTP to the client,
/// parsing to <see cref="ExternalResponseParser"/> and conversion to the mappers.
/// </summary>
public class ExternalCatalogChannel : IChannel, IRequiresMediaInfoCallback
{
    private readonly IExternalCatalogClient _client;
    private readonly IPluginConfigProvider _config;
    private readonly ILogger<ExternalCatalogChannel> _logger;
    private readonly IServiceProvider _services;

    public ExternalCatalogChannel(
        IExternalCatalogClient client,
        IPluginConfigProvider config,
        ILogger<ExternalCatalogChannel> logger,
        IServiceProvider services)
    {
        _client = client;
        _config = config;
        _logger = logger;
        _services = services;
    }

    public string Name => _config.Current.ChannelName;

    public string Description => _config.Current.ChannelDescription;

    // the suffix drops lists cached with the old (shared) item ids
    public string DataVersion => _config.Current.CacheVersion.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".c1";

    public string HomePageUrl => string.Empty;

    public ChannelParentalRating ParentalRating => ChannelParentalRating.GeneralAudience;

    public InternalChannelFeatures GetChannelFeatures() => new()
    {
        MediaTypes = new List<ChannelMediaType> { ChannelMediaType.Video, ChannelMediaType.Audio },
        ContentTypes = new List<ChannelMediaContentType> { ChannelMediaContentType.Movie, ChannelMediaContentType.Song },
        MaxPageSize = Math.Max(1, _config.Current.Endpoints.PageSize),
        DefaultSortFields = new List<ChannelItemSortField> { ChannelItemSortField.DateCreated },
        SupportsSortOrderToggle = true,
        SupportsContentDownloading = false
    };

    public IEnumerable<ImageType> GetSupportedChannelImages() => Array.Empty<ImageType>();

    public Task<DynamicImageResponse> GetChannelImage(ImageType type, CancellationToken cancellationToken) =>
        Task.FromResult(new DynamicImageResponse { HasImage = false });

    public async Task<ChannelItemResult> GetChannelItems(InternalChannelItemQuery query, CancellationToken cancellationToken)
    {
        var cfg = _config.Current;
        var ep = cfg.Endpoints;
        var paging = UrlHelper.PagingTokens(query.StartIndex ?? 0, ep.PageSize);

        string template;
        ItemMapping mapping;
        var isCategoryList = false;
        var tokens = new Dictionary<string, string>(paging);
        var context = ExternalItemMapper.ContextFor(query.FolderId);

        if (string.IsNullOrEmpty(query.FolderId))
        {
            if (!string.IsNullOrWhiteSpace(ep.CategoriesPath))
            {
                template = ep.CategoriesPath;
                mapping = cfg.CategoryMapping;
                isCategoryList = true;
            }
            else
            {
                template = ep.RootItemsPath;
                mapping = cfg.ItemMapping;
            }
        }
        else
        {
            var (prefix, externalId) = ExternalItemMapper.ParseId(query.FolderId);
            tokens["id"] = externalId;
            template = prefix == ExternalItemMapper.CategoryPrefix ? ep.CategoryItemsPath : ep.FolderChildrenPath;
            mapping = cfg.ItemMapping;
        }

        if (string.IsNullOrWhiteSpace(template))
        {
            _logger.LogWarning("No endpoint configured for folder {FolderId}", query.FolderId ?? "<root>");
            return new ChannelItemResult();
        }

        var sync = SyncContext.Current;
        var maxItems = sync?.MaxItems ?? ep.MaxItemsPerFolder;
        var wantsAll = (query.StartIndex ?? 0) == 0 && query.Limit is null;
        var first = await FetchPageAsync(template, tokens, mapping, isCategoryList, context, cancellationToken).ConfigureAwait(false);
        if (first is null)
        {
            return new ChannelItemResult();
        }

        var items = first.Value.Items.ToList();
        var total = first.Value.Total;

        if (wantsAll && !isCategoryList && maxItems > ep.PageSize && items.Count >= ep.PageSize)
        {
            var target = (int)Math.Min(total ?? maxItems, maxItems);
            var offsets = Enumerable.Range(1, Math.Max(0, (target - 1) / ep.PageSize)).Select(n => n * ep.PageSize).ToList();
            using var gate = new SemaphoreSlim(sync is null ? 3 : 1);
            var tasks = offsets.Select(async offset =>
            {
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (sync is { DelayMs: > 0 })
                    {
                        await Task.Delay(sync.DelayMs, cancellationToken).ConfigureAwait(false);
                    }

                    var t = new Dictionary<string, string>(tokens);
                    foreach (var kv in UrlHelper.PagingTokens(offset, ep.PageSize))
                    {
                        t[kv.Key] = kv.Value;
                    }

                    for (var attempt = 1; ; attempt++)
                    {
                        try
                        {
                            return await FetchPageAsync(template, t, mapping, isCategoryList, context, cancellationToken).ConfigureAwait(false);
                        }
                        catch (HttpRequestException ex) when (attempt < 3)
                        {
                            _logger.LogDebug(ex, "Retrying folder page at offset {Offset}", offset);
                        }
                        catch (HttpRequestException ex)
                        {
                            // extra pages are best effort: keep what we already have
                            _logger.LogWarning(ex, "Skipping folder page at offset {Offset}", offset);
                            return null;
                        }
                    }
                }
                finally
                {
                    gate.Release();
                }
            }).ToList();

            foreach (var page in await Task.WhenAll(tasks).ConfigureAwait(false))
            {
                if (page is not null)
                {
                    items.AddRange(page.Value.Items);
                }
            }
        }

        var start = query.StartIndex ?? 0;
        _logger.LogInformation("Channel page folder={Folder} startIndex={Start} limit={Limit} -> {Count} items, total {Total}",
            query.FolderId ?? "<root>", query.StartIndex, query.Limit, items.Count, total);
        return new ChannelItemResult
        {
            Items = items,
            TotalRecordCount = wantsAll ? items.Count : (int)(total ?? (start + items.Count + (items.Count >= ep.PageSize ? 1 : 0)))
        };
    }

    private async Task<(List<ChannelItemInfo> Items, long? Total)?> FetchPageAsync(
        string template,
        IReadOnlyDictionary<string, string> tokens,
        ItemMapping mapping,
        bool isCategoryList,
        string context,
        CancellationToken cancellationToken)
    {
        var json = await _client.GetJsonAsync(UrlHelper.ApplyTemplate(template, tokens), cancellationToken).ConfigureAwait(false);
        if (json is null)
        {
            return null;
        }

        var page = ExternalResponseParser.ParseItems(json.Root, mapping, forceFolder: isCategoryList);
        return (page.Items.Select(i => ExternalItemMapper.ToChannelItem(i, json.BaseUrl, isCategoryList, context)).ToList(), page.TotalCount);
    }

    /// <summary>Called at play time so expiring tokens/links are always fresh.</summary>
    public async Task<IEnumerable<MediaSourceInfo>> GetChannelItemMediaInfo(string id, CancellationToken cancellationToken)
    {
        var cfg = _config.Current;
        var (_, externalId) = ExternalItemMapper.ParseId(id);
        var path = UrlHelper.ApplyTemplate(cfg.Endpoints.StreamPath, new Dictionary<string, string> { ["id"] = externalId });

        var response = await _client.GetJsonAsync(path, cancellationToken).ConfigureAwait(false);
        if (response is null)
        {
            return Array.Empty<MediaSourceInfo>();
        }

        var streams = ExternalResponseParser.ParseStreams(response.Root, cfg.StreamMapping);
        var sources = MediaSourceMapper.ToMediaSources(id, streams, response.BaseUrl, cfg.StreamHeaders, ProxyRouteFor(cfg));
        await StoreRuntimeAsync(id, sources, cancellationToken).ConfigureAwait(false);
        return sources;
    }

    /// <summary>The pass-through proxy address handed to players, or null when the option is off or no address is known.</summary>
    private ProxyRoute? ProxyRouteFor(PluginConfiguration cfg)
    {
        if (!cfg.ProxyStreams)
        {
            return null;
        }

        var publicUrl = cfg.PublicUrl.Trim();
        if (publicUrl.Length == 0)
        {
            var request = _services.GetService<Microsoft.AspNetCore.Http.IHttpContextAccessor>()?.HttpContext?.Request;
            if (request is null || !request.Host.HasValue)
            {
                _logger.LogWarning("Pass-through proxy is on but this server's address is unknown: set the public URL in the plugin settings");
                return null;
            }

            publicUrl = $"{request.Scheme}://{request.Host}{request.PathBase}";
        }

        if (string.IsNullOrEmpty(cfg.ProxySecret))
        {
            cfg.ProxySecret = ProxyToken.NewSecret();
            Plugin.Instance?.SaveConfiguration();
        }

        return new ProxyRoute(publicUrl, ProxyToken.Create(cfg.ProxySecret, DateTimeOffset.UtcNow.AddDays(14)),
            string.IsNullOrWhiteSpace(cfg.ProxyContainer) ? "mp4" : cfg.ProxyContainer.Trim());
    }

    /// <summary>
    /// Jellyfin decides "played / resumable" from the item's own RunTimeTicks, not from the media source.
    /// Channel items arrive without a runtime, so every playback would be stored as fully watched
    /// at position 0 (no resume, no continue watching). Copy the resolved length onto the item.
    /// </summary>
    private async Task StoreRuntimeAsync(string externalId, IReadOnlyList<MediaSourceInfo> sources, CancellationToken cancellationToken)
    {
        var ticks = sources.Select(s => s.RunTimeTicks).FirstOrDefault(t => t is > 0);
        if (ticks is null)
        {
            return;
        }

        try
        {
            var library = _services.GetRequiredService<ILibraryManager>();
            var items = ItemCopies.Find(library, externalId);
            foreach (var item in items.Where(i => i.RunTimeTicks != ticks))
            {
                item.RunTimeTicks = ticks;
                await library.UpdateItemAsync(item, item.GetParent(), ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
            }

            foreach (var episode in items.OfType<MediaBrowser.Controller.Entities.TV.Episode>())
            {
                await StoreOutroAsync(episode, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never break playback because the runtime could not be stored.
            _logger.LogWarning(ex, "Could not store runtime for {ExternalId}", externalId);
        }
    }

    /// <summary>Lets the registered segment provider write the estimated "Outro" for this episode.</summary>
    private async Task StoreOutroAsync(MediaBrowser.Controller.Entities.TV.Episode episode, CancellationToken cancellationToken)
    {
        var library = _services.GetRequiredService<ILibraryManager>();
        var segments = _services.GetRequiredService<MediaBrowser.Controller.MediaSegments.IMediaSegmentManager>();
        await segments.RunSegmentPluginProviders(episode, library.GetLibraryOptions(episode), true, cancellationToken).ConfigureAwait(false);
    }

    public bool IsEnabledFor(string userId) => true;
}
