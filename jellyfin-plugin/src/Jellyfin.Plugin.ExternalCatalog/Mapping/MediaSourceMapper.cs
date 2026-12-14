using Jellyfin.Plugin.ExternalCatalog.Api.Dto;
using Jellyfin.Plugin.ExternalCatalog.Configuration;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using System.Security.Cryptography;
using System.Text;

namespace Jellyfin.Plugin.ExternalCatalog.Mapping;

/// <summary>Where the pass-through proxy lives: this server's public address and the key signing the links.</summary>
public sealed record ProxyRoute(string PublicUrl, string Token, string Container = "mp4");

/// <summary>Pure mapper: resolved streams -> Jellyfin <see cref="MediaSourceInfo"/> (remote HTTP).</summary>
public static class MediaSourceMapper
{
    public static IReadOnlyList<MediaSourceInfo> ToMediaSources(
        string itemId,
        IReadOnlyList<ExternalStream> streams,
        string baseUrl,
        IEnumerable<HeaderEntry> streamHeaders,
        ProxyRoute? proxy = null)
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

            var proxied = proxy is not null && !string.IsNullOrWhiteSpace(s.SourceUrl);
            if (proxied)
            {
                // The player opens this address by itself; the proxy hands over the provider's playlists untouched.
                url = proxy!.PublicUrl.TrimEnd('/') + "/ExternalCatalog/hls/" + proxy.Token + "/master.m3u8?u="
                    + Uri.EscapeDataString(s.SourceUrl!);
            }

            var source = new MediaSourceInfo
            {
                Id = StableSourceId(itemId, i),
                Name = s.Name ?? $"Source {i + 1}",
                Path = url,
                Protocol = MediaProtocol.Http,
                IsRemote = true,
                Container = proxied ? proxy!.Container : s.Container ?? GuessContainer(url),
                // Without a runtime Jellyfin cannot seek and marks every playback as "fully played".
                RunTimeTicks = s.DurationSeconds is > 0 ? (long)(s.DurationSeconds.Value * TimeSpan.TicksPerSecond) : null,
                SupportsDirectPlay = true,
                SupportsDirectStream = true,
                SupportsTranscoding = true,
                Type = MediaSourceType.Default,
                RequiredHttpHeaders = proxied ? new Dictionary<string, string>() : new Dictionary<string, string>(headers)
            };
            DeclareStreams(source, s, baseUrl);
            result.Add(source);
        }

        return result;
    }

    /// <summary>
    /// Tells Jellyfin what the stream contains. Without it Jellyfin cannot know the codecs and plays safe by
    /// re-encoding everything on the server; with them it can copy the streams. Only declared when the
    /// catalog reported them for this very stream.
    /// </summary>
    private static void DeclareStreams(MediaSourceInfo source, ExternalStream s, string baseUrl)
    {
        if (string.IsNullOrWhiteSpace(s.VideoCodec))
        {
            return;
        }

        var videoIndex = s.VideoIndex ?? 0;
        var streams = new List<MediaStream>
        {
            new()
            {
                Index = videoIndex,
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

        var audio = s.AudioTracks is { Count: > 0 }
            ? s.AudioTracks
            : string.IsNullOrWhiteSpace(s.AudioCodec) ? Array.Empty<ExternalAudioTrack>() : new[] { new ExternalAudioTrack(videoIndex + 1, null, null, true) };
        foreach (var track in audio)
        {
            streams.Add(new MediaStream
            {
                Index = track.Index,
                Type = MediaStreamType.Audio,
                Codec = s.AudioCodec ?? "aac",
                Language = track.Language,
                Title = track.Name,
                Channels = s.AudioChannels ?? 2,
                IsDefault = track.IsDefault
            });
        }

        // External subtitle files get indexes after the playlist's own streams (ffmpeg never sees them).
        var next = streams.Max(m => m.Index) + 1;
        foreach (var sub in s.SubtitleTracks ?? Array.Empty<ExternalSubtitleTrack>())
        {
            streams.Add(new MediaStream
            {
                Index = next++,
                Type = MediaStreamType.Subtitle,
                Codec = "webvtt",
                Language = sub.Language,
                Title = sub.Name,
                IsForced = sub.IsForced,
                IsExternal = true,
                SupportsExternalStream = true,
                DeliveryMethod = SubtitleDeliveryMethod.External,
                Path = UrlHelper.Absolutize(baseUrl, sub.Url)
            });
        }

        source.MediaStreams = streams.OrderBy(m => m.Index).ToList();
        source.Bitrate = s.Bitrate;
        source.DefaultAudioStreamIndex = audio.FirstOrDefault(a => a.IsDefault)?.Index ?? audio.FirstOrDefault()?.Index;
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
