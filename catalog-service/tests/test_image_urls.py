"""Wikimedia rejects non-standard thumbnail widths with HTTP 400 ("Use thumbnail sizes listed on ...").

Jellyfin persists the image URL of every channel item it has seen, so a bad URL keeps failing in its log
long after the backend is fixed. Guard demo/mock URLs against it.
"""
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
ALLOWED_WIDTHS = {20, 40, 60, 120, 250, 330, 500, 960, 1280, 1920, 3840}
THUMB = re.compile(r"upload\.wikimedia\.org/\S*?/(\d+)px-[^\"'\s]+")

SOURCES = [
    ROOT / "catalog-service/app/providers/demo.py",
    ROOT / "jellyfin-plugin/mock-api/server.py",
]


def test_wikimedia_thumbnail_widths_are_standard():
    found = 0
    for path in SOURCES:
        for width in THUMB.findall(path.read_text()):
            found += 1
            assert int(width) in ALLOWED_WIDTHS, f"{path.name}: {width}px is not a standard Wikimedia size"
    assert found, "no Wikimedia thumbnails found - update this test if the posters moved"
