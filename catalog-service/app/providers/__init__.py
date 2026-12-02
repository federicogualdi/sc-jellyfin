from ..config import Settings
from ..domain import DomainManager
from .base import Provider


def build_provider(cfg: Settings, domains: DomainManager) -> Provider:
    """Register new providers here. `domains` gives access to the active, probed upstream URL."""
    if cfg.provider == "demo":
        from .demo import DemoProvider
        return DemoProvider()
    if cfg.provider == "generic":
        from .generic import GenericProvider
        return GenericProvider(cfg, domains)
    if cfg.provider in ("scuapi", "streamingcommunity"):
        from .scuapi import ScuapiProvider
        return ScuapiProvider(cfg, domains)
    raise ValueError(f"unknown provider '{cfg.provider}'")