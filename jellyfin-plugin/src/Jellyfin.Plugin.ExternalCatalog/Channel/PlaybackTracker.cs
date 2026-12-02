using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ExternalCatalog.Channel;

/// <summary>
/// Keeps "Continue watching" meaningful for channel episodes.
/// Jellyfin drops positions below its minimum-resume percentage (so a few seconds of an episode leave no trace)
/// and never lists the next episode of a channel series on the home screen. After each stop this tracker
/// (1) restores the real position of an interrupted item and (2) queues the next episode as resumable.
/// </summary>
public sealed class PlaybackTracker : IHostedService
{
    /// <summary>Position given to the next episode so it shows up in Continue Watching (1 second).</summary>
    private const long NextEpisodeTicks = TimeSpan.TicksPerSecond;

    private readonly ISessionManager _sessions;
    private readonly IUserDataManager _userData;
    private readonly ILibraryManager _library;
    private readonly ILogger<PlaybackTracker> _logger;

    public PlaybackTracker(
        ISessionManager sessions,
        IUserDataManager userData,
        ILibraryManager library,
        ILogger<PlaybackTracker> logger)
    {
        _sessions = sessions;
        _userData = userData;
        _library = library;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _sessions.PlaybackStopped += OnPlaybackStopped;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _sessions.PlaybackStopped -= OnPlaybackStopped;
        return Task.CompletedTask;
    }

    private void OnPlaybackStopped(object? sender, PlaybackStopEventArgs e)
    {
        try
        {
            var item = e.Item;
            if (item is null || item.SourceType != SourceType.Channel
                || item.ExternalId is null || !item.ExternalId.StartsWith(Mapping.ExternalItemMapper.MediaPrefix, StringComparison.Ordinal))
            {
                return;
            }

            foreach (var user in e.Users)
            {
                var data = _userData.GetUserData(user, item);
                if (data is null)
                {
                    continue;
                }

                if (!e.PlayedToCompletion && !data.Played && data.PlaybackPositionTicks == 0
                    && e.PlaybackPositionTicks is > TimeSpan.TicksPerSecond)
                {
                    data.PlaybackPositionTicks = e.PlaybackPositionTicks.Value;
                    _userData.SaveUserData(user, item, data, UserDataSaveReason.PlaybackProgress, CancellationToken.None);
                }
                else if (data.Played && item is Episode episode)
                {
                    QueueNext(user, episode);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not update watch state after playback");
        }
    }

    private void QueueNext(Jellyfin.Database.Implementations.Entities.User user, Episode current)
    {
        var seriesId = current.SeriesId;
        if (seriesId == Guid.Empty)
        {
            return;
        }

        var episodes = _library.GetItemList(new InternalItemsQuery
        {
            AncestorIds = new[] { seriesId },
            IncludeItemTypes = new[] { BaseItemKind.Episode },
            Recursive = true
        }).OfType<Episode>().OrderBy(e => e.ParentIndexNumber ?? 0).ThenBy(e => e.IndexNumber ?? 0).ToList();

        var position = episodes.FindIndex(e => e.Id == current.Id);
        if (position < 0 || position + 1 >= episodes.Count)
        {
            return;
        }

        var next = episodes[position + 1];
        var nextData = _userData.GetUserData(user, next);
        if (nextData is null || nextData.Played || nextData.PlaybackPositionTicks > 0)
        {
            return;
        }

        nextData.PlaybackPositionTicks = NextEpisodeTicks;
        nextData.LastPlayedDate = DateTime.UtcNow;  // rank it first in Continue Watching
        _userData.SaveUserData(user, next, nextData, UserDataSaveReason.PlaybackProgress, CancellationToken.None);
        _logger.LogInformation("Queued next episode {Name} in continue watching", next.Name);
    }
}
