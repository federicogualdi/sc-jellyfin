using Jellyfin.Plugin.ExternalCatalog.Api.Dto;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Model.Channels;

namespace Jellyfin.Plugin.ExternalCatalog.Mapping;

/// <summary>Pure mapper: neutral DTO -> Jellyfin <see cref="ChannelItemInfo"/>.</summary>
public static class ExternalItemMapper
{
    public const string CategoryPrefix = "c:";
    public const string FolderPrefix = "f:";
    public const string MediaPrefix = "m:";

    /// <summary>Provider id key holding the catalog's own id, shared by every copy of a title.</summary>
    public const string ProviderKey = "ExternalCatalog";

    private const char ContextSeparator = '~';

    /// <summary>
    /// Jellyfin keeps every item once, under one parent, and lists a folder from that parent link. A title that
    /// sits in several folders (year, platform, trending...) would therefore only show in the last one written.
    /// Each folder gets its own copy: the item id is prefixed with a context derived from the listing folder
    /// (children of a series inherit it). Section folders ("cat:...") are unique and stay unprefixed.
    /// </summary>
    public static ChannelItemInfo ToChannelItem(ExternalItem item, string baseUrl, bool isCategory, string context = "")
    {
        var info = new ChannelItemInfo
        {
            Name = item.Title,
            Overview = item.Overview,
            ImageUrl = UrlHelper.Absolutize(baseUrl, item.ImageUrl),
            ProductionYear = item.Year
        };

        if (item.Kind == ExternalItemKind.Folder)
        {
            info.Id = (isCategory ? CategoryPrefix : FolderPrefix) + item.Id;
            info.Type = ChannelItemType.Folder;
            info.FolderType = !isCategory && item.Type == "series" ? ChannelFolderType.Series
                : !isCategory && item.Type == "season" ? ChannelFolderType.Season
                : ChannelFolderType.Container;
            if (info.FolderType == ChannelFolderType.Season)
            {
                info.IndexNumber = item.Index;
                info.SeriesName = item.SeriesName;
            }
        }
        else
        {
            info.Id = MediaPrefix + item.Id;
            info.Type = ChannelItemType.Media;
            info.MediaType = item.Kind == ExternalItemKind.Audio ? ChannelMediaType.Audio : ChannelMediaType.Video;
            info.ContentType = item.Kind == ExternalItemKind.Audio ? ChannelMediaContentType.Song
                : item.Kind == ExternalItemKind.Episode ? ChannelMediaContentType.Episode : ChannelMediaContentType.Movie;
            if (item.Kind == ExternalItemKind.Episode)
            {
                info.IndexNumber = item.Index;
                info.ParentIndexNumber = item.ParentIndex;
                info.SeriesName = item.SeriesName;
            }
        }

        if (!isCategory && context.Length > 0 && !item.Id.StartsWith("cat:", StringComparison.Ordinal))
        {
            info.Id = context + ContextSeparator + info.Id;
        }

        if (!isCategory && !item.Id.StartsWith("cat:", StringComparison.Ordinal))
        {
            info.ProviderIds = new Dictionary<string, string> { [ProviderKey] = item.Id };
        }

        // Year folders carry a date so that sorting by date lists the newest year first.
        var year = YearFolder.Match(item.Id);
        if (year.Success)
        {
            info.DateCreated = new DateTime(int.Parse(year.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), 12, 31, 0, 0, 0, DateTimeKind.Utc);
        }

        return info;
    }

    private static readonly System.Text.RegularExpressions.Regex YearFolder = new(@"^cat:[a-z]+:year:(\d{4})$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Context for the children of the folder with this (possibly prefixed) channel id.</summary>
    public static string ContextFor(string? folderId)
    {
        if (string.IsNullOrEmpty(folderId))
        {
            return string.Empty;
        }

        var (context, _, external) = ParseFull(folderId);
        if (context.Length > 0)
        {
            return context;
        }

        var hash = System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(external));
        return Convert.ToHexString(hash, 0, 3).ToLowerInvariant();
    }

    /// <summary>True for a playable item id, with or without a context prefix.</summary>
    public static bool IsMedia(string? id) => id is not null && ParseId(id).Prefix == MediaPrefix;

    /// <summary>Splits a channel item id ("ab12cd~m:123") into context, prefix and external id.</summary>
    public static (string Context, string Prefix, string ExternalId) ParseFull(string id)
    {
        var context = string.Empty;
        var separator = id.IndexOf(ContextSeparator, StringComparison.Ordinal);
        if (separator is > 0 and <= 8 && id.IndexOf(':', StringComparison.Ordinal) > separator)
        {
            context = id[..separator];
            id = id[(separator + 1)..];
        }

        foreach (var prefix in new[] { CategoryPrefix, FolderPrefix, MediaPrefix })
        {
            if (id.StartsWith(prefix, StringComparison.Ordinal))
            {
                return (context, prefix, id[prefix.Length..]);
            }
        }

        return (context, string.Empty, id);
    }

    /// <summary>Splits a channel item id ("m:123") into its prefix and the external id.</summary>
    public static (string Prefix, string ExternalId) ParseId(string id)
    {
        var (_, prefix0, external0) = ParseFull(id);
        return (prefix0, external0);
    }
}
