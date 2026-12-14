"""StreamingCommunity provider backed by the bundled StreamingCommunity API client."""
import asyncio
import datetime
import re
import time
from collections import OrderedDict
from typing import Any
from urllib.parse import urljoin, urlparse

from .. import hls
from .streamingcommunity_api import API
from ..config import Settings
from ..domain import DomainManager
from ..errors import NotFound, UpstreamError
from ..models import Category, Item, StreamInfo
from .base import Provider

_SERVICES = (("netflix", "Netflix"), ("prime", "Prime Video"), ("disney", "Disney+"),
             ("apple", "Apple TV+"), ("now", "NOW"), ("hbo", "HBO Max"))
_FIRST_YEAR = 1950
_CACHE_TTL = 600.0  # seconds: listings are cached so Jellyfin/sync never hammers the site
_MAX_PARALLEL = 2  # simultaneous requests towards the site
_DURATION_MARGIN = 5.0  # seconds trimmed from the reported runtime
_EPISODE_ID = re.compile(r"^(?P<slug>.+):s(?P<season>\d+)e(?P<episode>\d+)$")
_SEASON_ID = re.compile(r"^(?P<slug>.+):s(?P<season>\d+)$")
_PROXY_CACHE_BYTES = 96 * 1024 * 1024   # segments kept in memory by the pass-through proxy
_PROXY_CACHE_SECONDS = 300.0
_PROXY_MAX_ORDER = 6000                 # remembered "segment -> next segments" entries
_PROXY_MAX_HOSTS = 64


def _year(value: Any):
    if not value:
        return None
    match = re.search(r"\d{4}", str(value))
    return int(match.group()) if match else None


_PREFERRED_IMAGES = ("poster", "cover")


def _image_path(filename: str) -> str:
    """Domain-independent poster URL: the service redirects to the current CDN, so stored URLs never go stale."""
    return f"/api/v1/img/{filename}"


def _image(images: Any, cdn: str = ""):
    if isinstance(images, str):
        return images
    if isinstance(images, dict):
        if images.get("filename") and cdn:
            return _image_path(images["filename"])
        for key in ("poster", "cover", "url", "src"):
            if images.get(key):
                return str(images[key])
    if isinstance(images, list):
        # StreamingCommunity: [{"type": "poster", "filename": "x.webp"}, ...] served from the CDN.
        for wanted in _PREFERRED_IMAGES:
            for image in images:
                if isinstance(image, dict) and image.get("type") == wanted and image.get("filename") and cdn:
                    return _image_path(image["filename"])
        for image in images:
            found = _image(image, cdn)
            if found:
                return found
    return None


def _fetch_text(url: str) -> str:
    import requests
    r = requests.get(url, headers={"user-agent": "Mozilla/5.0"}, timeout=15)
    if r.status_code != 200:
        raise UpstreamError(f"stream playlist unavailable ({r.status_code})")
    return r.text


def _fetch_bytes(url: str):
    import requests
    r = requests.get(url, headers={"user-agent": "Mozilla/5.0"}, timeout=20)
    if r.status_code != 200:
        raise UpstreamError(f"stream resource unavailable ({r.status_code})")
    return r.content, r.headers.get("content-type", "application/octet-stream")


