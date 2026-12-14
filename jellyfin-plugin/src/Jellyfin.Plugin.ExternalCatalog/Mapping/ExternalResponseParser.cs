using System.Text.Json;
using Jellyfin.Plugin.ExternalCatalog.Api.Dto;
using Jellyfin.Plugin.ExternalCatalog.Configuration;

namespace Jellyfin.Plugin.ExternalCatalog.Mapping;

/// <summary>Pure, config-driven translation of raw JSON into neutral DTOs.</summary>
public static class ExternalResponseParser
{
    public static ExternalPage ParseItems(JsonElement root, ItemMapping mapping, bool forceFolder = false)
    {
        var folderValues = Split(mapping.FolderTypeValues);
        var audioValues = Split(mapping.AudioTypeValues);
        var episodeValues = Split(mapping.EpisodeTypeValues);
        var items = new List<ExternalItem>();

        foreach (var el in JsonPathReader.GetArray(root, mapping.ItemsPath))
        {
            var id = JsonPathReader.GetString(el, mapping.IdPath);
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            var type = JsonPathReader.GetString(el, mapping.TypePath)?.Trim();
            var kind = forceFolder || (type is not null && folderValues.Contains(type))
                ? ExternalItemKind.Folder
                : type is not null && audioValues.Contains(type) ? ExternalItemKind.Audio
                : type is not null && episodeValues.Contains(type) ? ExternalItemKind.Episode : ExternalItemKind.Video;

            items.Add(new ExternalItem(
                id,
                JsonPathReader.GetString(el, mapping.TitlePath) ?? id,
                JsonPathReader.GetString(el, mapping.OverviewPath),
                JsonPathReader.GetString(el, mapping.ImagePath),
                JsonPathReader.GetYear(el, mapping.YearPath),
                kind,
                type?.ToLowerInvariant(),
                ReadInt(el, mapping.IndexPath),
                ReadInt(el, mapping.ParentIndexPath),
                string.IsNullOrWhiteSpace(mapping.SeriesNamePath) ? null : JsonPathReader.GetString(el, mapping.SeriesNamePath)));
        }

        return new ExternalPage(items, JsonPathReader.GetLong(root, mapping.TotalPath));
    }

    private static int? ReadInt(JsonElement el, string path) =>
        string.IsNullOrWhiteSpace(path) ? null : JsonPathReader.GetLong(el, path) is { } value ? (int)value : null;

    public static IReadOnlyList<ExternalStream> ParseStreams(JsonElement root, StreamMapping mapping)
    {
        var elements = string.IsNullOrWhiteSpace(mapping.StreamsPath)
            ? new[] { root }
            : JsonPathReader.GetArray(root, mapping.StreamsPath).ToArray();

        var streams = new List<ExternalStream>();
        foreach (var el in elements)
        {
            var url = JsonPathReader.GetString(el, mapping.UrlPath);
            if (string.IsNullOrWhiteSpace(url))
            {
                continue;
            }

            streams.Add(new ExternalStream(
                url,
                JsonPathReader.GetString(el, mapping.NamePath),
                JsonPathReader.GetString(el, mapping.ContainerPath),
                string.IsNullOrWhiteSpace(mapping.DurationPath) ? null : JsonPathReader.GetDouble(el, mapping.DurationPath),
                Text(el, mapping.VideoCodecPath),
                Text(el, mapping.VideoProfilePath),
                Number(el, mapping.VideoLevelPath),
                Text(el, mapping.AudioCodecPath),
                Number(el, mapping.AudioChannelsPath),
                Number(el, mapping.WidthPath),
                Number(el, mapping.HeightPath),
                Number(el, mapping.BitratePath),
                Number(el, mapping.VideoIndexPath),
                AudioTracks(el, mapping.AudioTracksPath),
                SubtitleTracks(el, mapping.SubtitleTracksPath),
                Text(el, mapping.SourceUrlPath)));
        }

        return streams;
    }

    private static IReadOnlyList<ExternalAudioTrack>? AudioTracks(JsonElement el, string path) =>
        string.IsNullOrWhiteSpace(path) ? null
            : JsonPathReader.GetArray(el, path)
                .Where(t => Number(t, "index") is not null)
                .Select(t => new ExternalAudioTrack(Number(t, "index")!.Value, Text(t, "language"), Text(t, "name"), JsonPathReader.GetString(t, "default") == "True"
                    || string.Equals(JsonPathReader.GetString(t, "default"), "true", StringComparison.OrdinalIgnoreCase)))
                .ToList();

    private static IReadOnlyList<ExternalSubtitleTrack>? SubtitleTracks(JsonElement el, string path) =>
        string.IsNullOrWhiteSpace(path) ? null
            : JsonPathReader.GetArray(el, path)
                .Where(t => !string.IsNullOrWhiteSpace(Text(t, "url")))
                .Select(t => new ExternalSubtitleTrack(Text(t, "url")!, Text(t, "language"), Text(t, "name"),
                    string.Equals(JsonPathReader.GetString(t, "forced"), "true", StringComparison.OrdinalIgnoreCase)))
                .ToList();

    private static string? Text(JsonElement el, string path) =>
        string.IsNullOrWhiteSpace(path) ? null : JsonPathReader.GetString(el, path);

    private static int? Number(JsonElement el, string path) =>
        string.IsNullOrWhiteSpace(path) || JsonPathReader.GetDouble(el, path) is not { } d ? null : (int)d;

    private static HashSet<string> Split(string? csv) =>
        (csv ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
}
