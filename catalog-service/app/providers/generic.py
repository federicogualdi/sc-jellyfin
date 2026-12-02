"""Generic JSON-over-HTTP provider.

Talks to an upstream REST API whose base URL comes from DomainManager (so the domain can change at
runtime) and normalises whatever it returns into the neutral models the plugin maps
(Item / StreamInfo). Only use it against APIs whose content you are entitled to access.

Design rules:
  * one malformed item never fails a whole list: it is logged and skipped;
  * every upstream failure is converted to a CatalogError (404/502/504), never a bare exception;
  * ids stay opaque and slash-free: series "123", season "123:s1", episode "123:s1e2";
  * resolve_stream() only ever returns a media URL (playlist/file), never an HTML page.
"""
import asyncio
import logging
import re
from typing import Any, Optional
from urllib.parse import quote, urljoin, urlparse

import httpx

from ..config import Settings
from ..domain import DomainManager
from ..errors import NotFound, UpstreamError, UpstreamTimeout
from ..models import Category, Item, ItemType, StreamInfo
from .base import Provider

log = logging.getLogger("provider.generic")

# Upstream endpoints, relative to the active domain. Adjust to the real API. {id} is URL-escaped.
PATHS = {
    "categories": "/api/categories",
    "category_items": "/api/categories/{id}/items",
    "search": "/api/search",
    "details": "/api/titles/{id}",
    "stream": "/api/titles/{id}/stream",
}

_SERIES = {"tv", "serie", "series", "show"}
_EPISODE_ID = re.compile(r"^(?P<base>.+):s(?P<s>\d+)(?:e(?P<e>\d+))?$")
_MEDIA_PATH = re.compile(r"\.(m3u8|mpd|mp4|mkv|webm|mov|ts)$", re.IGNORECASE)
# Keys tried in order; the first value that is a *media* URL wins.
_STREAM_KEYS = ("m3u8", "playlist", "stream_url", "stream", "file", "src", "url")


def _first(d: dict[str, Any], *keys: str) -> Any:
    for k in keys:
        v = d.get(k)
        if v not in (None, "", [], {}):
            return v
    return None


def _as_str(v: Any) -> Optional[str]:
    if isinstance(v, dict):
        v = _first(v, "url", "src", "href")
    return str(v) if v not in (None, "") else None


def _year(v: Any) -> Optional[int]:
    m = re.match(r"\s*(\d{4})", str(v)) if v else None
    y = int(m.group(1)) if m else None
    return y if y and 0 < y < 3000 else None


def _abs(base: str, url: Optional[str]) -> Optional[str]:
    """The plugin resolves relative URLs against the *service*, so images must leave here absolute."""
    return urljoin(base + "/", url) if url else None


def _is_media_url(url: str) -> bool:
    p = urlparse(url)
    return p.scheme in ("http", "https") and bool(_MEDIA_PATH.search(p.path))


def _paginate(items: list[Item], page: int, size: int) -> list[Item]:
    # Upstream may ignore ?page: slice only when it clearly returned more than one page.
    if len(items) <= size:
        return items
    start = max(page - 1, 0) * size
    return items[start:start + size]


