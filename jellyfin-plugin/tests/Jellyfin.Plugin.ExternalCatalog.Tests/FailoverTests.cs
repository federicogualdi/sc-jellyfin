using System.Net;
using Jellyfin.Plugin.ExternalCatalog.Api;
using Jellyfin.Plugin.ExternalCatalog.Configuration;
using Jellyfin.Plugin.ExternalCatalog.Networking;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.ExternalCatalog.Tests;

public class FailoverTests
{
    private sealed class Cfg(PluginConfiguration c) : IPluginConfigProvider { public PluginConfiguration Current => c; }

    private sealed class Factory(Func<HttpRequestMessage, HttpResponseMessage> respond) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Handler(respond));
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(respond(r));
    }

    private static (ExternalCatalogClient Client, HostResolver Resolver) Build(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var cfg = new Cfg(new PluginConfiguration { BaseUrls = { "https://dead.tld", "https://alive.tld" } });
        var factory = new Factory(respond);
        var resolver = new HostResolver(factory, cfg, NullLogger<HostResolver>.Instance);
        return (new ExternalCatalogClient(factory, resolver, cfg, NullLogger<ExternalCatalogClient>.Instance), resolver);
    }

    [Fact]
    public async Task Rotates_to_working_host_when_first_throws()
    {
        var (client, _) = Build(r => r.RequestUri!.Host == "dead.tld"
            ? throw new HttpRequestException("dns")
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"ok":true}""") });

        var res = await client.GetJsonAsync("/api/x", CancellationToken.None);

        Assert.NotNull(res);
        Assert.Equal("https://alive.tld", res!.BaseUrl);
    }

    [Fact]
    public async Task Resource_404_on_healthy_host_returns_null_without_rotating()
    {
        var (client, resolver) = Build(r => r.RequestUri!.AbsolutePath == "/missing"
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : r.RequestUri.Host == "dead.tld" ? throw new HttpRequestException("dns") : new HttpResponseMessage(HttpStatusCode.OK));

        Assert.Null(await client.GetJsonAsync("/missing", CancellationToken.None));
        Assert.Equal("https://alive.tld", await resolver.GetActiveHostAsync(null, CancellationToken.None));
    }
}
