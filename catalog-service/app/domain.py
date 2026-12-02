"""Active upstream domain: persisted, probed, switchable at runtime (no restart)."""
import asyncio
import json
import logging
import re
import time
from pathlib import Path

import httpx

from .config import Settings
from .errors import UpstreamError

log = logging.getLogger("domain")

_HOST = re.compile(r"^[a-z0-9](?:[a-z0-9-]*[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]*[a-z0-9])?)+$")
_MESSAGE = re.compile(r'<div class="tgme_widget_message_text[^>]*>(.*?)</div>', re.S)


def _host(value: str) -> str:
    """Hostname of a domain as written in a chat message ("https://x[.]y/", "x.y") or "" if it is not one."""
    value = re.sub(r"<[^>]+>", "", value).replace("[.]", ".").strip().lower()
    value = re.sub(r"^https?://", "", value).split("/")[0].strip()
    return value if _HOST.match(value) else ""


def parse_announcement(page: str) -> tuple[str, set[str]]:
    """
    Reads the public Telegram preview (t.me/s/<channel>) and returns (new_domain, blocked_domains) taken from
    the newest message that announces a domain: blocked ones are struck through (<s>), the new one is in <code>.
    """
    for message in reversed(_MESSAGE.findall(page)):
        new = [h for h in (_host(m) for m in re.findall(r"<code>(.*?)</code>", message, re.S)) if h]
        if not new:
            continue
        blocked = {h for h in (_host(m) for m in re.findall(r"<s>(.*?)</s>", message, re.S)) if h}
        return new[-1], blocked
    return "", set()


class DomainManager:
    def __init__(self, cfg: Settings):
        self.cfg = cfg
        self._state = Path(cfg.state_dir) / "domain.json"
        self._lock = asyncio.Lock()
        self._active = self._load() or cfg.domain
        self._probed_at = float("-inf")  # never probed yet
        # async (base_url) -> bool: set by the provider to confirm a new domain really is the expected site
        self.validator = None

    # --- persistence -------------------------------------------------
    def _load(self) -> str:
        try:
            return json.loads(self._state.read_text()).get("domain", "")
        except (OSError, ValueError):
            return ""

    def _save(self) -> None:
        try:
            self._state.parent.mkdir(parents=True, exist_ok=True)
            self._state.write_text(json.dumps({"domain": self._active}))
        except OSError as e:
            log.warning("cannot persist domain: %s", e)

    # --- probing -----------------------------------------------------
    async def _probe(self, url: str) -> bool:
        t = httpx.Timeout(self.cfg.connect_timeout, read=self.cfg.connect_timeout + 2)
        try:
            async with httpx.AsyncClient(timeout=t, follow_redirects=True) as c:
                r = await c.get(url + self.cfg.domain_health_path)
            return r.status_code < 500 and r.status_code != 404
        except httpx.HTTPError:
            return False

    async def _resolve(self, url: str) -> str:
        """Base URL actually answering (after redirects), or "" when unreachable."""
        t = httpx.Timeout(self.cfg.connect_timeout, read=self.cfg.connect_timeout + 2)
        try:
            async with httpx.AsyncClient(timeout=t, follow_redirects=True) as c:
                r = await c.get(url + self.cfg.domain_health_path)
        except httpx.HTTPError:
            return ""
        if r.status_code >= 500 or r.status_code == 404:
            return ""
        return f"{r.url.scheme}://{r.url.host}"

    async def _confirm(self, base: str) -> bool:
        if self.validator is None:
            return True
        try:
            return bool(await self.validator(base))
        except Exception:
            return False

    async def _announced(self) -> tuple[str, set[str]]:
        channel = self.cfg.telegram_channel
        if not channel:
            return "", set()
        try:
            async with httpx.AsyncClient(timeout=httpx.Timeout(8.0), follow_redirects=True) as c:
                r = await c.get(f"https://t.me/s/{channel}", headers={"user-agent": "Mozilla/5.0"})
            return parse_announcement(r.text) if r.status_code == 200 else ("", set())
        except httpx.HTTPError as exc:
            log.debug("telegram announcement not reachable: %s", exc)
            return "", set()

    async def _adopt_announced(self, new: str) -> bool:
        """Switch to the announced domain if it answers and looks like the real site."""
        base = await self._resolve("https://" + new)
        if not base or not await self._confirm(base):
            log.warning("announced domain %s ignored (unreachable or not the expected site)", new)
            return False
        if base != self._active:
            log.warning("domain switched %s -> %s (announced on Telegram)", self._active, base)
            self._active = base
            self._save()
        self._probed_at = time.monotonic()
        return True

    async def watch(self) -> None:
        """Background loop: follow the Telegram announcements so a blocked domain is replaced within minutes."""
        if not self.cfg.telegram_channel or not self.cfg.telegram_poll_minutes:
            return
        await asyncio.sleep(5)
        while True:
            try:
                new, blocked = await self._announced()
                host = re.sub(r"^https?://", "", self._active).split("/")[0].lower()
                if new and new != host and (host in blocked or not await self._resolve(self._active)):
                    async with self._lock:
                        await self._adopt_announced(new)
            except Exception:  # never let the watcher die
                log.exception("domain watcher error")
            await asyncio.sleep(self.cfg.telegram_poll_minutes * 60)

    @property
    def active(self) -> str:
        return self._active

    def candidates(self) -> list[str]:
        seen, out = set(), []
        for d in [self._active, self.cfg.domain, *self.cfg.fallback_domains]:
            if d and d not in seen:
                seen.add(d)
                out.append(d)
        return out

    def invalidate(self) -> None:
        """Force a re-probe (and possible failover) on the next get(). Call after a connection failure."""
        self._probed_at = float("-inf")  # never probed yet

    async def get(self) -> str:
        """Return a working base URL, failing over to configured fallbacks if needed."""
        async with self._lock:
            if self._active and time.monotonic() - self._probed_at < self.cfg.probe_ttl:
                return self._active
            for d in self.candidates():
                base = await self._resolve(d)
                if not base:
                    continue
                if base.rstrip("/") != d.rstrip("/") and not await self._confirm(base):
                    continue  # redirected somewhere that does not look like the site
                if base != self._active:
                    log.warning("domain switched %s -> %s", self._active, base)
                    self._active = base
                    self._save()
                self._probed_at = time.monotonic()
                return base
            new, _ = await self._announced()
            if new and await self._adopt_announced(new):
                return self._active
            raise UpstreamError("no reachable upstream domain")

    async def set(self, url: str) -> str:
        url = url.strip().rstrip("/")
        if not url.startswith(("http://", "https://")):
            url = "https://" + url
        if not await self._probe(url):
            raise UpstreamError(f"{url} is not reachable; domain not changed")
        async with self._lock:
            self._active = url
            self._probed_at = time.monotonic()
            self._save()
        return url
