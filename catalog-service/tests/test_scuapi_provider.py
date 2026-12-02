import asyncio

from app.config import Settings
from app.providers import scuapi


class FakeDomains:
    async def get(self):
        return "https://streaming.example"


class FakeAPI:
    def __init__(self, domain):
        assert domain == "streaming.example"

    cdn_url = "https://cdn.streaming.example"
    calls: list = []

    def archive(self, content_type, page=1, genre=None, year=None, service=None):
        self.calls.append((content_type, page, genre, year, service))
        # 130 fake titles (40 when a genre is selected), 60 per page
        total, per = (40 if (genre or year or service) else 130), 60
        start = (page - 1) * per
        rows = [{"id": n, "slug": f"t{n}", "name": f"Title {n}", "type": content_type,
                 "last_air_date": "1999-03-30",
                 "images": [{"type": "logo", "filename": "l.webp"}, {"type": "poster", "filename": f"p{n}.webp"}]}
                for n in range(start + 1, min(start + per, total) + 1)]
        return rows, total, 3

    def browse(self, slug):
        return [{"id": 1, "slug": "a-movie", "name": "A Movie", "type": "movie"},
                {"id": 2, "slug": "a-show", "name": "A Show", "type": "tv"},
                {"id": 3, "slug": "b-movie", "name": "B Movie", "type": "movie"}]

    def sliders(self, content_type):
        if content_type == "movie":
            return {"top10": [{"id": 1, "slug": "a-movie", "name": "A Movie", "type": "movie"},
                              {"id": 3, "slug": "b-movie", "name": "B Movie", "type": "movie"}]}
        return {"top10": [{"id": 2, "slug": "a-show", "name": "A Show", "type": "tv"}]}

    def genres(self):
        return [{"id": 4, "name": "Azione", "type": "movie"}, {"id": 13, "name": "Action & Adventure", "type": "tv"},
                {"id": 12, "name": "Commedia", "type": "all"}]

    def playlist_info(self, url):
        return {"duration": 6410.5, "video_codec": "h264", "audio_codec": "aac", "width": 1280, "height": 720,
                "bitrate": 1800000}

    def search(self, query):
        assert query == "matrix"
        return {"Matrix": {"id": 10, "slug": "the-matrix", "name": "The Matrix",
                            "type": "movie", "release_date": "1999-03-31"}}

    def load(self, slug):
        assert slug == "10-the-matrix"
        return {
            "id": 10, "type": "TvSeries", "name": "Example Show", "tmdb_id": 123,
            "images": {"poster": "https://img.example/poster.jpg"},
            "episodeList": [
                {"season": 1, "episode": 1, "name": "Pilot", "description": "Start"},
                {"season": 1, "episode": 2, "name": "Second"},
                {"season": 2, "episode": 1, "name": "Return"},
            ],
        }

    def get_links(self, vixsrc, tmdb_id, tv=None):
        assert vixsrc == "vixsrc.example" and tmdb_id == 123
        return "https://vixsrc.example/player", "https://cdn.example/master.m3u8?token=x"


def run(coro):
    return asyncio.run(coro)


def test_search_maps_streamingcommunity_results(monkeypatch):
    monkeypatch.setattr(scuapi, "API", FakeAPI)
    provider = scuapi.ScuapiProvider(Settings(), FakeDomains())
    items, total = run(provider.search("matrix", 1, 50))
    assert total == 1
    assert items[0].id == "sc-10-the-matrix"
    assert items[0].title == "The Matrix" and items[0].year == 1999


def test_series_children_are_seasons_then_episodes(monkeypatch):
    monkeypatch.setattr(scuapi, "API", FakeAPI)
    provider = scuapi.ScuapiProvider(Settings(), FakeDomains())
    seasons = run(provider.children("sc-10-the-matrix"))
    assert [item.id for item in seasons] == ["sc-10-the-matrix:s1", "sc-10-the-matrix:s2"]
    episodes = run(provider.children(seasons[0].id))
    assert [item.id for item in episodes] == ["sc-10-the-matrix:s1e1", "sc-10-the-matrix:s1e2"]
    assert episodes[0].title == "Pilot" and episodes[0].index == 1 and episodes[0].parent_index == 1
    assert episodes[0].series_title == "Example Show"


def test_stream_uses_playlist_not_iframe(monkeypatch):
    monkeypatch.setattr(scuapi, "API", FakeAPI)
    provider = scuapi.ScuapiProvider(Settings(vixsrc_domain="vixsrc.example"), FakeDomains())
    stream = run(provider.resolve_stream("sc-10-the-matrix:s1e2"))
    assert stream.url == "https://cdn.example/master.m3u8?token=x"
    assert stream.container == "m3u8"


