import asyncio

from app.config import Settings
from app.domain import DomainManager, parse_announcement

PAGE = (
    '<div class="tgme_widget_message_text js-message_text" dir="auto">old news</div>'
    '<div class="tgme_widget_message_text js-message_text" dir="auto"><b>Dominio Aggiornato</b> (23/11/2026)<br/>'
    '<b>Bloccati:</b><br/>&bull; <s>streamingcommunityz[.]dad</s><br/><b>Nuovo:</b><br/>'
    '<code>streamingcommunityz.mov</code></div>'
    '<div class="tgme_widget_message_text js-message_text" dir="auto"><b>Dominio Aggiornato</b> (30/11/2026)<br/>'
    '<b>Bloccati:</b><br/>&bull; <s>streamingcommunityz[.]mov</s><br/><b>Nuovo:</b><br/>'
    '<code>streamingcommunityz.racing</code></div>'
)


def run(coro):
    return asyncio.run(coro)


def test_parse_takes_newest_unstruck_domain():
    new, blocked = parse_announcement(PAGE)
    assert new == "streamingcommunityz.racing"
    assert blocked == {"streamingcommunityz.mov"}


def test_parse_ignores_junk():
    assert parse_announcement("<html></html>") == ("", set())
    page = '<div class="tgme_widget_message_text">Nuovo: <code>not a domain; rm -rf /</code></div>'
    assert parse_announcement(page) == ("", set())


def _manager(tmp_path):
    return DomainManager(Settings(domain="https://old.example", state_dir=str(tmp_path), telegram_channel="chan"))


def test_failover_adopts_announced_domain(tmp_path, monkeypatch):
    dm = _manager(tmp_path)

    async def resolve(url):
        return url if "racing" in url else ""

    async def announced():
        return "streamingcommunityz.racing", {"old.example"}

    monkeypatch.setattr(dm, "_resolve", resolve)
    monkeypatch.setattr(dm, "_announced", announced)
    assert run(dm.get()) == "https://streamingcommunityz.racing"
    assert DomainManager(Settings(domain="https://old.example", state_dir=str(tmp_path))).active == "https://streamingcommunityz.racing"


def test_announced_domain_must_look_like_the_site(tmp_path, monkeypatch):
    dm = _manager(tmp_path)

    async def resolve(url):
        return url if "clone" in url else ""

    async def announced():
        return "clone.example", set()

    async def validator(base):
        return False

    monkeypatch.setattr(dm, "_resolve", resolve)
    monkeypatch.setattr(dm, "_announced", announced)
    dm.validator = validator
    import pytest
    with pytest.raises(Exception):
        run(dm.get())
