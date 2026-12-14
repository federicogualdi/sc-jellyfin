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


class AudioTrack(BaseModel):
    index: int  # stream number inside the playlist we serve
    language: str = ""
    name: str = ""
    default: bool = False


class SubtitleTrack(BaseModel):
    language: str
    name: str = ""
    forced: bool = False
    url: str  # plain .vtt file


class StreamInfo(BaseModel):
    url: str
    quality: str = "default"
    container: Optional[str] = None
    duration: Optional[float] = None  # seconds; lets Jellyfin show a real seek bar and keep resume positions
    # What the playlist itself declares about the best variant. With it Jellyfin can remux instead of re-encoding.
    video_codec: Optional[str] = None  # h264, hevc, av1...
    video_profile: Optional[str] = None
    video_level: Optional[int] = None
    audio_codec: Optional[str] = None  # aac, ac3...
    audio_channels: Optional[int] = None
    width: Optional[int] = None
    height: Optional[int] = None
    bitrate: Optional[int] = None  # bits per second
    video_index: Optional[int] = None  # stream number of the video inside the playlist we serve
    source_url: Optional[str] = None  # the provider's own master playlist (for the pass-through proxy)
    audio_tracks: list[AudioTrack] = []
    subtitle_tracks: list[SubtitleTrack] = []


class ErrorBody(BaseModel):
    error: str
    code: str