def test_stream_accepts_vixsrc_playlist_without_extension(monkeypatch):
    class VixAPI(FakeAPI):
        def get_links(self, vixsrc, tmdb_id, tv=None):
            return "iframe", "https://vixsrc.example/playlist/42?expires=1&token=t&h=1"

    monkeypatch.setattr(scuapi, "API", VixAPI)
    provider = scuapi.ScuapiProvider(Settings(vixsrc_domain="vixsrc.example"), FakeDomains())
    stream = run(provider.resolve_stream("sc-10-the-matrix:s1e2"))
    assert stream.url.startswith("https://vixsrc.example/playlist/42?")
    assert stream.container == "m3u8"


def _provider(monkeypatch):
    monkeypatch.setattr(scuapi, "API", FakeAPI)
    FakeAPI.calls = []
    return scuapi.ScuapiProvider(Settings(), FakeDomains())


def test_root_categories_expose_sections(monkeypatch):
    provider = _provider(monkeypatch)
    items, total = run(provider.category_items("films", 1, 50))
    assert [i.id for i in items] == ["cat:movie:top10", "cat:movie:trending", "cat:movie:latest",
                                     "cat:movie:upcoming", "cat:movie:genres", "cat:movie:services",
                                     "cat:movie:years", "cat:movie:all"]
    assert all(i.type == "category" for i in items) and total == 8
    assert run(provider.category_items("series", 1, 50))[0][0].id == "cat:tv:top10"
    assert run(provider.category_items("films", 2, 50)) == ([], 8)


def test_genres_are_filtered_by_kind(monkeypatch):
    provider = _provider(monkeypatch)
    movie, _ = run(provider.children_page("cat:movie:genres", 1, 50))
    assert [g.title for g in movie] == ["Azione", "Commedia"]
    tv, _ = run(provider.children_page("cat:tv:genres", 1, 50))
    assert [g.title for g in tv] == ["Action & Adventure", "Commedia"]
    assert tv[0].id == "cat:tv:genre:13" and tv[0].type == "category"


def test_all_titles_paginate_across_archive_pages(monkeypatch):
    provider = _provider(monkeypatch)
    items, total = run(provider.children_page("cat:movie:all", 2, 50))  # rows 51..100 span archive pages 1-2
    assert total == 130 and len(items) == 50
    assert items[0].title == "Title 51" and items[-1].title == "Title 100"
    assert items[0].image == "/api/v1/img/p51.webp"
    assert items[0].year == 1999 and items[0].type == "movie"
    series, _ = run(provider.children_page("cat:tv:all", 1, 5))
    assert series[0].type == "series" and series[0].year is None
    last, _ = run(provider.children_page("cat:movie:all", 3, 50))
    assert len(last) == 30


def test_genre_listing_uses_genre_total(monkeypatch):
    provider = _provider(monkeypatch)
    items, total = run(provider.children_page("cat:movie:genre:4", 1, 50))
    assert total == 40 and len(items) == 40


def test_browse_sections_keep_only_requested_kind(monkeypatch):
    provider = _provider(monkeypatch)
    movies, total = run(provider.children_page("cat:movie:top10", 1, 50))
    assert [m.title for m in movies] == ["A Movie", "B Movie"] and total == 2
    shows, _ = run(provider.children_page("cat:tv:top10", 1, 50))
    assert [m.title for m in shows] == ["A Show"]
    page2, _ = run(provider.children_page("cat:movie:top10", 2, 1))
    assert [m.title for m in page2] == ["B Movie"]
    upcoming, _ = run(provider.children_page("cat:movie:upcoming", 1, 50))
    assert [m.title for m in upcoming] == ["A Movie", "B Movie"]


def test_platform_and_year_sections(monkeypatch):
    provider = _provider(monkeypatch)
    platforms, _ = run(provider.children_page("cat:movie:services", 1, 50))
    assert [p.id for p in platforms][:2] == ["cat:movie:service:netflix", "cat:movie:service:prime"]
    years, total = run(provider.children_page("cat:tv:years", 1, 10))
    assert len(years) == 10 and years[0].id.startswith("cat:tv:year:") and total > 50
    items, total = run(provider.children_page("cat:movie:service:netflix", 1, 50))
    assert total == 40 and len(items) == 40
    items, _ = run(provider.children_page("cat:movie:year:2020", 1, 5))
    assert len(items) == 5
    import pytest
    with pytest.raises(Exception):
        run(provider.children_page("cat:movie:service:nope", 1, 50))


def test_listings_are_cached(monkeypatch):
    provider = _provider(monkeypatch)
    run(provider.children_page("cat:movie:all", 1, 50))
    run(provider.children_page("cat:movie:all", 1, 50))
    assert len(FakeAPI.calls) == 1


def test_unknown_section_is_not_found(monkeypatch):
    provider = _provider(monkeypatch)
    import pytest
    from app.errors import NotFound
    with pytest.raises(NotFound):
        run(provider.children_page("cat:movie:nope", 1, 50))


def test_stream_reports_duration(monkeypatch):
    monkeypatch.setattr(scuapi, "API", FakeAPI)
    provider = scuapi.ScuapiProvider(Settings(vixsrc_domain="vixsrc.example"), FakeDomains())
    assert run(provider.resolve_stream("sc-10-the-matrix:s1e2")).duration == 6405.5
