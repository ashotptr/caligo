import contextlib
import importlib.machinery
import importlib.util
import io
import json
import os
import tempfile
import unittest
from pathlib import Path
from unittest import mock

SCRIPT = Path(__file__).with_name("licensed_fetch")
MP3 = b"\xff\xfb\x90\x00" + b"\x00" * 2048


def load():
    loader = importlib.machinery.SourceFileLoader("licensed_fetch", str(SCRIPT))
    spec = importlib.util.spec_from_loader("licensed_fetch", loader)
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


def address(ip):
    return [(2, 1, 6, "", (ip, 443))]


class LicensedFetchTests(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp())
        (self.root / "public_html" / "mixtape").mkdir(parents=True)
        self.previous = os.getcwd()
        os.chdir(self.root)

    def tearDown(self):
        os.chdir(self.previous)

    def run_album(self, request):
        output = io.BytesIO()
        wrapper = io.TextIOWrapper(output)
        with contextlib.redirect_stdout(wrapper):
            fetcher.fetch_album(request)
        wrapper.detach()
        return lines(output)

    def request(self, **changes):
        album = {
            "title": "Open Album", "artist": "Free Band", "owner": "ann",
            "licence": {"name": "CC BY 4.0", "url": "https://creativecommons.org/licenses/by/4.0/"},
            "attribution": "Free Band, on Jamendo",
            "source": {"name": "Jamendo", "url": "https://www.jamendo.com/album/1"},
            "tracks": [{"url": "https://storage.jamendo.com/one.mp3", "title": "One"},
                       {"url": "https://storage.jamendo.com/two.mp3", "title": "Two"}]}
        album.update(changes)
        return album

    def test_only_the_allowed_music_sites_pass(self):
        self.assertTrue(fetcher.allowed_host("prod-1.storage.jamendo.com"))
        self.assertTrue(fetcher.allowed_host("archive.org"))
        self.assertFalse(fetcher.allowed_host("jamendo.com.example.org"))
        self.assertFalse(fetcher.allowed_host("evil-jamendo.com"))

    def test_links_must_be_https_and_point_at_public_servers(self):
        with mock.patch.object(fetcher.socket, "getaddrinfo", return_value=address("93.184.216.34")):
            self.assertEqual(fetcher.vet("https://storage.jamendo.com/a.mp3?x=1")[1:], ("93.184.216.34", 443, "/a.mp3?x=1"))
            with self.assertRaises(ValueError):
                fetcher.vet("http://storage.jamendo.com/a.mp3")
            with self.assertRaises(ValueError):
                fetcher.vet("https://example.org/a.mp3")
        for private in ("127.0.0.1", "10.0.0.5", "169.254.169.254", "::1"):
            with mock.patch.object(fetcher.socket, "getaddrinfo", return_value=address(private)):
                with self.assertRaises(ValueError):
                    fetcher.vet("https://storage.jamendo.com/a.mp3")

    def test_an_album_is_saved_with_its_licence_and_a_plain_cover(self):
        def fake_fetch(url, target, limit):
            Path(target).write_bytes(MP3 if url.endswith("one.mp3") else b"<html>not music</html>")
            return 10

        with mock.patch.object(fetcher, "fetch", side_effect=fake_fetch):
            output = self.run_album(self.request())

        folder = self.root / "public_html" / "mixtape" / "free-band-open-album"
        metadata = json.loads((folder / "metadata.json").read_text(encoding="utf-8"))

        self.assertEqual(output[-1], "SUCCESS. Album ready at: free-band-open-album")
        self.assertIn("   Failed: the file is not an mp3", output)
        self.assertEqual(metadata["tracks"], [{"file": "01-one.mp3", "title": "One"}])
        self.assertEqual(metadata["owners"], ["ann"])
        self.assertEqual(metadata["licence"]["name"], "CC BY 4.0")
        self.assertEqual(metadata["source"]["url"], "https://www.jamendo.com/album/1")
        self.assertEqual((folder / "a.png").read_bytes()[:4], b"\x89PNG")

    @unittest.skipUnless(os.name == "posix", "file modes are a Linux thing")
    def test_a_saved_album_is_readable_by_the_api(self):
        def fake_fetch(url, target, limit):
            Path(target).write_bytes(MP3)
            return 10

        with mock.patch.object(fetcher, "fetch", side_effect=fake_fetch):
            self.run_album(self.request())

        folder = self.root / "public_html" / "mixtape" / "free-band-open-album"

        self.assertEqual(folder.stat().st_mode & 0o777, 0o755)
        for path in folder.iterdir():
            self.assertTrue(path.stat().st_mode & 0o004, path.name)

    def test_an_album_that_exists_only_gains_an_owner(self):
        folder = self.root / "public_html" / "mixtape" / "free-band-open-album"
        folder.mkdir()
        (folder / "metadata.json").write_text(json.dumps({"albumTitle": "Open Album", "owners": ["bob"]}), encoding="utf-8")

        with mock.patch.object(fetcher, "fetch") as fetch:
            output = self.run_album(self.request())

        fetch.assert_not_called()
        self.assertEqual(output[-1], "   User 'ann' added to owners.")
        self.assertEqual(json.loads((folder / "metadata.json").read_text(encoding="utf-8"))["owners"], ["bob", "ann"])

    def test_a_licence_is_required(self):
        output = self.run_album(self.request(licence={}))

        self.assertTrue(output[-1].startswith("FAILURE:"))


if __name__ == "__main__":
    unittest.main()
