using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.ExternalCatalog.Configuration;

/// <summary>A single HTTP header (name/value).</summary>
public class HeaderEntry
{
    public string Name { get; set; } = string.Empty;

    public string Value { get; set; } = string.Empty;
}

/// <summary>
/// Persistent plugin configuration (serialized to XML by Jellyfin).
/// Everything about the remote service is configurable: hosts, endpoint paths and JSON field mapping.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    // ---- Channel identity (restart required after change) ----
    public string ChannelName { get; set; } = "External Catalog";

    public string ChannelDescription { get; set; } = "Catalog served by an external REST API.";

    /// <summary>
    /// Jellyfin caches channel listings on disk for 3 hours, keyed by the channel DataVersion.
    /// Increase this number to flush that cache immediately (e.g. after changing the backend).
    /// </summary>
    public int CacheVersion { get; set; } = 1;

    // ---- Playback helpers ----

    /// <summary>
    /// Credits are not exposed by the catalog, so the "Outro" segment (skip / next episode prompt) is estimated:
    /// the last OutroPercent of the runtime, but never less than OutroMinSeconds. Both 0 = no segment.
    /// </summary>
    public int OutroPercent { get; set; } = 5;

    public int OutroMinSeconds { get; set; } = 30;

    /// <summary>
    /// Streams go through a pass-through proxy hosted by this plugin instead of being copied by ffmpeg: the
    /// player gets an address on this Jellyfin server, which hands the provider's playlists and segments on
    /// untouched. No server-side video work, the provider always sees this server's address, and the player
    /// picks quality, audio and subtitles by itself. Off = the stream is remuxed by Jellyfin as before.
    /// </summary>
    public bool ProxyStreams { get; set; }

    /// <summary>
    /// Container declared for proxied streams. Players only open directly what their device profile lists
    /// (mp4, mkv, ts...), whatever the address ends with; the player recognises HLS by the address itself.
    /// </summary>
    public string ProxyContainer { get; set; } = "mp4";

    /// <summary>Address clients use to reach this Jellyfin (e.g. https://jellyfin.example:8920). Empty = taken from the request.</summary>
    public string PublicUrl { get; set; } = string.Empty;

    /// <summary>Key that signs the proxy addresses; generated on first use.</summary>
    public string ProxySecret { get; set; } = string.Empty;

    // ---- Catalog sync (scheduled tasks "Sync catalog" / "Update catalog") ----

    /// <summary>Folders (by title, comma separated) the full sync walks into, besides the top-level ones.</summary>
    public string SyncFullFolders { get; set; } = "Per anno,Per piattaforma,Aggiunti di recente,In tendenza,Top 10 di oggi,In arrivo";

    /// <summary>Folders (by title) refreshed by the periodic "Update catalog" task (newest items only).</summary>
    public string SyncRecentFolders { get; set; } = "Tutti i titoli,Aggiunti di recente,In tendenza,Top 10 di oggi,In arrivo";

    /// <summary>Max items read from one folder by the full sync (the site stops at 1200 per query).</summary>
    public int SyncMaxFolderItems { get; set; } = 1200;

    /// <summary>Max items read from one folder by the periodic update.</summary>
    public int SyncRecentItems { get; set; } = 300;

    /// <summary>Pause between requests while syncing, to stay gentle with the remote site.</summary>
    public int SyncDelayMs { get; set; } = 500;

    // ---- Hosts / DNS ----

    /// <summary>Ordered list of base URLs (e.g. https://example.tld). First healthy one wins.</summary>
    public List<string> BaseUrls { get; set; } = new();

    /// <summary>Optional URL returning the current domain(s). Plain text (one URL per line) or JSON.</summary>
    public string ResolverEndpoint { get; set; } = string.Empty;

    /// <summary>If the resolver returns JSON: path to a string or array of strings (see JsonPath syntax).</summary>
    public string ResolverJsonPath { get; set; } = string.Empty;

    /// <summary>Path used to probe a host. Alive = HTTP status below 500 and not 404.</summary>
    public string HealthCheckPath { get; set; } = "/";

    public int HostCacheMinutes { get; set; } = 10;

    /// <summary>How long a failed host is skipped before being retried.</summary>
    public int HostQuarantineSeconds { get; set; } = 60;

    public int RequestTimeoutSeconds { get; set; } = 15;

    // ---- Request headers ----
    public string UserAgent { get; set; } = "Mozilla/5.0 (Jellyfin ExternalCatalog)";

    /// <summary>Headers sent to the API (auth tokens, Referer, ...).</summary>
    public List<HeaderEntry> RequestHeaders { get; set; } = new();

    /// <summary>Headers handed to the player when requesting the stream (Referer, User-Agent, ...).</summary>
    public List<HeaderEntry> StreamHeaders { get; set; } = new();

    // ---- Endpoints & mapping ----
    public EndpointConfig Endpoints { get; set; } = new();

    public ItemMapping CategoryMapping { get; set; } = new();

    public ItemMapping ItemMapping { get; set; } = new();

    public StreamMapping StreamMapping { get; set; } = new();
}

