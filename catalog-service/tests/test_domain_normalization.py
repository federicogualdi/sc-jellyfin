"""A domain typed without scheme in the add-on options must still pass the reachability probe."""
from app.config import Settings


def test_domains_get_https_scheme(monkeypatch):
    monkeypatch.setenv("DOMAIN", "sc.example/")
    monkeypatch.setenv("FALLBACK_DOMAINS", "a.example, http://b.example/")
    cfg = Settings.load()
    assert cfg.domain == "https://sc.example"
    assert cfg.fallback_domains == ["https://a.example", "http://b.example"]
