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

    public static ChannelItemInfo ToChannelItem(ExternalItem item, string baseUrl, bool isCategory)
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

        return info;
    }

    /// <summary>Splits a channel item id ("m:123") into its prefix and the external id.</summary>
    public static (string Prefix, string ExternalId) ParseId(string id)
    {
        foreach (var prefix in new[] { CategoryPrefix, FolderPrefix, MediaPrefix })
        {
            if (id.StartsWith(prefix, StringComparison.Ordinal))
            {
                return (prefix, id[prefix.Length..]);
            }
        }

        return (string.Empty, id);
    }
}
