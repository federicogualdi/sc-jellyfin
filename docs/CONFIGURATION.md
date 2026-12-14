# Configuration (plugin + catalog service)

Generic Jellyfin 12.4 (.NET 10) channel plugin. It browses and plays a catalog served by **any** REST/JSON API:
hosts, endpoint paths and JSON field mapping are all configured from the dashboard.

> Use it only with services you are entitled to access (your own library, open-licensed or official APIs).

## Features
- **Host failover**: ordered `BaseUrls` + optional *resolver endpoint* (plain text or JSON). Active host is cached,
  health-probed, and rotated on DNS errors, timeouts, 5xx, or 404 when the host fails its probe
  (a 404 on a healthy host is just "item not found").
- **Configurable endpoints** with tokens `{id} {query} {page} {offset} {limit}`.
- **Configurable JSON mapping** (`a.b[0].c`, `x|y` fallbacks) for categories, items and streams.
- **Streams resolved at play time** (`IRequiresMediaInfoCallback`), so expiring links/tokens stay valid.
  Per-stream headers (Referer, UA…) are passed to the player.
- Short `PooledConnectionLifetime` (2 min) to avoid stale DNS.

## Layout
```
jellyfin-plugin/src/Jellyfin.Plugin.ExternalCatalog/
  Configuration/  PluginConfiguration, configPage.html (dashboard UI)
  Networking/     HostResolver (cache/probe/rotate), request factory, resolver parser
  Api/            ExternalCatalogClient (failover HTTP), DTOs, admin controller, search service
  Mapping/        JsonPathReader, ExternalResponseParser, ExternalItemMapper, MediaSourceMapper (pure)
  Channel/        ExternalCatalogChannel (thin orchestration)
jellyfin-plugin/tests/            xUnit: mappers, parser, failover
```

## Build & install
```
dotnet build -c Release
```
Copy `jellyfin-plugin/src/Jellyfin.Plugin.ExternalCatalog/bin/Release/net10.0/Jellyfin.Plugin.ExternalCatalog.dll` into
`<jellyfin-data>/plugins/ExternalCatalog_1.0.0.0/`, restart Jellyfin, then open
*Dashboard → Plugins → External Catalog*.

## Search limitation (Jellyfin 10.11+)
`ISearchableChannel` no longer exists in the 10.11 API, so the global search bar cannot call the plugin.
Items you have browsed are indexed by Jellyfin's own search. A search endpoint is provided for testing the
mapping: `GET /ExternalCatalog/Search?q=...` (admin) and the "Test search" button in the config page.

## Catalog service providers
The `catalog-service` webserver supports `demo`, `generic`, and `scuapi` providers. To use the bundled
StreamingCommunity adapter, configure the add-on options:

```yaml
provider: scuapi
domain: "streamingcommunity.example"
vixsrc_domain: "vixsrc.example"
```

`domain` is the StreamingCommunity host (host name or `https://` URL); `vixsrc_domain` is the VixSrc host
used to resolve signed HLS playlists. The adapter implements search, series season/episode navigation,
and stream resolution. The supplied StreamingCommunity API has no catalog/categories endpoint, so its
Film/Serie TV category entries are placeholders and category browsing currently returns no items; search
is the supported discovery flow. Stream URLs are resolved on demand and are not cached.

## Playback and catalog sync (plugin settings)

- `OutroPercent` / `OutroMinSeconds`: the catalog does not expose credits, so each episode gets an estimated
  "Outro" segment (last `OutroPercent`% of the runtime, at least `OutroMinSeconds`), written when the stream is
  resolved. Clients use it for the "skip / next episode" prompt. Both 0 disables it.
- Scheduled tasks (Dashboard > Scheduled Tasks > External Catalog):
  - **Sync catalog (full)**: walks `SyncFullFolders` (by year, new releases, trending...) up to `SyncMaxFolderItems`
    per folder and stores every title in Jellyfin so global search finds it. Manual or monthly.
  - **Update catalog (new titles)**: reads only the newest `SyncRecentItems` titles of `SyncRecentFolders`. Daily at 04:00.
  - Requests towards the site are sequential with `SyncDelayMs` between them. Posters are not downloaded by the sync:
    Jellyfin fetches each one the first time it is displayed.
- `MaxItemsPerFolder`: how many titles are loaded when a folder is opened (the site limits any listing to 1200).

## Domain changes

The service keeps the upstream domain alive without restarts:

1. Every probe follows redirects; if the site moved, the new host is adopted after checking it still serves the
   StreamingCommunity front-end (guards against clones and parked domains).
2. When no configured domain (`domain`, `fallback_domains`) answers, it reads the public Telegram channel
   `telegram_channel` (default `Streaming_community_sito`, via `https://t.me/s/<channel>`, no login needed), takes the
   newest announcement and uses the domain in the "Nuovo" line (blocked ones are struck through and ignored).
3. A background watcher re-reads the channel every `telegram_poll_minutes` (default 10) and switches as soon as the
   active domain is announced as blocked or stops answering. Set `telegram_channel` to empty to disable it.
4. `vixsrc_fallback_domains` are tried in order when `vixsrc_domain` fails; the one that works is remembered.

Posters are served through `/api/v1/img/<file>` (a redirect to the current CDN), so URLs stored by Jellyfin survive
a domain change. Manual override stays available: `POST /admin/domain {"domain": "..."}`.

## Fast start, audio languages and subtitles (add-on options)

The streaming host publishes a master playlist with every quality, audio language and up to ~40 subtitle tracks.
Opening all of them is what makes a stream take several seconds to start. The service now serves Jellyfin a small
playlist with only what you want, and hands the subtitles over as plain files.

| Option | Default | Meaning |
|---|---|---|
| `stream_simplify` | `true` | `false` = give Jellyfin the host's own playlist (slower start) |
| `stream_audio_languages` | `ita,eng` | Audio languages to keep, preferred first (the first one is the default audio) |
| `stream_subtitle_languages` | `ita,eng` | Subtitle languages offered in the player |
| `stream_max_height` | `0` | Highest video height (e.g. `720`, `480`); `0` = best available |
| `stream_prefetch` | `4` | Segments the pass-through proxy downloads ahead of the player (`0` = off) |

Jellyfin still picks the audio and subtitles from your own profile preferences when they match; you can change
them from the player menu while watching. If a playlist cannot be read, the service falls back to the host's own one.

## Pass-through streaming (no ffmpeg on the server)

By default Jellyfin opens the stream with ffmpeg, copies it into another container and sends it to the player.
With the plugin option **"Pass the stream through this server without ffmpeg"** (off by default) the player
instead gets an address on your Jellyfin server (`/ExternalCatalog/hls/<signed key>/proxy`). The plugin hands every
request to the catalog service, which fetches playlists, keys and segments from the provider and returns them
untouched (the playlists only get their addresses pointed back at the proxy). Nothing is decoded or re-encoded,
the provider always sees the server's own address, and the player chooses quality, audio and subtitles itself.

- Needs no new open port: clients keep using the Jellyfin address they already use.
- **Public URL** (plugin setting, optional): the address clients use to reach Jellyfin. Empty = taken from the request.
  Jellyfin remembers a title's sources for a while, so set it if you reach the server from both home and outside.
- The service downloads the next segments ahead of the player (`stream_prefetch`, default 4) and keeps them in memory
  for a few minutes (up to ~96 MB).
- Whether the player opens the address directly depends on its device profile; if it does not, switch the option off.
