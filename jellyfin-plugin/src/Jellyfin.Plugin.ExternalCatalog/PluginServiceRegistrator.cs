using Jellyfin.Plugin.ExternalCatalog.Api;
using Jellyfin.Plugin.ExternalCatalog.Channel;
using Jellyfin.Plugin.ExternalCatalog.Configuration;
using Jellyfin.Plugin.ExternalCatalog.Networking;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.ExternalCatalog;

public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        // Short pooled-connection lifetime so DNS changes are picked up quickly.
        serviceCollection.AddHttpClient(HttpClientNames.ExternalCatalog)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
                AutomaticDecompression = System.Net.DecompressionMethods.All,
                ConnectTimeout = TimeSpan.FromSeconds(10)
            });

        serviceCollection.AddSingleton<IPluginConfigProvider, PluginConfigProvider>();
        serviceCollection.AddSingleton<IHostResolver, HostResolver>();
        serviceCollection.AddSingleton<IExternalCatalogClient, ExternalCatalogClient>();
        serviceCollection.AddSingleton<CatalogSearchService>();

        // Jellyfin 12.x injects IEnumerable<IChannel> into ChannelManager: channels must be registered in DI.
        serviceCollection.AddSingleton<IChannel, ExternalCatalogChannel>();
        serviceCollection.AddHostedService<PlaybackTracker>();
        serviceCollection.AddSingleton<CatalogSync>();
        serviceCollection.AddSingleton<MediaBrowser.Controller.MediaSegments.IMediaSegmentProvider, OutroSegmentProvider>();
        serviceCollection.AddSingleton<MediaBrowser.Model.Tasks.IScheduledTask, FullCatalogSyncTask>();
        serviceCollection.AddSingleton<MediaBrowser.Model.Tasks.IScheduledTask, RecentCatalogSyncTask>();
        serviceCollection.AddSingleton<MediaBrowser.Model.Tasks.IScheduledTask, CleanupOldCopiesTask>();
    }
}
