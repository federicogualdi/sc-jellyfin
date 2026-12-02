"""VixSrc moved the playlist into an /embed page reached through /api/movie|tv/<id>."""
import pytest

from app.providers.streamingcommunity_api import API

EMBED = """<html><script>
        window.masterPlaylist = {
            params: {
                'token': 'tok123',
                'expires': '1801392400',
                'asn': '',
            },
            url: 'https://vixsrc.example/playlist/42',
        }
        window.canPlayFHD = true
</script></html>"""


class Resp:
    def __init__(self, status=200, text="", data=None):
        self.status_code, self.text, self._data = status, text, data

    def json(self):
        if self._data is None:
            raise ValueError("not json")
        return self._data


class FakeSession:
    def __init__(self, routes):
        self.routes, self.calls = routes, []

    def get(self, url, headers=None, timeout=None):
        self.calls.append((url, headers))
        return self.routes.get(url, Resp(404))


def _api(routes):
    api = API("sc.example")
    api.session = FakeSession(routes)
    return api


@pytest.mark.parametrize("tv,api_path", [(None, "/api/movie/603"), ((1, 2), "/api/tv/1399/1/2")])
def test_follows_api_then_embed(tv, api_path):
    tmdb = 1399 if tv else 603
    api = _api({
        "https://vixsrc.example" + api_path: Resp(data={"src": "/embed/42?token=x"}),
        "https://vixsrc.example/embed/42?token=x": Resp(text=EMBED),
    })
    _, url = api.get_links("vixsrc.example", tmdb, tv)[:2]
    assert url == "https://vixsrc.example/playlist/42?expires=1801392400&token=tok123&h=1"
    assert api.session.calls[0][1]["referer"].startswith("https://vixsrc.example/")


def test_falls_back_to_legacy_page():
    api = _api({"https://vixsrc.example/movie/603": Resp(text=EMBED)})
    _, url = api.get_links("vixsrc.example", 603)[:2]
    assert "token=tok123" in url


def test_playlist_duration_sums_first_variant():
    master = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1\nhttps://v.example/playlist/1?rendition=480p\n#EXT-X-STREAM-INF:BANDWIDTH=2\nhttps://v.example/playlist/1?rendition=1080p\n"
    media = "#EXTM3U\n#EXTINF:4.000,\nseg0.ts\n#EXTINF:6.5,\nseg1.ts\n#EXT-X-ENDLIST\n"
    api = _api({"https://v.example/playlist/1": Resp(text=master),
                "https://v.example/playlist/1?rendition=480p": Resp(text=media)})
    assert api.playlist_duration("https://v.example/playlist/1") == 10.5


def test_playlist_duration_is_none_on_failure():
    assert _api({}).playlist_duration("https://v.example/missing") is None


def test_genres_read_from_home_page_props():
    page = ('<div id="app" data-page="{&quot;props&quot;:{&quot;genres&quot;:[{&quot;id&quot;:4,&quot;name&quot;:&quot;Azione&quot;,'
            '&quot;type&quot;:&quot;movie&quot;,&quot;hidden&quot;:0},{&quot;id&quot;:9,&quot;name&quot;:&quot;X&quot;,&quot;hidden&quot;:1}]}}"></div>')
    api = _api({"https://sc.example/it": Resp(text=page)})
    assert [g["name"] for g in api.genres()] == ["Azione"]


def test_playlist_info_reads_codecs_of_the_best_variant():
    master = ('#EXTM3U\n#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="a",NAME="ita",CHANNELS="2"\n'
              '#EXT-X-STREAM-INF:BANDWIDTH=1080000,CODECS="avc1.64001f,mp4a.40.2",RESOLUTION=854x480\nlow\n'
              '#EXT-X-STREAM-INF:BANDWIDTH=1800000,CODECS="avc1.640028,mp4a.40.2",RESOLUTION=1280x720\nhigh\n')
    media = "#EXTM3U\n#EXTINF:4.000,\ns0.ts\n#EXT-X-ENDLIST\n"
    api = _api({"https://v.example/p": Resp(text=master), "https://v.example/low": Resp(text=media)})
    info = api.playlist_info("https://v.example/p")
    assert info["video_codec"] == "h264" and info["video_profile"] == "High" and info["video_level"] == 0x28
    assert (info["audio_codec"], info["audio_channels"]) == ("aac", 2)
    assert (info["width"], info["height"], info["bitrate"]) == (1280, 720, 1800000)
    assert info["duration"] == 4.0


def test_playlist_info_ignores_unknown_codecs():
    master = '#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=5,CODECS="zzzz.1,yyy"\nv\n'
    api = _api({"https://v.example/p": Resp(text=master), "https://v.example/v": Resp(text="#EXTM3U\n")})
    info = api.playlist_info("https://v.example/p")
    assert "video_codec" not in info and "audio_codec" not in info
