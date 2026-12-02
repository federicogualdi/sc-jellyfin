"""Demo provider: static, open-licensed Blender Foundation films (CC-BY).
Shows all four item types: movie, series > season > episode."""
from ..errors import NotFound
from ..models import Category, Item, StreamInfo
from .base import Provider

_BBB = "https://archive.org/download/BigBuckBunny_124/Content/big_buck_bunny_720p_surround.mp4"
_SINTEL = "https://download.blender.org/durian/trailer/sintel_trailer-480p.mp4"
_TOS = "https://download.blender.org/demo/movies/ToS/tears_of_steel_720p.mov"
_POSTER_BBB = "https://upload.wikimedia.org/wikipedia/commons/thumb/c/c5/Big_buck_bunny_poster_big.jpg/500px-Big_buck_bunny_poster_big.jpg"
_POSTER_SINTEL = "https://upload.wikimedia.org/wikipedia/commons/thumb/8/8f/Sintel_poster.jpg/500px-Sintel_poster.jpg"
_CC = "CC-BY Blender Foundation"

MOVIES = {
    "movie:bbb": Item(id="movie:bbb", title="Big Buck Bunny", type="movie", description=_CC, year=2008, image=_POSTER_BBB),
    "movie:sintel": Item(id="movie:sintel", title="Sintel (trailer)", type="movie", description=_CC, year=2010, image=_POSTER_SINTEL),
}
SERIES = Item(id="series:blender", title="Blender Open Movies", type="series", description="Open movies as a demo series.", year=2008, image=_POSTER_BBB)
EPISODES = {  # (season, episode) -> (title, stream url)
    (1, 1): ("Big Buck Bunny", _BBB),
    (1, 2): ("Sintel (trailer)", _SINTEL),
    (2, 1): ("Tears of Steel", _TOS),
}
STREAMS = {"movie:bbb": _BBB, "movie:sintel": _SINTEL}


def _page(items, page, size):
    start = max(page - 1, 0) * size
    return items[start:start + size], len(items)


class DemoProvider(Provider):
    async def categories(self):
        return [Category(id="films", title="Films", image=_POSTER_BBB),
                Category(id="series", title="Series", image=_POSTER_BBB)]

    async def category_items(self, category_id, page, page_size):
        if category_id == "films":
            return _page(list(MOVIES.values()), page, page_size)
        if category_id == "series":
            return _page([SERIES], page, page_size)
        raise NotFound(f"category {category_id}")

    async def search(self, query, page, page_size):
        q = query.lower()
        pool = [*MOVIES.values(), SERIES]
        return _page([i for i in pool if q in i.title.lower()], page, page_size)

    async def children(self, item_id):
        if item_id == SERIES.id:
            seasons = sorted({s for s, _ in EPISODES})
            return [Item(id=f"season:blender:{s}", title=f"Season {s}", type="season", image=SERIES.image) for s in seasons]
        if item_id.startswith("season:blender:"):
            s = int(item_id.rsplit(":", 1)[1])
            eps = [(e, t) for (ss, e), (t, _) in EPISODES.items() if ss == s]
            if not eps:
                raise NotFound(item_id)
            return [Item(id=f"episode:blender:{s}:{e}", title=f"S{s:02d}E{e:02d} - {t}", type="episode", description=_CC)
                    for e, t in sorted(eps)]
        raise NotFound(item_id)

    async def resolve_stream(self, item_id):
        url = STREAMS.get(item_id)
        if url is None and item_id.startswith("episode:blender:"):
            _, _, s, e = item_id.split(":")
            ep = EPISODES.get((int(s), int(e)))
            url = ep[1] if ep else None
        if url is None:
            raise NotFound(item_id)
        return StreamInfo(url=url, quality="SD", container=url.rsplit(".", 1)[-1].lower())
