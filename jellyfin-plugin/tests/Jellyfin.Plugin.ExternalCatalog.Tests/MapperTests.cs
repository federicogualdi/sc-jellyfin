using System.Text.Json;
using Jellyfin.Plugin.ExternalCatalog.Api.Dto;
using Jellyfin.Plugin.ExternalCatalog.Configuration;
using Jellyfin.Plugin.ExternalCatalog.Mapping;
using Jellyfin.Plugin.ExternalCatalog.Networking;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Model.MediaInfo;
using Xunit;

namespace Jellyfin.Plugin.ExternalCatalog.Tests;

public class JsonPathReaderTests
{
    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Reads_nested_and_indexed_paths()
    {
        var root = Parse("""{"data":{"items":[{"n":"a"},{"n":"b"}]}}""");
        Assert.Equal("b", JsonPathReader.GetString(root, "data.items[1].n"));
        Assert.Equal("b", JsonPathReader.GetString(root, "$.data.items[1].n"));
    }

    [Fact]
    public void Uses_fallback_alternatives()
    {
        var root = Parse("""{"image":"x.png"}""");
        Assert.Equal("x.png", JsonPathReader.GetString(root, "poster|image"));
    }

    [Theory]
    [InlineData("""{"y":"2021-05-01"}""", 2021)]
    [InlineData("""{"y":1999}""", 1999)]
    [InlineData("""{"y":"n/a"}""", null)]
    public void Extracts_year(string json, int? expected) =>
        Assert.Equal(expected, JsonPathReader.GetYear(Parse(json), "y"));

    [Fact]
    public void Missing_path_returns_null() =>
        Assert.Null(JsonPathReader.GetString(Parse("{}"), "a.b"));
}

public class ParserAndMapperTests
{
    private static readonly ItemMapping Mapping = new()
    {
        ItemsPath = "results", IdPath = "id", TitlePath = "name", ImagePath = "img", TypePath = "kind",
        FolderTypeValues = "series", AudioTypeValues = "song"
    };

    [Fact]
    public void Parses_items_and_classifies_kinds()
    {
        var root = JsonDocument.Parse("""{"results":[{"id":1,"name":"A","kind":"movie"},{"id":2,"name":"B","kind":"series"},{"id":3,"name":"C","kind":"song"},{"name":"no id"}]}""").RootElement;
        var page = ExternalResponseParser.ParseItems(root, Mapping);
        Assert.Equal(new[] { ExternalItemKind.Video, ExternalItemKind.Folder, ExternalItemKind.Audio }, page.Items.Select(i => i.Kind));
    }

    [Fact]
    public void Maps_item_to_channel_item_with_absolute_image()
    {
        var item = new ExternalItem("7", "T", "o", "/p.jpg", 2020, ExternalItemKind.Video);
        var info = ExternalItemMapper.ToChannelItem(item, "https://h.tld/", isCategory: false);
        Assert.Equal("m:7", info.Id);
        Assert.Equal(ChannelItemType.Media, info.Type);
        Assert.Equal("https://h.tld/p.jpg", info.ImageUrl);
    }

    [Fact]
    public void Same_title_gets_a_different_id_in_each_folder()
    {
        var item = new ExternalItem("sc-1-x", "T", null, null, 2020, ExternalItemKind.Video);
        var a = ExternalItemMapper.ToChannelItem(item, "https://h.tld", false, ExternalItemMapper.ContextFor("f:cat:movie:trending"));
        var b = ExternalItemMapper.ToChannelItem(item, "https://h.tld", false, ExternalItemMapper.ContextFor("f:cat:movie:year:2020"));
        Assert.NotEqual(a.Id, b.Id);
        Assert.Equal("sc-1-x", ExternalItemMapper.ParseId(a.Id).ExternalId);
        Assert.Equal("sc-1-x", ExternalItemMapper.ParseId(b.Id).ExternalId);
        Assert.True(ExternalItemMapper.IsMedia(a.Id));
        Assert.Equal("sc-1-x", a.ProviderIds[ExternalItemMapper.ProviderKey]);
    }

