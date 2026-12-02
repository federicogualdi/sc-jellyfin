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
                string.IsNullOrWhiteSpace(mapping.DurationPath) ? null : JsonPathReader.GetDouble(el, mapping.DurationPath)));
        }

        return streams;
    }

    private static HashSet<string> Split(string? csv) =>
        (csv ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
}
