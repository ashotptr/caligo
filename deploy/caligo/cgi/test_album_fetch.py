import contextlib
import importlib.machinery
import importlib.util
import io
import json
import os
import sys
import tempfile
import types
import unittest
from pathlib import Path
from unittest import mock

SCRIPT = Path(__file__).with_name("album_fetch")
ALBUM = "https://open.spotify.com/album/78bpIziExqiI9qztvNFlQu"
TRACK = "https://open.spotify.com/track/6rqhFgbbKwnb9MLmUQDhG6"


def load():
    loader = importlib.machinery.SourceFileLoader("album_fetch", str(SCRIPT))
    spec = importlib.util.spec_from_loader("album_fetch", loader)
    module = importlib.util.module_from_spec(spec)
    loader.exec_module(module)
    return module


fetcher = load()


def lines(output):
    text, data = [], output.getvalue()
    while data:
        size, _, rest = data.partition(b"\r\n")
        length = int(size, 16)
        if length == 0:
            break
        text.append(rest[:length].decode("utf-8").rstrip("\n"))
        data = rest[length + 2:]
    return text


def embed(entity):
    data = json.dumps({"props": {"pageProps": {"state": {"data": {"entity": entity}}}}})
    return f'<html><script id="__NEXT_DATA__" type="application/json">{data}</script></html>'


ALBUM_PAGE = embed({
    "type": "album", "name": "AM", "subtitle": "Arctic Monkeys",
    "visualIdentity": {"image": [
        {"url": "https://image-cdn-fa.spotifycdn.com/image/small", "maxWidth": 64},
        {"url": "https://image-cdn-fa.spotifycdn.com/image/big", "maxWidth": 640}]},
    "trackList": [
        {"title": "Do I Wanna Know?", "subtitle": "Arctic Monkeys"},
        {"title": "Guest Song", "subtitle": "Arctic Monkeys, Guest"},
        {"title": "Other", "subtitle": "Someone Else, Arctic Monkeys"}]})

TRACK_PAGE = """<html><head>
<meta property="og:title" content="Speak To Me - 2011 Remastered Version"/>
<meta property="og:description" content="Pink Floyd · The Dark Side Of The Moon · Song · 1973"/>
<meta name="music:musician_description" content="Pink Floyd"/>
<meta property="og:image" content="https://evil.example.test/cover.jpg"/>
</head></html>"""


class Pages:
    def __init__(self, pages):
        self.pages = pages
        self.asked = []

    def __call__(self, url):
        self.asked.append(url)
        if url not in self.pages:
            raise OSError("offline")
        return self.pages[url]


class FakeSource:
    def __init__(self, answer=None, failure=None):
        self.answer, self.failure, self.calls = answer, failure, 0

        def from_url(url):
            self.calls += 1
            if self.failure:
                raise self.failure
            return self.answer

        self.from_url = from_url


class LookupTests(unittest.TestCase):
    def test_a_spotify_album_is_read_from_its_public_page(self):
        pages = Pages({"https://open.spotify.com/embed/album/78bpIziExqiI9qztvNFlQu": ALBUM_PAGE})

        with mock.patch.object(fetcher, "fetch", pages):
            album = fetcher.lookup(ALBUM + "?si=abc")

        self.assertEqual("AM", album.name)
        self.assertEqual(["Arctic Monkeys", "Arctic Monkeys", "Someone Else"], [song.artist for song in album.songs])
        self.assertEqual(["Do I Wanna Know?", "Guest Song", "Other"], [song.name for song in album.songs])
        self.assertEqual("https://image-cdn-fa.spotifycdn.com/image/big", album.cover_url)
        self.assertEqual("Arctic Monkeys", album.artist)

    def test_a_spotify_track_takes_its_album_from_the_page_and_never_a_foreign_cover(self):
        with mock.patch.object(fetcher, "fetch", Pages({TRACK: TRACK_PAGE})):
            track = fetcher.lookup(TRACK)

        self.assertEqual(("Speak To Me - 2011 Remastered Version", "Pink Floyd", "The Dark Side Of The Moon"),
                         (track.name, track.artist, track.album_name))
        self.assertIsNone(track.cover_url)
        self.assertEqual([track], track.songs)

    def test_a_deezer_album_lists_its_tracks(self):
        pages = Pages({
            "https://api.deezer.com/album/302127": json.dumps(
                {"title": "Discovery", "cover_xl": "https://e-cdns-images.dzcdn.net/images/cover/x/1000x1000.jpg"}),
            "https://api.deezer.com/album/302127/tracks?limit=500": json.dumps({"data": [
                {"title": "One More Time", "artist": {"name": "Daft Punk"}},
                {"title": "Aerodynamic", "artist": {"name": "Daft Punk"}}]})})

        with mock.patch.object(fetcher, "fetch", pages):
            album = fetcher.lookup("https://www.deezer.com/en/album/302127")

        self.assertEqual("Discovery", album.name)
        self.assertEqual(["One More Time", "Aerodynamic"], [song.name for song in album.songs])
        self.assertEqual("https://e-cdns-images.dzcdn.net/images/cover/x/1000x1000.jpg", album.cover_url)

    def test_what_cannot_be_read_is_refused(self):
        pages = Pages({"https://api.deezer.com/track/1": json.dumps({"error": {"code": 800}})})

        with mock.patch.object(fetcher, "fetch", pages):
            for link in ("https://www.deezer.com/track/1", "https://example.test/album/1", ALBUM):
                with self.assertRaises((LookupError, OSError)):
                    fetcher.lookup(link)


