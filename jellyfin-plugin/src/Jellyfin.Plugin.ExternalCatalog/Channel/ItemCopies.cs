using Jellyfin.Plugin.ExternalCatalog.Mapping;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.ExternalCatalog.Channel;

/// <summary>The same catalog title is stored once per folder it appears in; these helpers find all its copies.</summary>
public static class ItemCopies
{
    /// <summary>Real catalog id of a channel item (shared by all copies).</summary>
    public static string? RealId(BaseItem item)
    {
        if (item.ProviderIds.TryGetValue(ExternalItemMapper.ProviderKey, out var real) && !string.IsNullOrEmpty(real))
        {
            return real;
        }

        return item.ExternalId is { } id ? ExternalItemMapper.ParseId(id).ExternalId : null;
    }

    /// <summary>All copies of the title with this channel id (itself included).</summary>
    public static IReadOnlyList<BaseItem> Find(ILibraryManager library, string channelItemId)
    {
        var real = ExternalItemMapper.ParseId(channelItemId).ExternalId;
        var byProvider = library.GetItemList(new InternalItemsQuery
        {
            HasAnyProviderId = new Dictionary<string, string> { [ExternalItemMapper.ProviderKey] = real }
        });
        var own = library.GetItemList(new InternalItemsQuery { ExternalId = channelItemId });
        return byProvider.Concat(own).GroupBy(i => i.Id).Select(g => g.First()).ToList();
    }

    /// <summary>
    /// Fallback that does not rely on the provider-id index: every copy of a title has the same name and
    /// channel, and carries the same catalog id.
    /// </summary>
    private static IReadOnlyList<BaseItem> FindByName(ILibraryManager library, BaseItem item, string real)
    {
        return library.GetItemList(new InternalItemsQuery { ChannelIds = new[] { item.ChannelId }, Name = item.Name, Recursive = true })
            .Where(i => RealId(i) == real)
            .ToList();
    }

    /// <summary>All copies of the same title as <paramref name="item"/>, the item itself excluded.</summary>
    public static IReadOnlyList<BaseItem> Siblings(ILibraryManager library, BaseItem item)
    {
        var real = RealId(item);
        if (real is null)
        {
            return Array.Empty<BaseItem>();
        }

        var copies = Find(library, real).Where(i => i.Id != item.Id).ToList();
        return copies.Count > 0
            ? copies
            : FindByName(library, item, real).Where(i => i.Id != item.Id).ToList();
    }
}
