"""Settings: HA add-on options (/data/options.json) overlaid on environment variables."""
import json
import os
from dataclasses import dataclass, field
from pathlib import Path

OPTIONS_FILE = Path(os.environ.get("OPTIONS_FILE", "/data/options.json"))


def _load_options() -> dict:
    try:
        return json.loads(OPTIONS_FILE.read_text())
    except (OSError, ValueError):
        return {}


def _with_scheme(value: str) -> str:
    """'host' -> 'https://host'; trailing slash removed. Empty stays empty."""
    value = str(value).strip().rstrip("/")
    if value and "://" not in value:
        value = "https://" + value
    return value


@dataclass(frozen=True)
class Settings:
    provider: str = "demo"
    domain: str = ""                       # upstream base URL (used by providers that need one)
    vixsrc_domain: str = ""                # VixSrc host used by StreamingCommunity stream resolution
    fallback_domains: list[str] = field(default_factory=list)
    domain_health_path: str = "/"
    vixsrc_fallback_domains: list[str] = field(default_factory=list)
    telegram_channel: str = "Streaming_community_sito"  # public channel announcing the current domain ("" = off)
    telegram_poll_minutes: int = 10
    stream_simplify: bool = True           # serve a slimmed master (fast start); False = the CDN's own master
    stream_audio_languages: str = "ita,eng"      # preferred first; the first is the default audio
    stream_subtitle_languages: str = "ita,eng"
    stream_max_height: int = 0                   # 0 = best quality available
    stream_prefetch: int = 4                     # segments fetched ahead by the pass-through proxy
    api_key: str = ""                      # empty = no auth
    page_size: int = 50
    connect_timeout: float = 3.0
    read_timeout: float = 15.0
    retries: int = 1
    probe_ttl: int = 60                    # seconds a successful domain probe is trusted
    state_dir: str = "/data"
    log_level: str = "info"

    @staticmethod
    def load() -> "Settings":
        o = _load_options()

        def get(key, default):
            return os.environ.get(key.upper(), o.get(key, default))

        fb = get("fallback_domains", [])
        if isinstance(fb, str):
            fb = [d.strip() for d in fb.split(",") if d.strip()]
        vfb = get("vixsrc_fallback_domains", [])
        if isinstance(vfb, str):
            vfb = [d.strip() for d in vfb.split(",") if d.strip()]
        return Settings(
            provider=str(get("provider", "demo")),
            domain=_with_scheme(get("domain", "")),
            vixsrc_domain=str(get("vixsrc_domain", "")),
            fallback_domains=[_with_scheme(d) for d in fb if str(d).strip()],
            domain_health_path=str(get("domain_health_path", "/")),
            vixsrc_fallback_domains=[str(d).strip() for d in vfb if str(d).strip()],
            telegram_channel=str(get("telegram_channel", "Streaming_community_sito")).strip().lstrip("@"),
            telegram_poll_minutes=max(1, int(get("telegram_poll_minutes", 10))),
            stream_simplify=str(get("stream_simplify", True)).lower() not in ("0", "false", "no", "off"),
            stream_audio_languages=str(get("stream_audio_languages", "ita,eng")),
            stream_subtitle_languages=str(get("stream_subtitle_languages", "ita,eng")),
            stream_max_height=max(0, int(get("stream_max_height", 0))),
            stream_prefetch=max(0, min(int(get("stream_prefetch", 4)), 20)),
            api_key=str(get("api_key", "")),
            page_size=int(get("page_size", 50)),
            connect_timeout=float(get("connect_timeout", 3.0)),
            read_timeout=float(get("read_timeout", 15.0)),
            retries=int(get("retries", 1)),
            probe_ttl=int(get("probe_ttl", 60)),
            state_dir=str(get("state_dir", "/data")),
            log_level=str(get("log_level", "info")),
        )
