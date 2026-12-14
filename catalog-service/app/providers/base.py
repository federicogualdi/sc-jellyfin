from abc import ABC, abstractmethod

from ..models import Category, Item, StreamInfo


class Provider(ABC):
    """A catalog source. Implement this for each backend you are entitled to use.

    Ids are opaque strings. Return type 'series'/'season' for folders and
    'movie'/'episode' for playable items. resolve_stream() is called at play time
    only, so short-lived URLs/tokens stay valid.
    """

    @abstractmethod
    async def categories(self) -> list[Category]: ...

    @abstractmethod
    async def category_items(self, category_id: str, page: int, page_size: int) -> tuple[list[Item], int]: ...

    @abstractmethod
    async def search(self, query: str, page: int, page_size: int) -> tuple[list[Item], int]: ...

    @abstractmethod
    async def children(self, item_id: str) -> list[Item]: ...

    async def children_page(self, item_id: str, page: int, page_size: int) -> tuple[list[Item], int]:
        """Paged variant of children(); providers with big folders override it. Returns (items, total)."""
        items = await self.children(item_id)
        return items, len(items)

    @abstractmethod
    async def resolve_stream(self, item_id: str) -> StreamInfo: ...

    async def health(self) -> bool:
        """Deep health check (only used by /health?deep=1)."""
        return True

    async def hls_master(self, upstream_url: str) -> str:
        """Slimmed HLS master for a stream URL previously returned by resolve_stream()."""
        from ..errors import NotFound
        raise NotFound("hls not supported by this provider")

    async def hls_proxy(self, url: str, master: bool = False):
        """(body, content type) of any address inside a stream, playlists rewritten to come back here."""
        from ..errors import NotFound
        raise NotFound("hls not supported by this provider")

    async def hls_subtitle(self, playlist_url: str) -> str:
        """A subtitle track as a single WebVTT document."""
        from ..errors import NotFound
        raise NotFound("hls not supported by this provider")
