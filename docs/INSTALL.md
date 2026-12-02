# Install

## 1. Catalog service
**Home Assistant OS:** *Settings → Add-ons → Add-on store → ⋮ → Repositories*, add
`https://github.com/federicogualdi/sc-jellyfin`, install "Catalog service", set `provider`
(and `domain` / `vixsrc_domain` for `scuapi`), start it (port 8100). Updates show up in the store after a new
`addon-v*` release.

**Docker / local:**
```
cd catalog-service
docker build -t catalog-service . && docker run -p 8100:8100 -e PROVIDER=demo catalog-service
# or: pip install -r requirements.txt && python -m uvicorn app.main:app --port 8100
```

## 2. Jellyfin plugin
**From the repository (updates automatically):** *Dashboard → Plugins → Repositories → +*, add
`https://raw.githubusercontent.com/federicogualdi/sc-jellyfin/main/manifest.json`, then install "External Catalog"
from the Catalog tab and restart Jellyfin.

**Manual build:**
```
cd jellyfin-plugin && dotnet build -c Release
```
Copy `src/Jellyfin.Plugin.ExternalCatalog/bin/Release/net10.0/Jellyfin.Plugin.ExternalCatalog.dll` to
`<jellyfin-data>/plugins/ExternalCatalog_<version>/`, restart Jellyfin, then
*Dashboard → Plugins → External Catalog* and set the catalog-service URL.

## Releasing updates (maintainer)
- Plugin: bump `version` in `jellyfin-plugin/meta.json` and the csproj, commit, then
  `git tag plugin-v<version> && git push --tags` (builds the zip, publishes the release, updates `manifest.json`).
- Add-on: bump `version` in `homeassistant-addon/config.yaml`, commit, then
  `git tag addon-v<version> && git push --tags` (builds and pushes the GHCR images).
- GHCR packages are private on first push: set them to **Public** once (GitHub → Packages → Package settings).