    [Fact]
    public void Children_of_a_series_inherit_the_series_context_and_section_folders_stay_plain()
    {
        var series = new ExternalItem("sc-2-s", "S", null, null, null, ExternalItemKind.Folder, "series");
        var ctx = ExternalItemMapper.ContextFor("f:cat:tv:trending");
        var seriesInfo = ExternalItemMapper.ToChannelItem(series, "https://h.tld", false, ctx);
        Assert.Equal(ctx, ExternalItemMapper.ContextFor(seriesInfo.Id));
        var section = new ExternalItem("cat:movie:years", "Anni", null, null, null, ExternalItemKind.Folder);
        Assert.Equal("f:cat:movie:years", ExternalItemMapper.ToChannelItem(section, "https://h.tld", false, ctx).Id);
        Assert.Equal(("f:", "cat:movie:years"), ExternalItemMapper.ParseId("f:cat:movie:years"));
    }

    [Fact]
    public void Year_folders_carry_a_date_so_the_newest_year_sorts_first()
    {
        var y = new ExternalItem("cat:movie:year:2026", "2026", null, null, null, ExternalItemKind.Folder);
        Assert.Equal(new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc), ExternalItemMapper.ToChannelItem(y, "https://h.tld", false).DateCreated);
    }

    [Fact]
    public void Category_ids_are_prefixed_and_round_trip()
    {
        var item = new ExternalItem("5", "Cat", null, null, null, ExternalItemKind.Folder);
        var info = ExternalItemMapper.ToChannelItem(item, "https://h.tld", isCategory: true);
        Assert.Equal(("c:", "5"), ExternalItemMapper.ParseId(info.Id));
    }

    [Fact]
    public void Declares_the_codecs_the_catalog_reports_for_the_stream()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(
            """{"url":"/p.m3u8","video_codec":"h264","video_profile":"High","video_level":31,"audio_codec":"aac","width":1280,"height":720,"bitrate":1800000}""");
        var streams = ExternalResponseParser.ParseStreams(doc.RootElement, new StreamMapping());
        var source = MediaSourceMapper.ToMediaSources("m:1", streams, "https://h.tld", Array.Empty<HeaderEntry>()).Single();
        Assert.Equal(new[] { "h264", "aac" }, source.MediaStreams.Select(m => m.Codec));
        Assert.Equal((1280, 720), (source.MediaStreams[0].Width, source.MediaStreams[0].Height));
        Assert.Equal(1800000, source.Bitrate);
    }

    [Fact]
    public void Declares_audio_languages_and_external_subtitles_with_the_numbers_of_the_playlist()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(
            """
            {"url":"/api/v1/hls/master.m3u8?u=x","video_codec":"h264","audio_codec":"aac","video_index":2,
             "audio_tracks":[{"index":0,"language":"ita","name":"Italian","default":true},{"index":1,"language":"eng","name":"English","default":false}],
             "subtitle_tracks":[{"language":"ita","name":"Italian [Forced]","forced":true,"url":"/api/v1/hls/subtitle.vtt?u=y"}]}
            """);
        var streams = ExternalResponseParser.ParseStreams(doc.RootElement, new StreamMapping());
        var source = MediaSourceMapper.ToMediaSources("m:1", streams, "http://svc:8100", Array.Empty<HeaderEntry>()).Single();
        Assert.Equal("http://svc:8100/api/v1/hls/master.m3u8?u=x", source.Path);
        var byIndex = source.MediaStreams.ToDictionary(m => m.Index);
        Assert.Equal(MediaBrowser.Model.Entities.MediaStreamType.Video, byIndex[2].Type);
        Assert.Equal(("ita", true), (byIndex[0].Language, byIndex[0].IsDefault));
        Assert.Equal("eng", byIndex[1].Language);
        Assert.True(byIndex[3].IsExternal && byIndex[3].IsForced);
        Assert.Equal("http://svc:8100/api/v1/hls/subtitle.vtt?u=y", byIndex[3].Path);
        Assert.Equal(0, source.DefaultAudioStreamIndex);
    }

    [Fact]
    public void Proxy_option_hands_the_player_an_address_on_this_server()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(
            """{"url":"/api/v1/hls/master.m3u8?u=x","source_url":"https://p.tld/playlist/1?token=a&expires=2","video_codec":"h264","audio_codec":"aac"}""");
        var streams = ExternalResponseParser.ParseStreams(doc.RootElement, new StreamMapping());
        var headers = new[] { new HeaderEntry { Name = "Referer", Value = "https://h.tld/" } };
        var source = MediaSourceMapper.ToMediaSources("m:1", streams, "http://svc:8100", headers,
            new ProxyRoute("https://jf.tld:8920/", "123-abc")).Single();
        var custom = MediaSourceMapper.ToMediaSources("m:1", streams, "http://svc:8100", headers,
            new ProxyRoute("https://jf.tld", "1-a", "mkv")).Single();
        Assert.Equal("mkv", custom.Container);
        Assert.Equal("https://jf.tld:8920/ExternalCatalog/hls/123-abc/master.m3u8?u="
            + Uri.EscapeDataString("https://p.tld/playlist/1?token=a&expires=2"), source.Path);
        Assert.DoesNotContain("&", source.Path);  // Jellyfin turns '&' into '&amp;' when it passes the address to ffmpeg
        Assert.Equal("mp4", source.Container);
        Assert.Empty(source.RequiredHttpHeaders);
        Assert.True(source.SupportsDirectPlay);
    }

    [Fact]
    public void Proxy_option_without_a_provider_playlist_keeps_the_normal_address()
    {
        var streams = new[] { new ExternalStream("/v/master.m3u8", "HD", null) };
        var source = MediaSourceMapper.ToMediaSources("m:1", streams, "https://h.tld", Array.Empty<HeaderEntry>(),
            new ProxyRoute("https://jf.tld", "1-a")).Single();
        Assert.Equal("https://h.tld/v/master.m3u8", source.Path);
    }

    [Fact]
    public void Proxy_token_is_signed_and_expires()
    {
        var now = DateTimeOffset.UtcNow;
        var token = ProxyToken.Create("secret", now.AddDays(1));
        Assert.True(ProxyToken.IsValid("secret", token, now));
        Assert.False(ProxyToken.IsValid("other", token, now));
        Assert.False(ProxyToken.IsValid("secret", token, now.AddDays(2)));
        Assert.False(ProxyToken.IsValid("secret", "9999999999-" + new string('0', 64), now));
        Assert.False(ProxyToken.IsValid("secret", null, now));
        Assert.False(ProxyToken.IsValid("", token, now));
    }

    [Fact]
    public void Declares_nothing_when_the_catalog_reports_no_codecs()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""{"url":"/p.m3u8"}""");
        var streams = ExternalResponseParser.ParseStreams(doc.RootElement, new StreamMapping());
        var source = MediaSourceMapper.ToMediaSources("m:1", streams, "https://h.tld", Array.Empty<HeaderEntry>()).Single();
        Assert.Empty(source.MediaStreams);
    }

    [Fact]
    public void Maps_streams_to_remote_http_sources_with_headers()
    {
        var streams = new[] { new ExternalStream("/v/master.m3u8", "HD", null) };
        var sources = MediaSourceMapper.ToMediaSources("m:1", streams, "https://h.tld",
            new[] { new HeaderEntry { Name = "Referer", Value = "https://h.tld/" } });
        var s = Assert.Single(sources);
        Assert.True(s.IsRemote);
        Assert.Equal(MediaProtocol.Http, s.Protocol);
        Assert.Equal("https://h.tld/v/master.m3u8", s.Path);
        Assert.Equal("m3u8", s.Container);
        Assert.Equal("https://h.tld/", s.RequiredHttpHeaders["Referer"]);
    }

    [Fact]
    public void Stream_duration_becomes_runtime_ticks()
    {
        var streams = new[] { new ExternalStream("/v/master.m3u8", "HD", "m3u8", 6410.5) };
        var s = Assert.Single(MediaSourceMapper.ToMediaSources("m:1", streams, "https://h.tld", Array.Empty<HeaderEntry>()));
        Assert.Equal(64_105_000_000L, s.RunTimeTicks);
    }

    [Fact]
    public void Missing_or_zero_duration_leaves_runtime_unset()
    {
        var streams = new[] { new ExternalStream("/a.m3u8", null, null), new ExternalStream("/b.m3u8", null, null, 0) };
        var sources = MediaSourceMapper.ToMediaSources("m:1", streams, "https://h.tld", Array.Empty<HeaderEntry>());
        Assert.All(sources, x => Assert.Null(x.RunTimeTicks));
    }

    [Fact]
    public void Parser_reads_duration_from_json()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("{\"url\":\"https://h/x\",\"container\":\"m3u8\",\"duration\":8175.7}");
        var stream = Assert.Single(ExternalResponseParser.ParseStreams(doc.RootElement, new StreamMapping()));
        Assert.Equal("m3u8", stream.Container);
        Assert.Equal(8175.7, stream.DurationSeconds);
    }

    [Fact]
    public void Episodes_and_seasons_carry_series_metadata()
    {
        var json = System.Text.Json.JsonDocument.Parse(
            "{\"items\":[{\"id\":\"s:s1\",\"title\":\"Stagione 1\",\"type\":\"season\",\"index\":1,\"series_title\":\"Show\"},"
            + "{\"id\":\"s:s1e2\",\"title\":\"Due\",\"type\":\"episode\",\"index\":2,\"parent_index\":1,\"series_title\":\"Show\"}]}");
        var page = ExternalResponseParser.ParseItems(json.RootElement, new Jellyfin.Plugin.ExternalCatalog.Configuration.ItemMapping());
        var season = ExternalItemMapper.ToChannelItem(page.Items[0], "https://h.tld", false);
        var episode = ExternalItemMapper.ToChannelItem(page.Items[1], "https://h.tld", false);
        Assert.Equal(MediaBrowser.Model.Channels.ChannelFolderType.Season, season.FolderType);
        Assert.Equal(1, season.IndexNumber);
        Assert.Equal(MediaBrowser.Model.Channels.ChannelMediaContentType.Episode, episode.ContentType);
        Assert.Equal((2, 1, "Show"), (episode.IndexNumber, episode.ParentIndexNumber, episode.SeriesName));
    }

    [Fact]
    public void Source_ids_are_stable_parseable_guids()
    {
        var streams = new[] { new ExternalStream("/a.m3u8", null, null), new ExternalStream("/b.m3u8", null, null) };
        var first = MediaSourceMapper.ToMediaSources("m:sc-1-x", streams, "https://h.tld", Array.Empty<HeaderEntry>());
        var again = MediaSourceMapper.ToMediaSources("m:sc-1-x", streams, "https://h.tld", Array.Empty<HeaderEntry>());
        Assert.All(first, s => Assert.True(Guid.TryParse(s.Id, out _)));
        Assert.Equal(first.Select(s => s.Id), again.Select(s => s.Id));
        Assert.NotEqual(first[0].Id, first[1].Id);
    }

    [Fact]
    public void Url_template_escapes_tokens() =>
        Assert.Equal("/s?q=a%20b&p=2", UrlHelper.ApplyTemplate("/s?q={query}&p={page}",
            new Dictionary<string, string> { ["query"] = "a b", ["page"] = "2" }));
}

public class ResolverResponseParserTests
{
    [Fact]
    public void Parses_plain_text_lines() =>
        Assert.Equal(new[] { "https://a.tld", "https://b.tld" },
            ResolverResponseParser.Parse("https://a.tld/\nhttps://b.tld\nnot-a-url", null));

    [Fact]
    public void Parses_json_array_by_path() =>
        Assert.Equal(new[] { "https://a.tld" }, ResolverResponseParser.Parse("""{"d":["https://a.tld"]}""", "d"));
}
