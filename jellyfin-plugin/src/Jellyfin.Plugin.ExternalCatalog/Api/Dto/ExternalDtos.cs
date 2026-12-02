namespace Jellyfin.Plugin.ExternalCatalog.Api.Dto;

public enum ExternalItemKind
{
    Video,
    Audio,
    Episode,
    Folder
}

/// <summary>Neutral representation of a catalog entry, independent of the remote JSON shape.</summary>
public sealed record ExternalItem(
    string Id,
    string Title,
    string? Overview,
    string? ImageUrl,
    int? Year,
    ExternalItemKind Kind,
    string? Type = null,
    int? Index = null,
    int? ParentIndex = null,
    string? SeriesName = null);

public sealed record ExternalPage(IReadOnlyList<ExternalItem> Items, long? TotalCount);

/// <summary>A resolved playable stream.</summary>
public sealed record ExternalStream(
    string Url,
    string? Name,
    string? Container,
    double? DurationSeconds = null,
    string? VideoCodec = null,
    string? VideoProfile = null,
    int? VideoLevel = null,
    string? AudioCodec = null,
    int? AudioChannels = null,
    int? Width = null,
    int? Height = null,
    int? Bitrate = null);
