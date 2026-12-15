import contextlib
import importlib.machinery
import importlib.util
import io
import json
import os
import subprocess
import sys
import tempfile
import types
import unittest
import urllib.error
import urllib.request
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
        {"title": "Do I Wanna Know?", "subtitle": "Arctic Monkeys", "duration": 272394},
        {"title": "Guest Song", "subtitle": "Arctic Monkeys, Guest"},
        {"title": "Other", "subtitle": "Someone Else, Arctic Monkeys"}]})

TRACK_PAGE = """<html><head>
<meta property="og:title" content="Speak To Me - 2011 Remastered Version"/>
<meta property="og:description" content="Pink Floyd · The Dark Side Of The Moon · Song · 1973"/>
<meta name="music:musician_description" content="Pink Floyd"/>
<meta name="music:duration" content="65"/>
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
        self.assertEqual([272, 0, 0], [song.duration for song in album.songs])

    def test_a_spotify_track_takes_its_album_from_the_page_and_never_a_foreign_cover(self):
        with mock.patch.object(fetcher, "fetch", Pages({TRACK: TRACK_PAGE})):
            track = fetcher.lookup(TRACK)

        self.assertEqual(("Speak To Me - 2011 Remastered Version", "Pink Floyd", "The Dark Side Of The Moon"),
                         (track.name, track.artist, track.album_name))
        self.assertIsNone(track.cover_url)
        self.assertEqual([track], track.songs)
        self.assertEqual(65, track.duration)

    def test_a_deezer_album_lists_its_tracks(self):
        pages = Pages({
            "https://api.deezer.com/album/302127": json.dumps(
                {"title": "Discovery", "cover_xl": "https://e-cdns-images.dzcdn.net/images/cover/x/1000x1000.jpg"}),
            "https://api.deezer.com/album/302127/tracks?limit=500": json.dumps({"data": [
                {"title": "One More Time", "artist": {"name": "Daft Punk"}, "duration": 320},
                {"title": "Aerodynamic", "artist": {"name": "Daft Punk"}}]})})

        with mock.patch.object(fetcher, "fetch", pages):
            album = fetcher.lookup("https://www.deezer.com/en/album/302127")

        self.assertEqual("Discovery", album.name)
        self.assertEqual(["One More Time", "Aerodynamic"], [song.name for song in album.songs])
        self.assertEqual([320, 0], [song.duration for song in album.songs])
        self.assertEqual("https://e-cdns-images.dzcdn.net/images/cover/x/1000x1000.jpg", album.cover_url)

    def test_a_deezer_release_without_cover_fields_takes_its_cover_from_the_picture_id(self):
        picture = "0123456789abcdef0123456789abcdef"
        pages = Pages({
            "https://api.deezer.com/album/1165683482": json.dumps(
                {"title": "Back To The Beginning (Live)", "cover_xl": None, "md5_image": picture}),
            "https://api.deezer.com/album/1165683482/tracks?limit=500": json.dumps({"data": [
                {"title": "Paranoid (Live From Back To The Beginning)", "artist": {"name": "Ozzy Osbourne"}}]}),
            "https://api.deezer.com/playlist/7": json.dumps(
                {"title": "Mix", "picture_xl": None, "picture_type": "playlist", "md5_image": picture}),
            "https://api.deezer.com/playlist/7/tracks?limit=500": json.dumps({"data": [
                {"title": "Song", "artist": {"name": "Someone"}}]}),
            "https://api.deezer.com/track/9": json.dumps(
                {"title": "Song", "artist": {"name": "Someone"}, "album": {"title": "Record", "md5_image": picture}}),
            "https://api.deezer.com/track/10": json.dumps(
                {"title": "Song", "artist": {"name": "Someone"}, "album": {"title": "Record", "md5_image": "../../x"}})})

        with mock.patch.object(fetcher, "fetch", pages):
            album = fetcher.lookup("https://www.deezer.com/album/1165683482")
            playlist = fetcher.lookup("https://www.deezer.com/playlist/7")
            track = fetcher.lookup("https://www.deezer.com/track/9")
            odd = fetcher.lookup("https://www.deezer.com/track/10")

        self.assertEqual(f"https://cdn-images.dzcdn.net/images/cover/{picture}/1000x1000-000000-80-0-0.jpg",
                         album.cover_url)
        self.assertEqual(f"https://cdn-images.dzcdn.net/images/playlist/{picture}/1000x1000-000000-80-0-0.jpg",
                         playlist.cover_url)
        self.assertEqual(album.cover_url, track.cover_url)
        self.assertIsNone(odd.cover_url)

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
            fetcher.patch(source, True, [])

            self.assertEqual("from spotify", source.from_url(ALBUM))

    def test_when_spotify_fails_the_public_page_answers(self):
        source = FakeSource(failure=RuntimeError("403"))
        pages = Pages({"https://open.spotify.com/embed/album/78bpIziExqiI9qztvNFlQu": ALBUM_PAGE})
        said = io.StringIO()

        with mock.patch.object(fetcher, "fetch", pages), contextlib.redirect_stdout(said):
            fetcher.patch(source, True, [])
            album = source.from_url(ALBUM)

        self.assertEqual("AM", album.name)
        self.assertIn("Spotify did not answer (RuntimeError)", said.getvalue())

    def test_spotify_is_skipped_when_it_is_known_to_be_down_and_for_other_links(self):
        source = FakeSource(answer="from spotify")
        pages = Pages({"https://open.spotify.com/embed/album/78bpIziExqiI9qztvNFlQu": ALBUM_PAGE})

        with mock.patch.object(fetcher, "fetch", pages):
            down = FakeSource(answer="from spotify")
            fetcher.patch(down, False, [])
            self.assertEqual("AM", down.from_url(ALBUM).name)

            fetcher.patch(source, True, [])
            with self.assertRaises(LookupError):
                source.from_url("https://example.test/album/1")

        self.assertEqual(0, down.calls)
        self.assertEqual(0, source.calls)


class CoverTests(unittest.TestCase):
    COVER = "https://i.scdn.co/image/ab67616d0000b273"

    def ask(self, url, *failures, given=()):
        calls, answers = [], list(failures)

        def urlopen(request, data=None, timeout=None, **kwargs):
            calls.append(timeout)
            if answers:
                raise answers.pop(0)
            return "cover"

        with mock.patch.object(urllib.request, "urlopen", urlopen), mock.patch.object(fetcher.time, "sleep") as sleep:
            fetcher.steady_covers()
            try:
                return urllib.request.urlopen(urllib.request.Request(url), *given), calls, sleep
            except OSError as error:
                return error, calls, sleep

    def test_a_timeout_given_by_position_is_kept(self):
        answer, calls, _ = self.ask(self.COVER, urllib.error.URLError("down"), given=(None, 7))

        self.assertEqual("cover", answer)
        self.assertEqual([7, 7], calls)

    def test_a_cover_download_is_tried_again_after_a_passing_error(self):
        answer, calls, sleep = self.ask(self.COVER, urllib.error.URLError("Name or service not known"),
                                        urllib.error.HTTPError(self.COVER, 503, "busy", None, None))

        self.assertEqual("cover", answer)
        self.assertEqual([fetcher.TIMEOUT] * 3, calls)
        self.assertEqual([mock.call(2), mock.call(5)], sleep.call_args_list)

    def test_it_gives_up_after_three_tries(self):
        failure, calls, _ = self.ask(self.COVER, *[urllib.error.URLError("down")] * 3)

        self.assertIsInstance(failure, urllib.error.URLError)
        self.assertEqual(3, len(calls))

    def test_a_missing_cover_and_other_addresses_are_asked_once(self):
        missing, calls, _ = self.ask(self.COVER, urllib.error.HTTPError(self.COVER, 404, "gone", None, None))
        self.assertEqual(404, missing.code)
        self.assertEqual(1, len(calls))

        other, calls, _ = self.ask("https://example.test/a.png", urllib.error.URLError("down"))
        self.assertIsInstance(other, urllib.error.URLError)
        self.assertEqual([None], calls)


def track(name, duration, artist="Pink Floyd"):
    return types.SimpleNamespace(name=name, artist=artist, duration=duration)


PIGS = track("Pigs on the Wing 1", 85)
SHEEP = track("Sheep (Live from Portland - May 12, 1977)", 600)


class RightSongTests(unittest.TestCase):
    def setUp(self):
        self.folder = tempfile.mkdtemp()
        self.calls = []
        self.code = fetcher.ENOUGH
        self.saves = True

        def check_call(command, *args, **kwargs):
            self.calls.append(command)
            if self.saves:
                Path(self.folder, "temp_1.mp3").write_bytes(b"song")
            if self.code:
                raise subprocess.CalledProcessError(self.code, command)
            return 0

        patcher = mock.patch.object(subprocess, "check_call", check_call)
        patcher.start()
        self.addCleanup(patcher.stop)

    def download(self, tracks):
        fetcher.right_songs(tracks)
        command = ["yt-dlp", "ytsearch1:Pink Floyd - Sheep: Live Audio", "-x", "-o", f"{self.folder}/temp_1.%(ext)s"]
        return subprocess.check_call(command, cwd=self.folder)

    def test_a_song_is_the_first_result_of_about_its_own_length(self):
        self.assertEqual(0, self.download([PIGS, SHEEP]))

        command = self.calls[0]
        self.assertIn("ytsearch10:Pink Floyd - Sheep: Live Audio", command)
        self.assertEqual(
            [r"playlist_index=1 & title~='(?i)\bSheep\b' & duration>=360 & duration<=990",
             r"playlist_index=1 & channel~='(?i)\bPink\W*Floyd\b' & duration>=360 & duration<=990",
             r"title~='(?i)\bSheep\b' & title~='(?i)\bPink\W*Floyd\b' & duration>=360 & duration<=990",
             r"title~='(?i)\bSheep\b' & channel~='(?i)\bPink\W*Floyd\b' & duration>=360 & duration<=990"],
            [part for before, part in zip(command, command[1:]) if before == "--match-filters"])
        self.assertEqual("1", command[command.index("--max-downloads") + 1])

    def test_a_song_found_only_inside_something_longer_is_left_out(self):
        self.code, self.saves = 0, False

        with self.assertRaisesRegex(LookupError, "right length"):
            self.download([PIGS, SHEEP])

    def test_a_real_failure_is_still_a_failure(self):
        self.code = 1

        with self.assertRaises(subprocess.CalledProcessError):
            self.download([PIGS, SHEEP])

    def test_without_a_known_length_the_search_stays_as_it_was(self):
        self.code = 0

        for tracks in ([], [PIGS], [PIGS, track("Sheep", 0)]):
            self.assertEqual(0, self.download(tracks))

        self.assertTrue(all(command[1].startswith("ytsearch1:") and len(command) == 5 for command in self.calls))

    def test_a_name_without_letters_only_takes_the_first_result(self):
        self.assertEqual(["playlist_index=1 & duration>=60 & duration<=240"], fetcher.wanted(track("???", 100)))

    def test_only_the_song_s_own_name_has_to_be_in_the_title(self):
        for name in ("Yesterday - Remastered 2009", "Yesterday (feat. Someone)", "Yesterday feat. Someone",
                     "Yesterday, Pt. 2", "Yesterday \u2013 Live", "Yesterday [Live]"):
            self.assertIn(r"title~='(?i)\bYesterday\b'", fetcher.wanted(track(name, 100))[0])

        self.assertIn(r"title~='(?i)\bWe\W*ve\W*been\b'", fetcher.wanted(track("We\u2019ve been", 100))[0])
        self.assertIn(r"channel~='(?i)\bSigur\W*R\ws\b'", fetcher.wanted(track("Gold", 100, "Sigur R\u00f3s"))[1])

    def test_the_songs_come_from_the_album_that_was_read(self):
        tracks = ["old"]
        source = FakeSource(answer=types.SimpleNamespace(songs=[PIGS, SHEEP]))

        fetcher.patch(source, True, tracks)
        source.from_url(ALBUM)

        self.assertEqual([PIGS, SHEEP], tracks)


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
                mock.patch.object(sys, "argv", ["album_fetch"]), mock.patch.object(fetcher, "hold_start") as hold, \
                mock.patch.object(fetcher, "steady_covers") as steady, mock.patch.object(fetcher, "right_songs") as right, \
                contextlib.redirect_stdout(said):
            fetcher.run(ALBUM, "ann", True)

        hold.assert_called_once()
        steady.assert_called_once()
        self.assertEqual([272, 0, 0], [song.duration for song in right.call_args[0][0]])

        self.assertIn("Spotify did not answer", said.getvalue())
        self.assertTrue(said.getvalue().rstrip().endswith("AM|Arctic Monkeys|ann"))


@unittest.skipIf(sys.platform == "win32", "flock is Linux only")
class StartLockTests(unittest.TestCase):
    def test_the_next_download_waits_until_this_one_has_its_folder(self):
        import fcntl

        root = Path(tempfile.mkdtemp())
        work = root / "caligo_downloads"
        lock = root / "start"

        with mock.patch.object(fetcher, "WORK_ROOT", str(work)), mock.patch.object(fetcher, "START_LOCK", str(lock)), \
                mock.patch.object(os, "makedirs", os.makedirs), mock.patch.object(fetcher.time, "sleep") as sleep:
            handle = fetcher.hold_start()
            other = open(lock, "a")
            with self.assertRaises(BlockingIOError):
                fcntl.flock(other, fcntl.LOCK_EX | fcntl.LOCK_NB)

            os.makedirs(work)
            self.assertFalse(handle.closed)

            os.makedirs(work / "1700000000")
            self.assertTrue(handle.closed)
            sleep.assert_called_once_with(1.1)

            fcntl.flock(other, fcntl.LOCK_EX | fcntl.LOCK_NB)
            other.close()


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

    def test_a_download_runs_behind_the_site(self):
        _, popen = self.request({"query": ALBUM, "owner": "ann"})

        with mock.patch.object(fetcher.os, "nice", create=True) as nice:
            popen.call_args.kwargs["preexec_fn"]()

        nice.assert_called_once_with(10)

    def test_an_empty_request_is_refused(self):
        said, popen = self.request({"owner": "ann"})

        self.assertEqual(["ERROR: No query provided"], said)
        popen.assert_not_called()



SONG = b"s" * 145


class AgainTests(unittest.TestCase):
    def setUp(self):
        self.root = tempfile.mkdtemp()
        self.album = Path(self.root, "public_html", "mixtape", "panchiko-chimera")
        self.album.mkdir(parents=True)
        self.metadata = self.album / "metadata.json"
        self.metadata.write_text(json.dumps({"albumTitle": "Chimera", "albumArtist": "Panchiko", "tracks": [
            {"file": "glazing.mp3", "title": "Glazing"}, {"file": "chimera.mp3", "title": "Chimera"}]}, indent=4))
        (self.album / "glazing.mp3").write_bytes(b"two hours")
        os.utime(self.metadata, (1_000_000, 1_000_000))
        self.calls, self.code, self.saves = [], fetcher.ENOUGH, True

        def check_call(command, *args, **kwargs):
            self.calls.append(command)
            if self.saves:
                Path(command[command.index("-o") + 1].replace("%(ext)s", "mp3")).write_bytes(SONG)
            if self.code:
                raise subprocess.CalledProcessError(self.code, command)
            return 0

        for patcher in (mock.patch.object(subprocess, "check_call", check_call),
                        mock.patch.object(fetcher, "WORK_ROOT", str(Path(self.root, "work"))),
                        mock.patch.object(fetcher, "tag"),
                        mock.patch.object(fetcher, "length", side_effect=lambda path: len(Path(path).read_bytes()))):
            patcher.start()
            self.addCleanup(patcher.stop)
        self.addCleanup(os.chdir, os.getcwd())
        os.chdir(self.root)

    def again(self, **changes):
        entry = {"folder": "panchiko-chimera", "file": "glazing.mp3", "title": "Glazing", "artist": "Panchiko",
                 "seconds": 145}
        entry.update(changes)
        return fetcher.again(entry)

    def test_a_song_of_the_wrong_length_is_fetched_again_under_its_own_name(self):
        self.assertEqual("REPLACED panchiko-chimera/glazing.mp3: 9 s -> 145 s", self.again())

        self.assertEqual(SONG, (self.album / "glazing.mp3").read_bytes())
        self.assertEqual(["glazing.mp3", "metadata.json"], sorted(p.name for p in self.album.iterdir()))
        command = self.calls[0]
        self.assertIn("ytsearch10:Panchiko - Glazing Audio", command)
        self.assertEqual(fetcher.wanted(fetcher.song("Glazing", "Panchiko", duration=145)),
                         [part for before, part in zip(command, command[1:]) if before == "--match-filters"])
        self.assertEqual("1", command[command.index("--max-downloads") + 1])
        self.assertIn("--ignore-errors", command)
        self.assertGreater(self.metadata.stat().st_mtime, 1_000_000)
        self.assertEqual([], list(Path(self.root, "work").iterdir()))

    def test_the_old_file_stays_when_nothing_of_the_right_length_is_found(self):
        self.code, self.saves = 0, False

        self.assertEqual("KEPT panchiko-chimera/glazing.mp3: no recording of the right length was found", self.again())
        self.assertEqual(b"two hours", (self.album / "glazing.mp3").read_bytes())

        self.assertEqual(["ytsearch10:Panchiko - Glazing Audio", "ytsearch10:Panchiko Glazing", "scsearch10:Panchiko Glazing"],
                         [command[1] for command in self.calls])

        self.code = 1
        self.assertEqual("KEPT panchiko-chimera/glazing.mp3: the download failed (1)", self.again())
        self.assertEqual(b"two hours", (self.album / "glazing.mp3").read_bytes())
        self.assertEqual(1_000_000, self.metadata.stat().st_mtime)

    def test_a_plain_search_is_tried_when_the_first_finds_nothing(self):
        def check_call(command, *args, **kwargs):
            self.calls.append(command)
            if command[1] == "ytsearch10:Panchiko Glazing":
                Path(command[command.index("-o") + 1].replace("%(ext)s", "mp3")).write_bytes(SONG)
            return 0

        with mock.patch.object(subprocess, "check_call", check_call):
            self.assertEqual("REPLACED panchiko-chimera/glazing.mp3: 9 s -> 145 s", self.again())

        self.assertEqual(["ytsearch10:Panchiko - Glazing Audio", "ytsearch10:Panchiko Glazing"],
                         [command[1] for command in self.calls])

    def test_a_failed_search_still_tries_the_plain_one(self):
        def check_call(command, *args, **kwargs):
            self.calls.append(command)
            if command[1] == "ytsearch10:Panchiko Glazing":
                Path(command[command.index("-o") + 1].replace("%(ext)s", "mp3")).write_bytes(SONG)
                raise subprocess.CalledProcessError(fetcher.ENOUGH, command)
            raise subprocess.CalledProcessError(1, command)

        with mock.patch.object(subprocess, "check_call", check_call):
            self.assertEqual("REPLACED panchiko-chimera/glazing.mp3: 9 s -> 145 s", self.again())

        self.assertEqual(2, len(self.calls))

    def test_a_file_left_by_a_failed_download_is_not_used(self):
        def check_call(command, *args, **kwargs):
            self.calls.append(command)
            if command[1] == "ytsearch10:Panchiko - Glazing Audio":
                Path(command[command.index("-o") + 1].replace("%(ext)s", "mp3")).write_bytes(b"half")
                raise subprocess.CalledProcessError(1, command)
            return 0

        with mock.patch.object(subprocess, "check_call", check_call):
            self.assertEqual("KEPT panchiko-chimera/glazing.mp3: the download failed (1)", self.again())

        self.assertEqual(b"two hours", (self.album / "glazing.mp3").read_bytes())
        self.assertEqual(1_000_000, self.metadata.stat().st_mtime)

    def test_soundcloud_is_tried_when_youtube_has_nothing(self):
        def check_call(command, *args, **kwargs):
            self.calls.append(command)
            if command[1].startswith("scsearch10:"):
                Path(command[command.index("-o") + 1].replace("%(ext)s", "mp3")).write_bytes(SONG)
            return 0

        with mock.patch.object(subprocess, "check_call", check_call):
            self.assertEqual("REPLACED panchiko-chimera/glazing.mp3: 9 s -> 145 s", self.again())

        self.assertEqual("scsearch10:Panchiko Glazing", self.calls[-1][1])
        self.assertEqual(3, len(self.calls))
        rules = fetcher.wanted(fetcher.song("Glazing", "Panchiko", duration=145))
        self.assertEqual(rules[1:], [part for before, part in zip(self.calls[-1], self.calls[-1][1:]) if before == "--match-filters"])
        self.assertTrue(all("Panchiko" in rule for rule in rules[1:]))

    def test_a_download_shorter_than_the_song_is_not_used(self):
        def check_call(command, *args, **kwargs):
            self.calls.append(command)
            Path(command[command.index("-o") + 1].replace("%(ext)s", "mp3")).write_bytes(b"p" * 30)
            raise subprocess.CalledProcessError(fetcher.ENOUGH, command)

        with mock.patch.object(subprocess, "check_call", check_call):
            self.assertEqual("KEPT panchiko-chimera/glazing.mp3: no recording of the right length was found", self.again())

        self.assertEqual(b"two hours", (self.album / "glazing.mp3").read_bytes())
        self.assertEqual(3, len(self.calls))

    def test_a_missing_song_is_added_at_its_place_in_the_album(self):
        result = self.again(file="zinc-spark.mp3", title="Zinc Spark", seconds=175, position=1)

        self.assertEqual("ADDED panchiko-chimera/zinc-spark.mp3: 145 s", result)
        self.assertEqual(["Glazing", "Zinc Spark", "Chimera"],
                         [track["title"] for track in json.loads(self.metadata.read_text())["tracks"]])
        self.assertEqual("SKIPPED panchiko-chimera/zinc-spark.mp3: already there",
                         self.again(file="zinc-spark.mp3", title="Zinc Spark", seconds=175, position=1))

    def test_what_is_not_a_song_of_the_library_is_left_alone(self):
        for changes in ({"folder": ".."}, {"folder": "a/b"}, {"file": "metadata.json"}, {"title": ""},
                        {"artist": None}, {"file": "missing.mp3"}, {"folder": "no-such-album"}, {"seconds": 0}):
            self.assertTrue(self.again(**changes).startswith("SKIPPED"), changes)

        self.assertEqual([], self.calls)
        self.assertEqual(b"two hours", (self.album / "glazing.mp3").read_bytes())

    def test_a_file_that_cannot_be_replaced_stays_as_it_was(self):
        replace = os.replace

        def busy(source, target):
            if str(target).endswith(".mp3"):
                raise PermissionError(13, "Permission denied")
            return replace(source, target)

        with mock.patch.object(os, "replace", busy):
            self.assertEqual("KEPT panchiko-chimera/glazing.mp3: the file could not be replaced (Permission denied)",
                             self.again())

        self.assertEqual(["glazing.mp3", "metadata.json"], sorted(p.name for p in self.album.iterdir()))
        self.assertEqual(b"two hours", (self.album / "glazing.mp3").read_bytes())
        self.assertEqual(1_000_000, self.metadata.stat().st_mtime)

    def test_one_song_that_breaks_does_not_stop_the_rest(self):
        entries = [{"folder": "panchiko-chimera", "file": "glazing.mp3"}, "not an entry",
                   {"folder": "panchiko-chimera", "file": "chimera.mp3"}]
        printed = io.StringIO()
        with mock.patch.object(fetcher, "again", side_effect=[ValueError("broken"), "SKIPPED the last one"]), \
                mock.patch.object(os, "nice", create=True), mock.patch.dict(os.environ), \
                mock.patch.object(sys, "stdin", io.StringIO(json.dumps(entries))), \
                contextlib.redirect_stdout(printed):
            fetcher.again_all()

        self.assertEqual(["KEPT panchiko-chimera/glazing.mp3: ValueError",
                          "SKIPPED: an entry needs folder, file, title and artist", "SKIPPED the last one"],
                         printed.getvalue().splitlines())


if __name__ == "__main__":
    unittest.main()