class GenericProvider(Provider):
    def __init__(self, cfg: Settings, domains: DomainManager, transport: httpx.AsyncBaseTransport | None = None):
        self.cfg = cfg
        self.domains = domains
        self._client = httpx.AsyncClient(
            timeout=httpx.Timeout(cfg.read_timeout, connect=cfg.connect_timeout),
            follow_redirects=True,
            headers={"Accept": "application/json"},
            transport=transport,
        )

    # --- transport -----------------------------------------------------
    async def _get(self, path_key: str, *, id: str = "", params: dict[str, Any] | None = None) -> tuple[Any, str]:
        """GET an upstream endpoint -> (parsed JSON, base URL used). Raises CatalogError only."""
        path = PATHS[path_key].format(id=quote(id, safe=""))
        last: Exception | None = None
        for attempt in range(self.cfg.retries + 1):
            base = await self.domains.get()  # raises UpstreamError if no domain is reachable
            try:
                r = await self._client.get(base + path, params=params)
            except httpx.TimeoutException as e:
                last = UpstreamTimeout(f"upstream timed out ({path_key})")
                log.warning("%s timeout (attempt %d): %s", path_key, attempt + 1, e)
                self.domains.invalidate()
                continue
            except httpx.TransportError as e:
                last = UpstreamError(f"upstream unreachable ({type(e).__name__})")
                log.warning("%s transport error (attempt %d): %s", path_key, attempt + 1, e)
                self.domains.invalidate()  # next attempt may fail over to another domain
                continue

            if r.status_code == 404:
                raise NotFound(f"{path_key} {id}".strip())
            if r.status_code >= 500:
                last = UpstreamError(f"upstream HTTP {r.status_code} ({path_key})")
                log.warning("%s HTTP %d (attempt %d)", path_key, r.status_code, attempt + 1)
                continue
            if r.status_code >= 400:  # 401/403/429...: retrying will not help
                raise UpstreamError(f"upstream HTTP {r.status_code} ({path_key})")
            try:
                return r.json(), base
            except ValueError:
                raise UpstreamError(f"upstream returned invalid JSON ({path_key})")
        raise last or UpstreamError(f"upstream failed ({path_key})")

    # --- mapping -------------------------------------------------------
    @staticmethod
    def _rows(data: Any) -> list[dict[str, Any]]:
        if isinstance(data, dict):
            data = _first(data, "items", "results", "data", "titles") or []
        return [r for r in data if isinstance(r, dict)] if isinstance(data, list) else []

    @staticmethod
    def _total(data: Any, fallback: int) -> int:
        t = data.get("total") if isinstance(data, dict) else None
        return t if isinstance(t, int) and t >= 0 else fallback

    def _map_item(self, raw: dict[str, Any], base: str) -> Optional[Item]:
        item_id = _as_str(_first(raw, "id", "slug"))
        if not item_id:
            return None
        kind = str(_first(raw, "type", "media_type") or "").lower()
        typ: ItemType = "series" if kind in _SERIES else "movie"
        title = _as_str(_first(raw, "title", "name")) or item_id
        return Item(
            id=item_id.replace("/", "_"),  # ids go into URL paths on the plugin side
            title=title,
            type=typ,
            description=_as_str(_first(raw, "description", "overview", "plot")),
            image=_abs(base, _as_str(_first(raw, "image", "poster", "cover", "thumbnail"))),
            year=_year(_first(raw, "year", "release_year", "release_date")),
        )

    def _map_items(self, rows: list[dict[str, Any]], base: str) -> list[Item]:
        out: list[Item] = []
        for raw in rows:
            try:
                item = self._map_item(raw, base)
            except Exception as e:  # one bad row must not sink the list
                log.warning("skipping malformed item %r: %s", raw.get("id"), e)
                continue
            if item:
                out.append(item)
        return out

    # --- Provider API --------------------------------------------------
    async def categories(self) -> list[Category]:
        data, base = await self._get("categories")
        out = []
        for r in self._rows(data):
            cid = _as_str(_first(r, "id", "slug"))
            if cid:
                out.append(Category(id=cid, title=_as_str(_first(r, "title", "name")) or cid,
                                    image=_abs(base, _as_str(_first(r, "image", "poster")))))
        return out

    async def category_items(self, category_id, page, page_size):
        data, base = await self._get("category_items", id=category_id, params={"page": page, "limit": page_size})
        items = self._map_items(self._rows(data), base)
        return _paginate(items, page, page_size), self._total(data, len(items))

    async def search(self, query, page, page_size):
        data, base = await self._get("search", params={"q": query, "page": page, "limit": page_size})
        items = self._map_items(self._rows(data), base)
        return _paginate(items, page, page_size), self._total(data, len(items))

    async def children(self, item_id):
        m = _EPISODE_ID.match(item_id)
        series_id, season_no = (m["base"], int(m["s"])) if m and m["e"] is None else (item_id, None)
        data, base = await self._get("details", id=series_id)
        if not isinstance(data, dict):
            raise UpstreamError("unexpected details payload")
        seasons = [s for s in (data.get("seasons") or []) if isinstance(s, dict)]
        if not seasons:
            raise NotFound(item_id)  # a movie (or empty series) has no children
        fallback_img = _abs(base, _as_str(_first(data, "image", "poster", "cover")))

        def num(d: dict[str, Any], *keys: str, default: int) -> int:
            try:
                return int(_first(d, *keys) or default)
            except (TypeError, ValueError):
                return default

        if season_no is None:
            return [Item(id=f"{series_id}:s{n}", type="season", image=fallback_img,
                         title=_as_str(_first(s, "title", "name")) or f"Season {n}")
                    for i, s in enumerate(seasons, 1) if (n := num(s, "number", "season_number", default=i))]

        for i, s in enumerate(seasons, 1):
            if num(s, "number", "season_number", default=i) != season_no:
                continue
            out = []
            for j, ep in enumerate((e for e in s.get("episodes") or [] if isinstance(e, dict)), 1):
                n = num(ep, "number", "episode_number", default=j)
                name = _as_str(_first(ep, "title", "name")) or f"Episode {n}"
                out.append(Item(id=f"{series_id}:s{season_no}e{n}", type="episode",
                                title=f"S{season_no:02d}E{n:02d} - {name}",  # plugin has no index fields
                                description=_as_str(_first(ep, "description", "overview", "plot")),
                                image=_abs(base, _as_str(_first(ep, "image", "still"))) or fallback_img))
            return out
        raise NotFound(item_id)

    async def resolve_stream(self, item_id):
        params: dict[str, Any] = {}
        m = _EPISODE_ID.match(item_id)
        media_id = item_id
        if m and m["e"] is not None:
            media_id, params = m["base"], {"season": int(m["s"]), "episode": int(m["e"])}
        data, base = await self._get("stream", id=media_id, params=params)

        candidates: list[tuple[str, str]] = []  # (url, quality)
        for row in ([data] if isinstance(data, dict) else []) + (self._rows(data) if isinstance(data, (list, dict)) else []):
            for key in _STREAM_KEYS:
                url = _as_str(row.get(key))
                if url:
                    candidates.append((urljoin(base + "/", url), str(row.get("quality") or "auto")))
        for url, quality in candidates:
            if _is_media_url(url):
                ext = urlparse(url).path.rsplit(".", 1)[-1].lower()
                return StreamInfo(url=url, quality=quality, container=ext)
        if candidates:  # upstream gave only a player/page URL: Jellyfin cannot play that
            log.error("stream for %s is not a media URL: %s", item_id, candidates[0][0])
            raise UpstreamError("upstream returned a page URL, not a playable stream")
        raise NotFound(item_id)

    async def health(self) -> bool:
        try:
            await self.categories()
            return True
        except Exception as e:
            log.warning("deep health failed: %s", e)
            return False

    async def aclose(self) -> None:
        await self._client.aclose()
