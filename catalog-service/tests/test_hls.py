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


# ---- pass-through proxy ----

MEDIA = ('#EXTM3U\n#EXT-X-KEY:METHOD=AES-128,URI="https://k.example/key?x=1",IV=0x01\n'
         '#EXTINF:6,\nhttps://c.example/seg0.ts\n#EXTINF:6,\nseg1.ts\n#EXTINF:6,\nseg2.ts\n#EXT-X-ENDLIST\n')


def test_slim_all_variants_keeps_every_quality_for_the_player():
    sel = hls.slim(MASTER, "u", "ita", "ita", 0, all_variants=True)
    assert sel.master.count("#EXT-X-STREAM-INF") == 2 and "SUBTITLES" not in sel.master
    assert hls.slim(MASTER, "u", "ita", "", 480, all_variants=True).master.count("#EXT-X-STREAM-INF") == 1


def test_rewrite_points_every_address_back_at_the_proxy():
    text, segments, hosts = hls.rewrite(MEDIA, "https://v.example/pl/media")
    assert 'URI="proxy?u=https%3A%2F%2Fk.example%2Fkey%3Fx%3D1"' in text and "IV=0x01" in text
    assert "proxy?u=https%3A%2F%2Fv.example%2Fpl%2Fseg1.ts" in text  # relative address made absolute
    assert segments == ["https://c.example/seg0.ts", "https://v.example/pl/seg1.ts", "https://v.example/pl/seg2.ts"]
    assert hosts == {"k.example", "c.example", "v.example"}
    assert "#EXT-X-ENDLIST" in text and "https://c.example/seg0.ts" not in text


def _proxy_provider(monkeypatch, pages):
    calls = []

    def fetch(url):
        calls.append(url)
        return pages[url]

    monkeypatch.setattr(scuapi, "_fetch_bytes", fetch)
    return _provider(), calls


def test_proxy_serves_playlists_rewritten_and_learns_hosts_only_from_them(monkeypatch):
    pages = {"https://v.example/media": (MEDIA.encode(), "application/vnd.apple.mpegurl"),
             "https://c.example/seg0.ts": (b"SEG0", "video/mp2t")}
    provider, _ = _proxy_provider(monkeypatch, pages)

    async def run():
        try:
            await provider.hls_proxy("https://c.example/seg0.ts")  # not known yet
        except Exception as exc:
            assert "unknown stream host" in str(exc)
        else:
            raise AssertionError("segment host must not be trusted before a playlist names it")
        body, kind = await provider.hls_proxy("https://v.example/media")
        assert kind == "application/vnd.apple.mpegurl" and b"proxy?u=" in body
        return await provider.hls_proxy("https://c.example/seg0.ts")

    assert asyncio.run(run()) == (b"SEG0", "video/mp2t")


def test_proxy_master_is_filtered_and_segments_are_read_ahead(monkeypatch):
    pages = {"https://v.example/m": (MASTER.encode(), "application/vnd.apple.mpegurl"),
             "https://v.example/pl/media": (MEDIA.replace("https://c.example", "https://v.example/pl").encode(), "x"),
             "https://v.example/pl/seg0.ts": (b"0", "video/mp2t"), "https://v.example/pl/seg1.ts": (b"1", "video/mp2t"),
             "https://v.example/pl/seg2.ts": (b"2", "video/mp2t")}
    provider, calls = _proxy_provider(monkeypatch, pages)

    async def run():
        master, _ = await provider.hls_proxy("https://v.example/m", True)
        assert master.decode().count("proxy?u=") >= 3 and b"German" not in master and b"SUBTITLES" not in master
        await provider.hls_proxy("https://v.example/pl/media")
        await provider.hls_proxy("https://v.example/pl/seg0.ts")
        await asyncio.sleep(0.2)  # the next segments are downloaded in the background
        return list(calls)

    fetched = asyncio.run(run())
    assert "https://v.example/pl/seg1.ts" in fetched and "https://v.example/pl/seg2.ts" in fetched
    assert asyncio.run(provider.hls_proxy("https://v.example/pl/seg1.ts")) == (b"1", "video/mp2t")
    assert calls.count("https://v.example/pl/seg1.ts") == 1  # served from memory
