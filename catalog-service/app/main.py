import hmac
import logging

import httpx
from fastapi import Depends, FastAPI, Header, Query, Request
from fastapi.responses import JSONResponse

from .config import Settings
from .domain import DomainManager
from .errors import CatalogError, NotFound, Unauthorized, UpstreamTimeout, UpstreamError
from .models import CategoryList, ItemList, StreamInfo
from .providers import build_provider

cfg = Settings.load()
logging.basicConfig(level=cfg.log_level.upper(), format="%(asctime)s %(levelname)s %(name)s: %(message)s")
domains = DomainManager(cfg)
provider = build_provider(cfg, domains)
app = FastAPI(title="Catalog service", version="1.0.0")


@app.on_event("startup")
async def _start_domain_watcher():
    import asyncio
    app.state.domain_watcher = asyncio.create_task(domains.watch())


def require_key(x_api_key: str = Header(default="")):
    if cfg.api_key and not hmac.compare_digest(x_api_key, cfg.api_key):
        raise Unauthorized("missing or invalid X-Api-Key")


auth = [Depends(require_key)]


@app.exception_handler(CatalogError)
async def _catalog_err(_: Request, e: CatalogError):
    return JSONResponse({"error": str(e), "code": e.code}, status_code=e.status)


@app.exception_handler(httpx.TimeoutException)
async def _timeout(_: Request, e: Exception):
    err = UpstreamTimeout("upstream timed out")
    return JSONResponse({"error": str(err), "code": err.code}, status_code=err.status)


@app.exception_handler(httpx.HTTPError)
async def _http(_: Request, e: Exception):
    err = UpstreamError(f"upstream error: {type(e).__name__}")
    return JSONResponse({"error": str(err), "code": err.code}, status_code=err.status)


@app.get("/api/v1/img/{filename}")
async def image(filename: str):
    """Public poster redirect (Jellyfin downloads images without the API key)."""
    import re
    from fastapi.responses import RedirectResponse
    if not re.fullmatch(r"[A-Za-z0-9._-]{1,120}", filename):
        raise NotFound("image")
    base = await domains.get()
    host = base.split("://", 1)[-1].split("/")[0]
    return RedirectResponse(f"https://cdn.{host}/images/{filename}", status_code=302)


@app.get("/health")
async def health(deep: bool = False):
    """Fast by default (no upstream calls) so the plugin's probe never blocks."""
    if deep and not await provider.health():
        return JSONResponse({"ok": False, "provider": cfg.provider}, status_code=503)
    return {"ok": True, "provider": cfg.provider}


@app.get("/api/v1/categories", response_model=CategoryList, dependencies=auth)
async def categories():
    return CategoryList(items=await provider.categories())


@app.get("/api/v1/categories/{category_id}/items", response_model=ItemList, dependencies=auth)
async def category_items(category_id: str, page: int = Query(1, ge=1)):
    items, total = await provider.category_items(category_id, page, cfg.page_size)
    return ItemList(items=items, total=total)


@app.get("/api/v1/search", response_model=ItemList, dependencies=auth)
async def search(q: str = Query(min_length=1), page: int = Query(1, ge=1)):
    items, total = await provider.search(q, page, cfg.page_size)
    return ItemList(items=items, total=total)


@app.get("/api/v1/items/{item_id}/children", response_model=ItemList, dependencies=auth)
async def children(item_id: str, page: int = Query(1, ge=1)):
    items, total = await provider.children_page(item_id, page, cfg.page_size)
    return ItemList(items=items, total=total)


@app.get("/api/v1/items/{item_id}/stream", response_model=StreamInfo, dependencies=auth)
async def stream(item_id: str):
    return await provider.resolve_stream(item_id)


@app.get("/api/v1/hls/master.m3u8")
async def hls_master(u: str):
    """Slimmed HLS master read by ffmpeg (public: ffmpeg does not send the API key; only known stream hosts)."""
    from fastapi.responses import Response
    return Response(await provider.hls_master(u), media_type="application/vnd.apple.mpegurl")


@app.get("/api/v1/hls/proxy")
async def hls_proxy(u: str, master: bool = False):
    """Pass-through for a stream: playlists come back rewritten to this endpoint, everything else untouched."""
    from fastapi.responses import Response
    body, content_type = await provider.hls_proxy(u, master)
    return Response(body, media_type=content_type)


@app.get("/api/v1/hls/subtitle.vtt")
async def hls_subtitle(u: str):
    from fastapi.responses import Response
    return Response(await provider.hls_subtitle(u), media_type="text/vtt; charset=utf-8")


@app.get("/domain", dependencies=auth)
async def get_domain():
    return {"active": domains.active, "candidates": domains.candidates()}


@app.post("/admin/domain", dependencies=auth)
async def set_domain(body: dict):
    return {"active": await domains.set(str(body.get("domain", "")))}
