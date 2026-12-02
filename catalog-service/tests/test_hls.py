import asyncio

from app import hls
from app.config import Settings
from app.providers import scuapi

MASTER = '''#EXTM3U
#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="audio",NAME="English",DEFAULT=YES,AUTOSELECT=YES,LANGUAGE="eng",URI="https://v.example/a?rendition=eng"
#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="audio",NAME="Italian",DEFAULT=NO,AUTOSELECT=NO,LANGUAGE="ita",URI="https://v.example/a?rendition=ita"
#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="audio",NAME="German",DEFAULT=NO,AUTOSELECT=NO,LANGUAGE="ger",URI="https://v.example/a?rendition=ger"
#EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID="subs",NAME="Italian [Forced]",DEFAULT=YES,FORCED=NO,LANGUAGE="ita-forced",URI="https://v.example/s?rendition=ita-forced"
#EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID="subs",NAME="German",DEFAULT=NO,FORCED=NO,LANGUAGE="ger",URI="https://v.example/s?rendition=ger"
#EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID="subs",NAME="English",DEFAULT=NO,FORCED=NO,LANGUAGE="eng",URI="https://v.example/s?rendition=eng"
#EXT-X-STREAM-INF:BANDWIDTH=1080000,CODECS="avc1.64001f,mp4a.40.2",RESOLUTION=854x480,AUDIO="audio",SUBTITLES="subs"
https://v.example/v?rendition=480p
#EXT-X-STREAM-INF:BANDWIDTH=1800000,CODECS="avc1.64001f,mp4a.40.2",RESOLUTION=1280x720,AUDIO="audio",SUBTITLES="subs"
https://v.example/v?rendition=720p
'''
MUXED = '''#EXTM3U
#EXT-X-STREAM-INF:BANDWIDTH=1800000,CODECS="avc1.64001f,mp4a.40.2",RESOLUTION=1280x720
https://v.example/v?rendition=720p
'''


def test_slim_keeps_best_video_wanted_audio_first_and_drops_subtitles():
    sel = hls.slim(MASTER, "https://v.example/p", "ita,eng", "ita,eng")
    lines = sel.master.splitlines()
    assert sum(l.startswith("#EXT-X-MEDIA") for l in lines) == 2  # German audio dropped
    assert "SUBTITLES" not in sel.master and "TYPE=SUBTITLES" not in sel.master
    assert lines[-1] == "https://v.example/v?rendition=720p"
    assert [(a["index"], a["language"], a["default"]) for a in sel.audio] == [(0, "ita", True), (1, "eng", False)]
    assert 'NAME="Italian",DEFAULT=YES' in sel.master and 'NAME="English",DEFAULT=NO' in sel.master
    assert sel.video_index == 2  # ffmpeg lists the audio renditions first, then the video
    assert (sel.variant["video_codec"], sel.variant["height"]) == ("h264", 720)


def test_slim_lists_wanted_subtitles_as_files_forced_flagged():
    sel = hls.slim(MASTER, "https://v.example/p", "ita", "ita,eng", 0, hls.subtitle_path)
    assert [(s["language"], s["forced"]) for s in sel.subtitles] == [("ita", True), ("eng", False)]
    assert sel.subtitles[0]["url"].startswith("/api/v1/hls/subtitle.vtt?u=https%3A%2F%2Fv.example%2Fs")


def test_slim_respects_max_height():
    assert hls.slim(MASTER, "u", "ita", "", 480).master.splitlines()[-1].endswith("480p")


def test_slim_with_muxed_audio_numbers_video_first():
    sel = hls.slim(MUXED, "u", "ita", "")
    assert sel.video_index == 0 and sel.audio[0]["index"] == 1
    assert "AUDIO=" not in sel.master


def test_slim_falls_back_to_default_audio_when_no_wanted_language():
    sel = hls.slim(MASTER, "u", "jpn", "")
    assert len(sel.audio) == 1 and sel.audio[0]["language"] == "eng"


def test_slim_returns_none_without_variants():
    assert hls.slim("#EXTM3U\n", "u") is None


def _provider():
    return scuapi.ScuapiProvider(Settings(vixsrc_domain="v.example"), type("D", (), {"validator": None})())


def test_only_known_hosts_are_fetched():
    provider = _provider()
    for bad in ("https://evil.example/x", "http://v.example/x", "https://v.example.evil.tld/x"):
        try:
            asyncio.run(provider.hls_master(bad))
        except Exception as exc:
            assert "unknown stream host" in str(exc)
        else:
            raise AssertionError(bad)


def test_subtitle_segments_are_joined_into_one_document(monkeypatch):
    pages = {
        "https://v.example/sub": "#EXTM3U\n#EXTINF:5,\nhttps://c.example/a.vtt\n#EXTINF:5,\nhttps://c.example/b.vtt\n",
        "https://c.example/a.vtt": "WEBVTT\n\n00:01.000 --> 00:02.000\nuno\n",
        "https://c.example/b.vtt": "WEBVTT\n\n00:06.000 --> 00:07.000\ndue\n",
    }
    monkeypatch.setattr(scuapi, "_fetch_text", lambda url: pages[url])
    text = asyncio.run(_provider().hls_subtitle("https://v.example/sub"))
    assert text.count("WEBVTT") == 1 and "uno" in text and "due" in text
