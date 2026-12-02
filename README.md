# Streaming Community for Jellyfin

Browse and watch an online streaming catalog from inside Jellyfin: movies and series by year, platform,
genre, top 10 and new releases, with resume, "next episode" and search.

## Why two pieces?

```
Jellyfin ──▶ Plugin ──▶ Catalog service ──▶ the site
```

- **Plugin (inside Jellyfin):** shows the catalog as a channel and plays it. Jellyfin plugins are not a good place
  to scrape a website or chase its changes.
- **Catalog service (add-on):** does the dirty work: talks to the site, finds the video link when you press Play,
  and follows the site when it changes domain. When the site changes, you only update this one.

You need both. Install the service first, then the plugin.

## 1. Install the Catalog service (Home Assistant)

1. *Settings → Add-ons → Add-on store → ⋮ → Repositories*, add `https://github.com/federicogualdi/sc-jellyfin`.
2. Install **Catalog service**.
3. In its *Configuration* set:
   - `provider`: `scuapi`, a provider built on the unofficial API library
     [streamingcommunity-unofficialapi](https://github.com/Blu-Tiger/streamingcommunity-unofficialapi) (module `scuapi`)
   - `domain`: the address of the site you want to browse (you choose it)
   - `vixsrc_domain`: the address of the video host used by that site (you choose it)
4. Start it. It listens on port `8100`.

Not on Home Assistant? Run it with Docker: `docker run -p 8100:8100 -e PROVIDER=scuapi -e DOMAIN=<site> -e VIXSRC_DOMAIN=<video-host> ghcr.io/federicogualdi/amd64-catalog-service`.

## 2. Install the Jellyfin plugin

1. *Dashboard → Plugins → Repositories → +*, add
   `https://raw.githubusercontent.com/federicogualdi/sc-jellyfin/main/manifest.json`.
2. *Catalog* tab → install **External Catalog**, then restart Jellyfin.
3. *Dashboard → Plugins → External Catalog*: set the base URL to your service, e.g. `http://<home-assistant-ip>:8100`.
4. A new channel called **External Catalog** appears in Jellyfin (you can rename it in the plugin settings).

## 3. Optional: make search find everything

Jellyfin search only finds titles it already knows. In *Dashboard → Scheduled Tasks → External Catalog*:

- **Sync catalog (full)**: run it once (it takes a while). It copies the catalog titles into Jellyfin.
- **Update catalog (new titles)**: runs daily and picks up the new ones.

Your local libraries are not touched.

## Updates

Both pieces update from their stores (Home Assistant add-on store, Jellyfin plugin catalog). If the site changes
domain, the service follows it automatically; if it ever cannot, set the new `domain` in the add-on.

More: [docs/INSTALL.md](docs/INSTALL.md) · [docs/CONFIGURATION.md](docs/CONFIGURATION.md) · [docs/API.md](docs/API.md)

Use only with services you are entitled to access.