/// <summary>
/// Relative API paths. Tokens: {id} {query} {page} {offset} {limit}. Empty = feature disabled.
/// Paths are always appended to the currently active base URL.
/// </summary>
public class EndpointConfig
{
    /// <summary>Lists categories shown at the channel root. If empty, <see cref="RootItemsPath"/> is shown instead.</summary>
    public string CategoriesPath { get; set; } = "/api/v1/categories";

    /// <summary>Items of a category ({id}).</summary>
    public string CategoryItemsPath { get; set; } = "/api/v1/categories/{id}/items?page={page}";

    /// <summary>Items shown at root when CategoriesPath is empty.</summary>
    public string RootItemsPath { get; set; } = string.Empty;

    /// <summary>Children of a folder-type item ({id}), e.g. seasons/episodes.</summary>
    public string FolderChildrenPath { get; set; } = "/api/v1/items/{id}/children?page={page}";

    /// <summary>Search endpoint ({query}, {page}).</summary>
    public string SearchPath { get; set; } = "/api/v1/search?q={query}";

    /// <summary>Endpoint that resolves the stream(s) of an item ({id}); called at play time.</summary>
    public string StreamPath { get; set; } = "/api/v1/items/{id}";

    /// <summary>Page size used to compute {page}/{offset}/{limit}.</summary>
    public int PageSize { get; set; } = 50;

    /// <summary>
    /// Jellyfin asks a channel folder for its content in a single call (no start index/limit), then pages
    /// locally. The plugin therefore walks the service pages itself, up to this many items per folder.
    /// </summary>
    public int MaxItemsPerFolder { get; set; } = 600;
}

/// <summary>
/// Maps a JSON list response to items. Paths use a minimal JSONPath: "a.b[0].c"; use '|' for fallbacks ("poster|image").
/// </summary>
public class ItemMapping
{
    /// <summary>Path to the array of items. Empty = response root is the array.</summary>
    public string ItemsPath { get; set; } = "items";

    public string IdPath { get; set; } = "id";

    public string TitlePath { get; set; } = "title";

    public string OverviewPath { get; set; } = "description";

    public string ImagePath { get; set; } = "image";

    public string YearPath { get; set; } = "year";

    /// <summary>Path to the item type string (used with the *Values lists below).</summary>
    public string TypePath { get; set; } = "type";

    /// <summary>Comma-separated TypePath values that mean "folder" (e.g. "series,season").</summary>
    public string FolderTypeValues { get; set; } = "series,season,category";

    /// <summary>Comma-separated TypePath values that mean "audio" (everything else non-folder is video).</summary>
    public string AudioTypeValues { get; set; } = "audio,music,podcast";

    /// <summary>Comma-separated TypePath values that mean "episode" (lets Jellyfin chain episodes / next up).</summary>
    public string EpisodeTypeValues { get; set; } = "episode";

    /// <summary>Path to the episode number (episodes) or season number (seasons).</summary>
    public string IndexPath { get; set; } = "index";

    /// <summary>Path to the season number of an episode.</summary>
    public string ParentIndexPath { get; set; } = "parent_index";

    /// <summary>Path to the series title of an episode or season.</summary>
    public string SeriesNamePath { get; set; } = "series_title";

    /// <summary>Optional path to the total count (for paging).</summary>
    public string TotalPath { get; set; } = "total";
}

/// <summary>Maps the stream-resolution response to playable URLs.</summary>
public class StreamMapping
{
    /// <summary>Path to an array of streams. Empty = the response itself holds a single stream.</summary>
    public string StreamsPath { get; set; } = string.Empty;

    public string UrlPath { get; set; } = "stream_url|url";

    public string NamePath { get; set; } = "quality|name";

    /// <summary>Optional container/format path ("m3u8", "mp4"). Otherwise guessed from the URL extension.</summary>
    public string ContainerPath { get; set; } = "container";

    /// <summary>Optional path to the stream length in seconds (enables a real seek bar and resume positions).</summary>
    public string DurationPath { get; set; } = "duration";

    // What the stream declares about itself. When present Jellyfin knows the codecs and can copy the
    // stream instead of re-encoding it on the server. Leave a path empty to disable that detail.
    public string VideoCodecPath { get; set; } = "video_codec";

    public string VideoProfilePath { get; set; } = "video_profile";

    public string VideoLevelPath { get; set; } = "video_level";

    public string AudioCodecPath { get; set; } = "audio_codec";

    public string AudioChannelsPath { get; set; } = "audio_channels";

    public string WidthPath { get; set; } = "width";

    public string HeightPath { get; set; } = "height";

    public string BitratePath { get; set; } = "bitrate";

    /// <summary>Stream number of the video, and lists of audio / subtitle tracks (objects with index, language, name, default, forced, url).</summary>
    public string VideoIndexPath { get; set; } = "video_index";

    /// <summary>The provider's own playlist, handed to the pass-through proxy.</summary>
    public string SourceUrlPath { get; set; } = "source_url";

    public string AudioTracksPath { get; set; } = "audio_tracks";

    public string SubtitleTracksPath { get; set; } = "subtitle_tracks";
}