class PatchTests(unittest.TestCase):
    def test_spotify_comes_first_while_it_works(self):
        source = FakeSource(answer="from spotify")

        with mock.patch.object(fetcher, "fetch", Pages({})):
            fetcher.patch(source, True)

            self.assertEqual("from spotify", source.from_url(ALBUM))

    def test_when_spotify_fails_the_public_page_answers(self):
        source = FakeSource(failure=RuntimeError("403"))
        pages = Pages({"https://open.spotify.com/embed/album/78bpIziExqiI9qztvNFlQu": ALBUM_PAGE})
        said = io.StringIO()

        with mock.patch.object(fetcher, "fetch", pages), contextlib.redirect_stdout(said):
            fetcher.patch(source, True)
            album = source.from_url(ALBUM)

        self.assertEqual("AM", album.name)
        self.assertIn("Spotify did not answer (RuntimeError)", said.getvalue())

    def test_spotify_is_skipped_when_it_is_known_to_be_down_and_for_other_links(self):
        source = FakeSource(answer="from spotify")
        pages = Pages({"https://open.spotify.com/embed/album/78bpIziExqiI9qztvNFlQu": ALBUM_PAGE})

        with mock.patch.object(fetcher, "fetch", pages):
            down = FakeSource(answer="from spotify")
            fetcher.patch(down, False)
            self.assertEqual("AM", down.from_url(ALBUM).name)

            fetcher.patch(source, True)
            with self.assertRaises(LookupError):
                source.from_url("https://example.test/album/1")

        self.assertEqual(0, down.calls)
        self.assertEqual(0, source.calls)


class RunTests(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp())
        (self.root / "cgi_bin").mkdir()
        (self.root / "cgi_bin" / "downloader.py").write_text(
            "import sys\n"
            "from spotdl.types.album import Album\n"
            "item = Album.from_url(sys.argv[1])\n"
            "print(f'{item.name}|{item.songs[0].artist}|{sys.argv[2]}')\n")
        self.previous = os.getcwd()
        os.chdir(self.root)
        self.modules = {name: types.ModuleType(name) for name in (
            "spotdl", "spotdl.types", "spotdl.types.album", "spotdl.types.playlist", "spotdl.types.song")}
        for name, kind in (("album", "Album"), ("playlist", "Playlist"), ("song", "Song")):
            setattr(self.modules[f"spotdl.types.{name}"], kind, FakeSource(failure=RuntimeError("403")))

    def tearDown(self):
        os.chdir(self.previous)

    def test_the_engine_downloader_runs_with_the_fallback_in_place(self):
        pages = Pages({"https://open.spotify.com/embed/album/78bpIziExqiI9qztvNFlQu": ALBUM_PAGE})
        said = io.StringIO()

        with mock.patch.dict(sys.modules, self.modules), mock.patch.object(fetcher, "fetch", pages), \
                mock.patch.object(sys, "argv", ["album_fetch"]), contextlib.redirect_stdout(said):
            fetcher.run(ALBUM, "ann", True)

        self.assertIn("Spotify did not answer", said.getvalue())
        self.assertTrue(said.getvalue().rstrip().endswith("AM|Arctic Monkeys|ann"))


class CgiTests(unittest.TestCase):
    def request(self, body):
        data = json.dumps(body).encode("utf-8")
        output = io.BytesIO()
        stdout = types.SimpleNamespace(buffer=output)
        stdin = types.SimpleNamespace(buffer=io.BytesIO(data))
        child = mock.MagicMock()
        child.__enter__.return_value.stdout = iter([b"[1/1] Downloading: AM\n", b"SUCCESS. Album ready at: am\n"])

        with mock.patch.object(sys, "stdout", stdout), mock.patch.object(sys, "stdin", stdin), \
                mock.patch.dict(os.environ, {"CONTENT_LENGTH": str(len(data))}), \
                mock.patch.object(fetcher.subprocess, "Popen", return_value=child) as popen:
            fetcher.main()

        text = output.getvalue()
        _, _, body = text.partition(b"\r\n\r\n")
        return lines(io.BytesIO(body)), popen

    def test_the_downloader_lines_are_streamed_back(self):
        said, popen = self.request({"query": ALBUM, "owner": "ann lee", "spotify": False})

        self.assertEqual(["[1/1] Downloading: AM", "SUCCESS. Album ready at: am"], said)
        self.assertEqual(["--run", ALBUM, "ann_lee", "public"], popen.call_args.args[0][2:])

    def test_spotify_is_tried_first_unless_told_otherwise(self):
        _, popen = self.request({"query": ALBUM, "owner": "ann"})

        self.assertEqual("spotify", popen.call_args.args[0][-1])

    def test_an_empty_request_is_refused(self):
        said, popen = self.request({"owner": "ann"})

        self.assertEqual(["ERROR: No query provided"], said)
        popen.assert_not_called()


if __name__ == "__main__":
    unittest.main()
