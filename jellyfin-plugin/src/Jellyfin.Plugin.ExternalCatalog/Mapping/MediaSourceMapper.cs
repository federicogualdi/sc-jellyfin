using Jellyfin.Plugin.ExternalCatalog.Api.Dto;
using Jellyfin.Plugin.ExternalCatalog.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using System.Security.Cryptography;
using System.Text;

namespace Jellyfin.Plugin.ExternalCatalog.Mapping;

/// <summary>Pure mapper: resolved streams -> Jellyfin <see cref="MediaSourceInfo"/> (remote HTTP).</summary>
public static class MediaSourceMapper
{
    public static IReadOnlyList<MediaSourceInfo> ToMediaSources(
        string itemId,
        IReadOnlyList<ExternalStream> streams,
        string baseUrl,
        IEnumerable<HeaderEntry> streamHeaders)
    {
        var headers = streamHeaders
            .Where(h => !string.IsNullOrWhiteSpace(h.Name))
            .GroupBy(h => h.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last().Value);

        var result = new List<MediaSourceInfo>(streams.Count);
        for (var i = 0; i < streams.Count; i++)
        {
            var s = streams[i];
            var url = UrlHelper.Absolutize(baseUrl, s.Url);
            if (url is null)
            {
                continue;
            }

            var source = new MediaSourceInfo
            {
                Id = StableSourceId(itemId, i),
                Name = s.Name ?? $"Source {i + 1}",
                Path = url,
                Protocol = MediaProtocol.Http,
                IsRemote = true,
                Container = s.Container ?? GuessContainer(url),
                // Without a runtime Jellyfin cannot seek and marks every playback as "fully played".
                RunTimeTicks = s.DurationSeconds is > 0 ? (long)(s.DurationSeconds.Value * TimeSpan.TicksPerSecond) : null,
                SupportsDirectPlay = true,
                SupportsDirectStream = true,
                SupportsTranscoding = true,
                Type = MediaSourceType.Default,
                RequiredHttpHeaders = new Dictionary<string, string>(headers)
            };
            DeclareStreams(source, s);
            result.Add(source);
        }

        return result;
    }

    /// <summary>
    /// Tells Jellyfin what the stream contains. Without it Jellyfin cannot know the codecs and plays safe by
    /// re-encoding everything on the server; with them it can copy the streams. Only declared when the
    /// catalog reported them for this very stream.
    /// </summary>
    private static void DeclareStreams(MediaSourceInfo source, ExternalStream s)
    {
        if (string.IsNullOrWhiteSpace(s.VideoCodec))
        {
            return;
        }

        var streams = new List<MediaStream>
        {
            new()
            {
                Index = 0,
                Type = MediaStreamType.Video,
                Codec = s.VideoCodec,
                Profile = s.VideoProfile,
                Level = s.VideoLevel,
                Width = s.Width,
                Height = s.Height,
                BitRate = s.Bitrate,
                IsDefault = true,
                IsInterlaced = false
            }
        };

        if (!string.IsNullOrWhiteSpace(s.AudioCodec))
        {
            streams.Add(new MediaStream
            {
                Index = 1,
                Type = MediaStreamType.Audio,
                Codec = s.AudioCodec,
                Channels = s.AudioChannels ?? 2,
                IsDefault = true
            });
        }

        source.MediaStreams = streams;
        source.Bitrate = s.Bitrate;
        source.DefaultAudioStreamIndex = streams.Count > 1 ? 1 : null;
    }

    /// <summary>
    /// Jellyfin parses the media source id as a Guid in some HLS paths (e.g. trickplay lookup once the
    /// runtime is known), so ids like "m:sc-1-x-0" make master.m3u8 fail with a 500. Use a deterministic Guid.
    /// </summary>
    public static string StableSourceId(string itemId, int index)
    {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes($"{itemId}#{index}"));
        return new Guid(hash).ToString("N");
    }

    public static string? GuessContainer(string url)
    {
        var path = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.AbsolutePath : url;
        var ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        return ext.Length == 0 ? null : ext;
    }
}
