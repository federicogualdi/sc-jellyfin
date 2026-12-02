"""Run from tools/catalog-service:  pip install pytest pytest-asyncio && pytest"""
import asyncio

import httpx
import pytest

from app.config import Settings
from app.errors import NotFound, UpstreamError, UpstreamTimeout
from app.providers.generic import GenericProvider

BASE = "https://up.example"


class FakeDomains:
    def __init__(self):
        self.invalidated = 0

    async def get(self):
        return BASE

    def invalidate(self):
        self.invalidated += 1


def make(handler, retries=0):
    cfg = Settings(retries=retries)
    return GenericProvider(cfg, FakeDomains(), transport=httpx.MockTransport(handler))


def run(coro):
    return asyncio.run(coro)


def test_search_skips_malformed_items_and_absolutizes_images():
    def h(req):
        return httpx.Response(200, json={"results": [
            {"id": 1, "name": "Good", "type": "tv", "poster": "/p.jpg", "release_date": "2021-05-01"},
            {"name": "no id"},
            "garbage",
            {"slug": "a/b", "title": "Slash", "poster": {"url": "https://cdn/x.jpg"}},
        ], "total": 4})
    items, total = run(make(h).search("x", 1, 50))
    assert [i.id for i in items] == ["1", "a_b"]
    assert items[0].type == "series" and items[0].year == 2021 and items[0].image == f"{BASE}/p.jpg"
    assert items[1].image == "https://cdn/x.jpg" and total == 4


def test_invalid_json_and_http_errors_become_catalog_errors():
    with pytest.raises(UpstreamError):
        run(make(lambda r: httpx.Response(200, text="<html>")).search("x", 1, 50))
    with pytest.raises(UpstreamError):
        run(make(lambda r: httpx.Response(403)).search("x", 1, 50))
    with pytest.raises(NotFound):
        run(make(lambda r: httpx.Response(404)).children("9"))


def test_timeout_retries_then_raises_and_invalidates_domain():
    calls = []

    def h(req):
        calls.append(1)
        raise httpx.ReadTimeout("slow")
    p = make(h, retries=2)
    with pytest.raises(UpstreamTimeout):
        run(p.search("x", 1, 50))
    assert len(calls) == 3 and p.domains.invalidated == 3


def test_series_seasons_episodes_and_stream_params():
    detail = {"id": "7", "image": "/s.jpg", "seasons": [
        {"number": 1, "episodes": [{"number": 1, "title": "Pilot"}, {"title": "No number"}, "junk"]},
        {"season_number": "2", "episodes": []}]}
    seen = {}

    def h(req):
        if req.url.path.endswith("/stream"):
            seen.update(dict(req.url.params))
            return httpx.Response(200, json={"url": "/hls/master.m3u8", "quality": "1080p"})
        return httpx.Response(200, json=detail)
    p = make(h)
    seasons = run(p.children("7"))
    assert [s.id for s in seasons] == ["7:s1", "7:s2"]
    eps = run(p.children("7:s1"))
    assert [e.id for e in eps] == ["7:s1e1", "7:s1e2"] and eps[0].title == "S01E01 - Pilot"
    s = run(p.resolve_stream("7:s1e2"))
    assert seen == {"season": "1", "episode": "2"}
    assert s.url == f"{BASE}/hls/master.m3u8" and s.container == "m3u8" and s.quality == "1080p"


def test_page_url_is_rejected_as_stream():
    h = lambda r: httpx.Response(200, json={"iframe": "x", "url": "https://up.example/watch/42"})
    with pytest.raises(UpstreamError, match="page URL"):
        run(make(h).resolve_stream("42"))
    with pytest.raises(NotFound):
        run(make(lambda r: httpx.Response(200, json={})).resolve_stream("42"))
