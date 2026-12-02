using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Model;
using MediaBrowser.Model.MediaSegments;

namespace Jellyfin.Plugin.ExternalCatalog.Channel;

/// <summary>
/// Estimated "Outro" for channel episodes (the catalog does not expose credits): the final OutroPercent of the
/// runtime, at least OutroMinSeconds. Jellyfin only serves segments created by a registered provider.
/// </summary>
public sealed class OutroSegmentProvider : IMediaSegmentProvider
{
    private readonly ILibraryManager _library;
    private readonly Configuration.IPluginConfigProvider _config;

    public OutroSegmentProvider(ILibraryManager library, Configuration.IPluginConfigProvider config)
    {
        _library = library;
        _config = config;
    }

    public string Name => "External Catalog";

    public ValueTask<bool> Supports(BaseItem item) =>
        ValueTask.FromResult(
            item is Episode && item.SourceType == SourceType.Channel
            && item.ExternalId is { } id && id.StartsWith(Mapping.ExternalItemMapper.MediaPrefix, StringComparison.Ordinal));

    public Task CleanupExtractedData(Guid itemId, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<IReadOnlyList<MediaSegmentDto>> GetMediaSegments(MediaSegmentGenerationRequest request, CancellationToken cancellationToken)
    {
        var cfg = _config.Current;
        var ticks = _library.GetItemById(request.ItemId)?.RunTimeTicks ?? 0;
        var length = Math.Max(ticks * cfg.OutroPercent / 100, cfg.OutroMinSeconds * TimeSpan.TicksPerSecond);
        length = Math.Min(length, ticks / 2);
        IReadOnlyList<MediaSegmentDto> result = ticks <= 0 || length <= 0
            ? Array.Empty<MediaSegmentDto>()
            : new[]
            {
                new MediaSegmentDto
                {
                    Id = Guid.NewGuid(),
                    ItemId = request.ItemId,
                    Type = MediaSegmentType.Outro,
                    StartTicks = ticks - length,
                    EndTicks = ticks
                }
            };
        return Task.FromResult(result);
    }
}
