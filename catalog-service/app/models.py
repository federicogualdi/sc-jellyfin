from typing import Literal, Optional
from pydantic import BaseModel

ItemType = Literal["movie", "series", "season", "episode", "category"]


class Category(BaseModel):
    id: str
    title: str
    image: Optional[str] = None


class CategoryList(BaseModel):
    items: list[Category]


class Item(BaseModel):
    id: str
    title: str
    type: ItemType
    description: Optional[str] = None
    image: Optional[str] = None
    year: Optional[int] = None
    index: Optional[int] = None  # episode number (episodes) or season number (seasons)
    parent_index: Optional[int] = None  # season number (episodes)
    series_title: Optional[str] = None  # lets Jellyfin chain episodes ("next up", autoplay next)


class ItemList(BaseModel):
    items: list[Item]
    total: int


class StreamInfo(BaseModel):
    url: str
    quality: str = "default"
    container: Optional[str] = None
    duration: Optional[float] = None  # seconds; lets Jellyfin show a real seek bar and keep resume positions


class ErrorBody(BaseModel):
    error: str
    code: str
