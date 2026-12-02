using Jellyfin.Plugin.ExternalCatalog.Configuration;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ExternalCatalog.Channel;

/// <summary>
/// Walks the channel folder tree through Jellyfin's channel manager so every title is stored in Jellyfin's
/// database (global search, recently added...). Posters stay remote: Jellyfin downloads them on first display.
/// </summary>
public sealed class CatalogSync
{
    private readonly IChannelManager _channels;
    private readonly IPluginConfigProvider _config;
    private readonly IEnumerable<IChannel> _channelProviders;
    private readonly ILogger<CatalogSync> _logger;

    public CatalogSync(
        IChannelManager channels,
        IPluginConfigProvider config,
        IEnumerable<IChannel> channelProviders,
        ILogger<CatalogSync> logger)
    {
        _channels = channels;
        _config = config;
        _channelProviders = channelProviders;
        _logger = logger;
    }

    public async Task RunAsync(bool full, IProgress<double> progress, CancellationToken cancellationToken)
    {
        var cfg = _config.Current;
        var channel = _channelProviders.OfType<ExternalCatalogChannel>().FirstOrDefault()
            ?? throw new InvalidOperationException("External Catalog channel not registered");
        var channelResult = await _channels.GetChannelsInternalAsync(new MediaBrowser.Model.Channels.ChannelQuery()).ConfigureAwait(false);
        var channelId = channelResult.Items.FirstOrDefault(c => string.Equals(c.Name, channel.Name, StringComparison.Ordinal))?.Id
            ?? throw new InvalidOperationException("Channel entity not found in Jellyfin");

        var settings = new SyncSettings(full ? cfg.SyncMaxFolderItems : cfg.SyncRecentItems, cfg.SyncDelayMs);
        var selected = new HashSet<string>(
            (full ? cfg.SyncFullFolders : cfg.SyncRecentFolders).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);

        var visited = 0;
        var stored = 0;

        async Task<IReadOnlyList<BaseItem>> ListAsync(Guid parentId)
        {
            SyncContext.Current = settings;
            try
            {
                var result = await _channels.GetChannelItemsInternal(
                    new InternalItemsQuery { ChannelIds = new[] { channelId }, ParentId = parentId },
                    new Progress<double>(),
                    cancellationToken).ConfigureAwait(false);
                stored += result.Items.Count;
                return result.Items;
            }
            finally
            {
                SyncContext.Current = null;
                visited++;
            }
        }

        async Task WalkAsync(Guid parentId, int depth, bool inherited)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var children = await ListAsync(parentId).ConfigureAwait(false);
            foreach (var child in children.Where(c => c.IsFolder && c is not Series && c is not Season))
            {
                if (depth == 0 || inherited || selected.Contains(child.Name))
                {
                    await WalkAsync(child.Id, depth + 1, depth > 0 && (inherited || full)).ConfigureAwait(false);
                }
            }

            if (depth == 1)
            {
                progress.Report(Math.Min(95, visited));
            }
        }

        _logger.LogInformation("Catalog sync started ({Mode})", full ? "full" : "recent");
        await WalkAsync(Guid.Empty, 0, false).ConfigureAwait(false);
        progress.Report(100);
        _logger.LogInformation("Catalog sync finished: {Folders} folders read, {Items} items stored", visited, stored);
    }
}

public abstract class CatalogSyncTaskBase : IScheduledTask
{
    private readonly CatalogSync _sync;
    private readonly bool _full;

    protected CatalogSyncTaskBase(CatalogSync sync, bool full)
    {
        _sync = sync;
        _full = full;
    }

    public abstract string Name { get; }

    public abstract string Key { get; }

    public abstract string Description { get; }

    public string Category => "External Catalog";

    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken) =>
        _sync.RunAsync(_full, progress, cancellationToken);

    public abstract IEnumerable<TaskTriggerInfo> GetDefaultTriggers();
}

public sealed class FullCatalogSyncTask : CatalogSyncTaskBase
{
    public FullCatalogSyncTask(CatalogSync sync)
        : base(sync, true)
    {
    }

    public override string Name => "Sync catalog (full)";

    public override string Key => "ExternalCatalogFullSync";

    public override string Description => "Reads the whole catalog (by year, new releases, trending...) into Jellyfin so it shows up in search. Run manually or monthly.";

    public override IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => Array.Empty<TaskTriggerInfo>();
}

public sealed class RecentCatalogSyncTask : CatalogSyncTaskBase
{
    public RecentCatalogSyncTask(CatalogSync sync)
        : base(sync, false)
    {
    }

    public override string Name => "Update catalog (new titles)";

    public override string Key => "ExternalCatalogRecentSync";

    public override string Description => "Reads only the newest titles of the catalog (a handful of requests).";

    public override IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => new[]
    {
        new TaskTriggerInfo { Type = TaskTriggerInfoType.DailyTrigger, TimeOfDayTicks = TimeSpan.FromHours(4).Ticks }
    };
}

/// <summary>
/// One-off cleanup: before folders got their own copies of a title, items were stored once under a shared id.
/// Those old rows would show up twice in search, so this removes every channel item without a folder context.
/// </summary>
public sealed class CleanupOldCopiesTask : IScheduledTask
{
    private readonly IChannelManager _channels;
    private readonly IEnumerable<IChannel> _channelProviders;
    private readonly ILibraryManager _library;
    private readonly ILogger<CleanupOldCopiesTask> _logger;

    public CleanupOldCopiesTask(
        IChannelManager channels,
        IEnumerable<IChannel> channelProviders,
        ILibraryManager library,
        ILogger<CleanupOldCopiesTask> logger)
    {
        _channels = channels;
        _channelProviders = channelProviders;
        _library = library;
        _logger = logger;
    }

    public string Name => "Remove old catalog copies";

    public string Key => "ExternalCatalogCleanup";

    public string Description => "Run once after updating from a version before 1.0.13: deletes the old single-copy titles so they don't show twice in search. Run the full sync afterwards.";

    public string Category => "External Catalog";

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var channel = _channelProviders.OfType<ExternalCatalogChannel>().FirstOrDefault()
            ?? throw new InvalidOperationException("External Catalog channel not registered");
        var channelResult = await _channels.GetChannelsInternalAsync(new MediaBrowser.Model.Channels.ChannelQuery()).ConfigureAwait(false);
        var channelId = channelResult.Items.FirstOrDefault(c => string.Equals(c.Name, channel.Name, StringComparison.Ordinal))?.Id
            ?? throw new InvalidOperationException("Channel entity not found in Jellyfin");

        var old = _library.GetItemList(new InternalItemsQuery { ChannelIds = new[] { channelId }, Recursive = true })
            .Where(i => i.ExternalId is { } id
                && Mapping.ExternalItemMapper.ParseFull(id) is { Context.Length: 0, ExternalId: var ext }
                && !ext.StartsWith("cat:", StringComparison.Ordinal)
                && !id.StartsWith(Mapping.ExternalItemMapper.CategoryPrefix, StringComparison.Ordinal))
            .ToList();
        _logger.LogInformation("Removing {Count} old catalog copies", old.Count);

        var done = 0;
        foreach (var item in old)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _library.DeleteItem(item, new DeleteOptions { DeleteFileLocation = false });
            progress.Report(100.0 * ++done / Math.Max(1, old.Count));
        }

        _logger.LogInformation("Old catalog copies removed: {Count}", done);
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => Array.Empty<TaskTriggerInfo>();
}