class ScuapiProvider(Provider):
    """Maps StreamingCommunity search/load data to the service's neutral models."""

    def __init__(self, cfg: Settings, domains: DomainManager):
        self.cfg = cfg
        self.domains = domains
        self._cache: dict = {}
        self._gate = None
        self.vixsrc_domain = cfg.vixsrc_domain.strip().replace("https://", "").replace("http://", "").rstrip("/")
        self._vixsrc_candidates = [d for d in (self.vixsrc_domain, *(
            x.replace("https://", "").replace("http://", "").rstrip("/") for x in cfg.vixsrc_fallback_domains)) if d]
        domains.validator = self._looks_like_site
        # pass-through proxy: hosts seen inside playlists of an allowed host, a small memory cache and read-ahead
        self._learned_hosts: set = set()
        self._blobs: "OrderedDict[str, tuple]" = OrderedDict()   # url -> (body, content type, stored at)
        self._blob_bytes = 0
        self._inflight: dict = {}
        self._next: dict = {}

    @staticmethod
    async def _looks_like_site(base: str) -> bool:
        """True when `base` serves the StreamingCommunity front-end (guards against cloned/parked domains)."""
        import html
        import json as _json
        import requests

        def check() -> bool:
            try:
                r = requests.get(base + "/it", headers={"user-agent": "Mozilla/5.0"}, timeout=8)
                m = re.search(r'data-page="([^"]+)"', r.text)
                props = _json.loads(html.unescape(m.group(1))).get("props", {}) if m else {}
                return r.status_code == 200 and "sliders" in props and "genres" in props and "cdn_url" in props
            except Exception:
                return False

        return await asyncio.to_thread(check)

    async def _client(self) -> API:
        active = await self.domains.get()
        parsed = urlparse(active if "://" in active else "https://" + active)
        if not parsed.hostname:
            raise UpstreamError("invalid StreamingCommunity domain")
        return API(parsed.netloc)

    @staticmethod
    def _content_slug(item_id: str) -> str:
        # Jellyfin IDs are URL path segments, so the provider's slug remains opaque.
        if item_id.startswith("sc-"):
            return item_id[3:]
        return item_id

    @staticmethod
    def _map_search_result(raw: dict[str, Any], cdn: str = "") -> Item | None:
        content_id, slug, name = raw.get("id"), raw.get("slug"), raw.get("name")
        if content_id is None or not slug or not name:
            return None
        kind = str(raw.get("type") or raw.get("media_type") or "").lower()
        item_type = "series" if kind in ("tv", "serie", "series", "show") else "movie"
        image = _image(raw.get("images") or raw.get("image") or raw.get("poster"), cdn)
        # For movies last_air_date is the release date; for series it is the latest episode, so skip it.
        released = raw.get("release_date") or raw.get("year") or (raw.get("last_air_date") if item_type == "movie" else None)
        return Item(
            id=f"sc-{content_id}-{slug}", title=str(name), type=item_type,
            description=raw.get("plot") or raw.get("description"),
            image=image, year=_year(released),
        )

    async def categories(self) -> list[Category]:
        return [Category(id="films", title="Film"), Category(id="series", title="Serie TV")]

    # --- navigation tree -------------------------------------------------
    # films / series -> sections (cat:<kind>:<section>) -> titles. "genres" nests one more level.
    _SECTIONS = (
        ("top10", "Top 10 di oggi"),
        ("trending", "In tendenza"),
        ("latest", "Aggiunti di recente"),
        ("upcoming", "In arrivo"),
        ("genres", "Generi"),
        ("services", "Per piattaforma"),
        ("years", "Per anno"),
        ("all", "Tutti i titoli"),
    )

    @staticmethod
    def _kind(category_id: str) -> str:
        return "movie" if category_id == "films" else "tv"

    async def category_items(self, category_id: str, page: int, page_size: int):
        if category_id not in ("films", "series"):
            raise NotFound(f"category {category_id}")
        if page > 1:
            return [], len(self._SECTIONS)
        kind = self._kind(category_id)
        items = [Item(id=f"cat:{kind}:{key}", title=title, type="category") for key, title in self._SECTIONS]
        return items, len(items)

    async def _upstream(self, fn, *args):
        """Cached, throttled call of a blocking client method."""
        key = (fn.__name__, args)
        hit = self._cache.get(key)
        now = time.monotonic()
        if hit and now - hit[0] < _CACHE_TTL:
            return hit[1]
        if self._gate is None:
            self._gate = asyncio.Semaphore(_MAX_PARALLEL)
        async with self._gate:
            value = await asyncio.to_thread(fn, *args)
        self._cache[key] = (time.monotonic(), value)
        if len(self._cache) > 500:
            for old in sorted(self._cache, key=lambda k: self._cache[k][0])[:100]:
                self._cache.pop(old, None)
        return value

    async def _archive_page(self, kind: str, genre, page: int, page_size: int, year=None, service=None):
        """Re-slice the site's fixed 60-per-page archive into pages of `page_size`."""
        client = await self._client()
        page, page_size = max(page, 1), max(page_size, 1)
        start = (page - 1) * page_size
        per_page = 60
        first = start // per_page + 1
        last = (start + page_size - 1) // per_page + 1
        rows, total = [], 0
        for number in range(first, last + 1):
            try:
                chunk, total, last_page = await self._upstream(client.archive, kind, number, genre, year, service)
            except Exception as exc:
                raise UpstreamError(f"StreamingCommunity archive failed: {exc}") from exc
            rows.extend(chunk)
            if number >= last_page:
                break
        offset = start - (first - 1) * per_page
        items = [i for i in (self._map_search_result(r, client.cdn_url) for r in rows[offset:offset + page_size]
                             if isinstance(r, dict)) if i]
        return items, total

    async def _browse_page(self, kind: str, slug: str, page: int, page_size: int):
        client = await self._client()
        try:
            if slug == "upcoming":
                rows = await self._upstream(client.browse, slug)
            else:  # the per-type pages carry their own sliders (e.g. a real Top 10 of movies only)
                rows = (await self._upstream(client.sliders, kind)).get(slug, [])
        except Exception as exc:
            raise UpstreamError(f"StreamingCommunity browse failed: {exc}") from exc
        items = [i for i in (self._map_search_result(r, client.cdn_url) for r in rows
                             if isinstance(r, dict) and r.get("type") == kind) if i]
        start = (max(page, 1) - 1) * page_size
        return items[start:start + page_size], len(items)

    async def _genres(self, kind: str):
        client = await self._client()
        try:
            genres = await self._upstream(client.genres)
        except Exception as exc:
            raise UpstreamError(f"StreamingCommunity genres failed: {exc}") from exc
        wanted = [g for g in genres if g.get("type") in (kind, "all") and g.get("id") and g.get("name")]
        items = [Item(id=f"cat:{kind}:genre:{g['id']}", title=str(g["name"]), type="category")
                 for g in sorted(wanted, key=lambda g: str(g["name"]).lower())]
        return items, len(items)

    async def children_page(self, item_id: str, page: int, page_size: int):
        parts = item_id.split(":")
        if parts[0] != "cat" or len(parts) < 3:
            return await super().children_page(item_id, page, page_size)
        kind, section = parts[1], parts[2]
        if kind not in ("movie", "tv"):
            raise NotFound(item_id)
        if section == "genres":
            return (await self._genres(kind)) if page <= 1 else ([], 0)
        if section == "services":
            items = [Item(id=f"cat:{kind}:service:{key}", title=name, type="category") for key, name in _SERVICES]
            return (items, len(items)) if page <= 1 else ([], len(items))
        if section == "years":
            top = datetime.date.today().year
            items = [Item(id=f"cat:{kind}:year:{y}", title=str(y), type="category") for y in range(top, _FIRST_YEAR - 1, -1)]
            start = (max(page, 1) - 1) * page_size
            return items[start:start + page_size], len(items)
        if section == "service" and len(parts) == 4 and parts[3] in dict(_SERVICES):
            return await self._archive_page(kind, None, page, page_size, service=parts[3])
        if section == "year" and len(parts) == 4 and parts[3].isdigit():
            return await self._archive_page(kind, None, page, page_size, year=int(parts[3]))
        if section == "genre" and len(parts) == 4 and parts[3].isdigit():
            return await self._archive_page(kind, int(parts[3]), page, page_size)
        if section == "all":
            return await self._archive_page(kind, None, page, page_size)
        if section in ("latest", "trending", "top10", "upcoming"):
            return await self._browse_page(kind, section, page, page_size)
        raise NotFound(item_id)

    async def search(self, query: str, page: int, page_size: int):
        client = await self._client()
        try:
            raw = await self._upstream(client.search, query)
        except Exception as exc:
            raise UpstreamError(f"StreamingCommunity search failed: {exc}") from exc
        if not isinstance(raw, dict):
            raise UpstreamError("unexpected StreamingCommunity search response")
        items = []
        for row in raw.values():
            if isinstance(row, dict):
                item = self._map_search_result(row, client.cdn_url)
                if item:
                    items.append(item)
        start = (max(page, 1) - 1) * page_size
        return items[start:start + page_size], len(items)

    async def _load(self, slug: str) -> dict[str, Any]:
        client = await self._client()
        try:
            data = await self._upstream(client.load, slug)
        except Exception as exc:
            if isinstance(exc, (ValueError, KeyError)):
                raise UpstreamError(f"invalid StreamingCommunity details: {exc}") from exc
            raise UpstreamError(f"StreamingCommunity details failed: {exc}") from exc
        if not isinstance(data, dict) or not data:
            raise NotFound(slug)
        return data

    async def children(self, item_id: str) -> list[Item]:
        episode_match = _EPISODE_ID.match(item_id)
        season_match = _SEASON_ID.match(item_id)
        slug = episode_match["slug"] if episode_match else season_match["slug"] if season_match else item_id
        slug = self._content_slug(slug)
        data = await self._load(slug)
        cdn = (await self._client()).cdn_url
        if data.get("type") != "TvSeries":
            raise NotFound(item_id)

        episodes = data.get("episodeList") or []
        if season_match:
            season_no = int(season_match["season"])
            result = []
            for ep in episodes:
                if not isinstance(ep, dict) or int(ep.get("season") or 0) != season_no:
                    continue
                number = int(ep.get("episode") or 0)
                if not number:
                    continue
                result.append(Item(
                    id=f"{season_match['slug']}:s{season_no}e{number}",
                    title=ep.get("name") or f"Episodio {number}",
                    type="episode", description=ep.get("description"),
                    index=number, parent_index=season_no, series_title=data.get("name"),
                    image=_image(ep.get("images"), cdn) or _image(data.get("images"), cdn),
                ))
            if not result:
                raise NotFound(item_id)
            return result

        season_numbers = sorted({int(ep.get("season") or 0) for ep in episodes
                                 if isinstance(ep, dict) and int(ep.get("season") or 0) > 0})
        return [Item(id=f"{item_id}:s{number}", title=f"Stagione {number}", type="season",
                     index=number, series_title=data.get("name"),
                     image=_image(data.get("images"), cdn)) for number in season_numbers]

    async def resolve_stream(self, item_id: str) -> StreamInfo:
        if not self.vixsrc_domain:
            raise UpstreamError("vixsrc_domain non configurato per lo streaming StreamingCommunity")
        match = _EPISODE_ID.match(item_id)
        slug = match["slug"] if match else item_id
        data = await self._load(self._content_slug(slug))
        tmdb_id = data.get("tmdb_id")
        if not tmdb_id:
            raise NotFound(f"TMDB ID non disponibile per {item_id}")

        client = await self._client()
        tv = (int(match["season"]), int(match["episode"])) if match else None
        links, failure = None, None
        for candidate in self._vixsrc_candidates:  # the first one that works is moved to the front
            try:
                links = await asyncio.to_thread(client.get_links, candidate, int(tmdb_id), tv)
                if links and candidate != self._vixsrc_candidates[0]:
                    self._vixsrc_candidates.remove(candidate)
                    self._vixsrc_candidates.insert(0, candidate)
                    self.vixsrc_domain = candidate
                break
            except Exception as exc:
                failure = exc
        if links is None:
            raise UpstreamError(f"StreamingCommunity stream resolution failed: {failure}") from failure

        # get_links returns (iframe page, signed playlist URL); never expose the iframe to Jellyfin.
        stream_url = links[1] if isinstance(links, (tuple, list)) and len(links) > 1 else None
        if not stream_url or not str(stream_url).lower().startswith(("http://", "https://")):
            raise UpstreamError("StreamingCommunity did not return a playable playlist URL")
        stream_url = str(stream_url)
        # VixSrc master playlists look like https://host/playlist/<id>?token=..&expires=.. (no extension).
        ext = stream_url.lower().split("?", 1)[0].rsplit(".", 1)[-1]
        # Without a known length Jellyfin builds a growing "event" playlist: no real seek bar, no resume.
        try:
            info = await asyncio.to_thread(client.playlist_info, stream_url) or {}
        except Exception:
            info = {}
        duration = info.get("duration")
        if duration:
            # The transcoded video ends a little before the declared runtime; without a margin Jellyfin
            # advertises a final segment that is never produced and the player loops on the last chunk.
            duration = max(duration - _DURATION_MARGIN, 1.0)
        declared = {k: info[k] for k in ("video_codec", "video_profile", "video_level", "audio_codec",
                                         "audio_channels", "width", "height", "bitrate") if k in info}
        extra = {"source_url": stream_url}
        slimmed = None
        if self.cfg.stream_simplify and info.get("_master"):
            slimmed = hls.slim(info["_master"], stream_url, self.cfg.stream_audio_languages,
                               self.cfg.stream_subtitle_languages, self.cfg.stream_max_height, hls.subtitle_path)
        if slimmed:
            # Jellyfin gets the small playlist (fast start) and a description whose stream numbers match it.
            declared.update({k: v for k, v in slimmed.variant.items()})
            extra.update({"video_index": slimmed.video_index, "audio_tracks": slimmed.audio,
                          "subtitle_tracks": slimmed.subtitles})
            stream_url, ext = hls.master_path(stream_url), "m3u8"
        return StreamInfo(url=stream_url, quality="auto", duration=duration,
                          container=ext if ext in ("m3u8", "mpd") else "m3u8", **declared, **extra)

    def _check_upstream(self, url: str) -> None:
        """Only the configured streaming hosts may be fetched on behalf of a caller."""
        host = (urlparse(url).hostname or "").lower()
        if urlparse(url).scheme != "https" or (host not in self._vixsrc_candidates and host not in self._learned_hosts):
            raise NotFound("unknown stream host")

    async def hls_master(self, upstream_url: str) -> str:
        self._check_upstream(upstream_url)
        text = await asyncio.to_thread(_fetch_text, upstream_url)
        slimmed = hls.slim(text, upstream_url, self.cfg.stream_audio_languages, self.cfg.stream_subtitle_languages,
                           self.cfg.stream_max_height)
        return slimmed.master if slimmed else text

    # ---- pass-through proxy ----------------------------------------------------------------------------

    def _blob_get(self, url: str):
        hit = self._blobs.get(url)
        if hit and time.monotonic() - hit[2] <= _PROXY_CACHE_SECONDS:
            self._blobs.move_to_end(url)
            return hit
        if hit:
            self._blob_bytes -= len(hit[0])
            del self._blobs[url]
        return None

    def _blob_put(self, url: str, body: bytes, content_type: str) -> None:
        old = self._blobs.pop(url, None)
        if old:
            self._blob_bytes -= len(old[0])
        self._blobs[url] = (body, content_type, time.monotonic())
        self._blob_bytes += len(body)
        while self._blob_bytes > _PROXY_CACHE_BYTES and len(self._blobs) > 1:
            _, (dropped, _, _) = self._blobs.popitem(last=False)
            self._blob_bytes -= len(dropped)

    async def _download(self, url: str):
        try:
            body, content_type = await asyncio.to_thread(_fetch_bytes, url)
            self._blob_put(url, body, content_type)
            return body, content_type, time.monotonic()
        finally:
            self._inflight.pop(url, None)

    async def _resource(self, url: str):
        hit = self._blob_get(url)
        if hit:
            return hit
        task = self._inflight.get(url)
        if task is None:
            task = self._inflight[url] = asyncio.create_task(self._download(url))
        return await asyncio.shield(task)

    def _read_ahead(self, url: str) -> None:
        for following in self._next.get(url, [])[:self.cfg.stream_prefetch]:
            if self._blob_get(following) or following in self._inflight:
                continue
            task = self._inflight[following] = asyncio.create_task(self._download(following))
            task.add_done_callback(lambda t: t.cancelled() or t.exception())

    def _remember_order(self, segments: list) -> None:
        if len(self._next) > _PROXY_MAX_ORDER:
            self._next.clear()
        for position, segment in enumerate(segments):
            self._next[segment] = segments[position + 1:position + 1 + self.cfg.stream_prefetch]

    async def hls_proxy(self, url: str, master: bool = False):
        self._check_upstream(url)
        body, content_type, _ = await self._resource(url)
        if not hls.is_playlist(body):
            self._read_ahead(url)
            return body, content_type
        text = body.decode("utf-8", "replace")
        if master and "#EXT-X-STREAM-INF" in text:
            slimmed = hls.slim(text, url, self.cfg.stream_audio_languages, self.cfg.stream_subtitle_languages,
                               self.cfg.stream_max_height, all_variants=True)
            text = slimmed.master if slimmed else text
        rewritten, segments, hosts = hls.rewrite(text, url)
        if len(self._learned_hosts) < _PROXY_MAX_HOSTS:
            self._learned_hosts |= {h for h in hosts if h}
        self._remember_order(segments)
        return rewritten.encode("utf-8"), "application/vnd.apple.mpegurl"

    async def hls_subtitle(self, playlist_url: str) -> str:
        self._check_upstream(playlist_url)
        playlist = await asyncio.to_thread(_fetch_text, playlist_url)
        segments = [urljoin(playlist_url, l.strip()) for l in playlist.splitlines() if l.strip() and not l.startswith("#")]
        parts = []
        for seg in segments[:50]:
            if not seg.lower().startswith("https://"):
                continue
            body = await asyncio.to_thread(_fetch_text, seg)
            parts.append(body if not parts else re.sub(r"^\ufeff?WEBVTT[^\n]*\n+", "", body))
        return "\n".join(parts) if parts else "WEBVTT\n"
