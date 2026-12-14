"""
Slimmed-down HLS master playlists.

A master from the CDN lists every video quality, audio language and (up to ~40) subtitle track as a separate
playlist. ffmpeg opens all of them one after the other before it plays a frame, which is what makes a stream
take 3-15 seconds to start. This module builds a small master with only what is wanted:
the best video within a height limit, the preferred audio languages and, as plain files, the subtitles.

ffmpeg numbers streams in the order of the playlist: the audio renditions come first, the video last (or video
then audio when the audio is muxed into the video playlist). Because we write the playlist the numbers are known.
"""
import re
from dataclasses import dataclass, field
from urllib.parse import quote, urljoin, urlparse

from .providers.streamingcommunity_api import _attributes, _describe, _int


@dataclass
class Variant:
    attrs: dict
    uri: str
    line: str = ""  # the #EXT-X-STREAM-INF line as served

    @property
    def bandwidth(self) -> int:
        return _int(self.attrs.get("BANDWIDTH")) or 0

    @property
    def height(self) -> int:
        size = self.attrs.get("RESOLUTION", "").split("x")
        return int(size[1]) if len(size) == 2 and size[1].isdigit() else 0


@dataclass
class Selection:
    master: str                                   # slimmed master text
    video_index: int = 0
    variant: dict = field(default_factory=dict)   # what the chosen variant declares (codecs, size, bitrate)
    audio: list = field(default_factory=list)     # [{index, language, name, default}]
    subtitles: list = field(default_factory=list)  # [{language, name, forced, playlist}]


def _languages(csv: str) -> list[str]:
    return [p.strip().lower() for p in str(csv or "").split(",") if p.strip()]


def _matches(language: str, wanted: list[str]) -> int:
    """Position of the language in the wanted list ('ita-forced' counts as 'ita'), or -1."""
    base = language.lower().split("-")[0]
    return wanted.index(base) if base in wanted else -1


def parse(text: str):
    lines = text.splitlines()
    media = [(_attributes(l), l) for l in lines if l.startswith("#EXT-X-MEDIA")]
    variants = [Variant(_attributes(l), lines[i + 1].strip(), l) for i, l in enumerate(lines[:-1])
                if l.startswith("#EXT-X-STREAM-INF")]
    return media, variants


def allowed_variants(variants: list[Variant], max_height: int = 0) -> list[Variant]:
    allowed = [v for v in variants if not max_height or not v.height or v.height <= max_height]
    return allowed or ([min(variants, key=lambda v: v.height or 10 ** 6)] if variants else [])


def choose_variant(variants: list[Variant], max_height: int = 0) -> Variant | None:
    pool = allowed_variants(variants, max_height)
    return max(pool, key=lambda v: v.bandwidth) if pool else None


def slim(text: str, master_url: str, audio_languages: str = "ita,eng", subtitle_languages: str = "ita,eng",
         max_height: int = 0, subtitle_url=None, all_variants: bool = False) -> Selection | None:
    """Returns the slimmed master and the description of what it contains, or None if the master is unusable.

    all_variants keeps every video quality within the height limit (for a player that picks one by itself)
    instead of only the best one (for ffmpeg, which cannot switch quality while playing)."""
    media, variants = parse(text)
    best = choose_variant(variants, max_height)
    if best is None:
        return None

    wanted_audio = _languages(audio_languages)
    audio_media = [(a, l) for a, l in media if a.get("TYPE") == "AUDIO"]
    chosen = []
    if audio_media:
        ranked = sorted(audio_media, key=lambda al: (
            _matches(al[0].get("LANGUAGE", ""), wanted_audio) if _matches(al[0].get("LANGUAGE", ""), wanted_audio) >= 0 else 99))
        chosen = [al for al in ranked if _matches(al[0].get("LANGUAGE", ""), wanted_audio) >= 0] or ranked[:1]

    out = ["#EXTM3U"]
    audio = []
    for position, (attrs, line) in enumerate(chosen):
        line = re.sub(r"DEFAULT=(YES|NO)", "DEFAULT=YES" if position == 0 else "DEFAULT=NO", line)
        out.append(line)
        audio.append({"index": position, "language": attrs.get("LANGUAGE", ""), "name": attrs.get("NAME", ""),
                      "default": position == 0})
    kept = sorted(allowed_variants(variants, max_height), key=lambda v: -v.bandwidth) if all_variants else [best]
    for variant in kept:
        inf = re.sub(r',?SUBTITLES="[^"]*"', "", variant.line)
        if not chosen:
            inf = re.sub(r',?AUDIO="[^"]*"', "", inf)
        out += [inf, variant.uri]

    wanted_subs = _languages(subtitle_languages)
    subtitles = []
    for attrs, _ in media:
        if attrs.get("TYPE") != "SUBTITLES" or not attrs.get("URI"):
            continue
        language = attrs.get("LANGUAGE", "")
        if _matches(language, wanted_subs) < 0:
            continue
        name = attrs.get("NAME", language)
        subtitles.append({"language": language.split("-")[0], "name": name,
                          "forced": "forced" in language.lower() or "[forced]" in name.lower(),
                          "playlist": attrs["URI"]})
    subtitles.sort(key=lambda s: (_matches(s["language"], wanted_subs), s["forced"]))
    if subtitle_url is not None:
        for s in subtitles:
            s["url"] = subtitle_url(s["playlist"])

    if not chosen:  # audio muxed into the video playlist: ffmpeg lists video first, then audio
        audio = [{"index": 1, "language": "", "name": "", "default": True}]
    return Selection(master="\n".join(out) + "\n", video_index=len(chosen), variant=_describe(best.attrs),
                     audio=audio, subtitles=subtitles)


def master_path(master_url: str) -> str:
    return "/api/v1/hls/master.m3u8?u=" + quote(master_url, safe="")


def subtitle_path(playlist_url: str) -> str:
    return "/api/v1/hls/subtitle.vtt?u=" + quote(playlist_url, safe="")


# ---- pass-through proxy -------------------------------------------------------------------------------------

_URI_ATTRIBUTE = re.compile(r'URI="([^"]*)"')


def proxy_uri(url: str) -> str:
    """Relative on purpose: the same playlist works behind the service and behind the Jellyfin plugin."""
    return "proxy?u=" + quote(url, safe="")


def rewrite(text: str, base_url: str):
    """Points every address of a playlist (variants, audio, keys, init maps, segments) back at the proxy.

    Returns (playlist, segment urls in order, hosts of all the addresses)."""
    out, segments, hosts = [], [], set()

    def swap(uri: str) -> str:
        absolute = urljoin(base_url, uri.strip())
        if urlparse(absolute).scheme not in ("http", "https"):
            return uri
        hosts.add((urlparse(absolute).hostname or "").lower())
        return proxy_uri(absolute)

    for line in text.splitlines():
        if not line.strip():
            out.append(line)
        elif line.startswith("#"):
            out.append(_URI_ATTRIBUTE.sub(lambda m: 'URI="' + swap(m.group(1)) + '"', line))
        else:
            absolute = urljoin(base_url, line.strip())
            segments.append(absolute)
            out.append(swap(line))
    return "\n".join(out) + "\n", segments, hosts


def is_playlist(body: bytes) -> bool:
    return body[:7] == b"#EXTM3U"
