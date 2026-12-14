import contextlib
import importlib.machinery
import importlib.util
import io
import json
import os
import tempfile
import unittest
from pathlib import Path

SCRIPT = Path(__file__).with_name("music_admin")


def load():
    loader = importlib.machinery.SourceFileLoader("music_admin", str(SCRIPT))
    spec = importlib.util.spec_from_loader("music_admin", loader)
    module = importlib.util.module_from_spec(spec)
    loader.exec_module(module)
    return module


admin = load()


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


class MusicAdminTests(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp())
        self.removed = self.root / "removed"
        self.album = self.root / "public_html" / "mixtape" / "band-record"
        self.music = self.root / "public_html" / "music"
        self.album.mkdir(parents=True)
        self.music.mkdir(parents=True)
        (self.album / "one.mp3").write_bytes(b"1" * 2000)
        (self.album / "two.mp3").write_bytes(b"2" * 3000)
        (self.album / "cover.png").write_bytes(b"png")
        (self.album / "metadata.json").write_text(json.dumps({
            "albumTitle": "Récord", "albumArtist": "Band", "coverFile": "cover.png",
            "tracks": [{"file": "one.mp3", "title": "One"}, {"file": "two.mp3", "title": "Two"}]}), encoding="utf-8")
        ours = admin.radio_name("Band", "Récord", "One")
        mangled = admin.radio_name("Band", "Récord".encode("utf-8").decode("latin-1"), "Two")
        self.entries = [
            {"file": ours, "artist": "Band", "album": "Récord", "title": "One"},
            {"file": mangled, "artist": "Band", "album": "RÃ©cord", "title": "Two"},
            {"file": "keep.mp3", "artist": "Other", "album": "Else", "title": "Stay"}]
        for entry in self.entries:
            (self.music / entry["file"]).write_bytes(b"mp3")
        (self.music / "playlist.json").write_text(json.dumps(self.entries), encoding="utf-8")
        self.previous = os.getcwd()
        os.chdir(self.root)
        admin.REMOVED = str(self.removed)

    def tearDown(self):
        os.chdir(self.previous)

    def run_action(self, action, *args):
        output = io.BytesIO()
        wrapper = io.TextIOWrapper(output)
        with contextlib.redirect_stdout(wrapper):
            action(*args)
        wrapper.detach()
        return lines(output)

    def test_credit_sets_the_real_artists_on_disk_and_on_the_radio(self):
        said = self.run_action(admin.credit, "band-record", [" Lady Gaga ", "Bradley Cooper", "lady gaga", ""])

        joined = "Lady Gaga" + admin.SEPARATOR + "Bradley Cooper"
        self.assertIn("CREDIT " + joined, said)
        metadata = json.loads((self.album / "metadata.json").read_text(encoding="utf-8"))
        self.assertEqual(metadata["albumArtist"], joined)
        entries = json.loads((self.music / "playlist.json").read_text(encoding="utf-8"))
        self.assertEqual([entry["artist"] for entry in entries], [joined, joined, "Other"])
        self.assertEqual(sorted(path.name for path in self.music.iterdir()),
                         sorted([entry["file"] for entry in self.entries] + ["playlist.json"]))

    def test_credit_refuses_an_empty_list_and_changes_nothing(self):
        said = self.run_action(admin.credit, "band-record", ["  "])

        self.assertTrue(any(line.startswith("ERROR") for line in said))
        metadata = json.loads((self.album / "metadata.json").read_text(encoding="utf-8"))
        self.assertEqual(metadata["albumArtist"], "Band")

    def put_station_on_air(self):
        (self.music / "playlist.original.json").write_text(json.dumps(self.entries), encoding="utf-8")
        copies = self.music / "station" / "3-20261210"
        copies.mkdir(parents=True)
        (copies / "a1.mp3").write_bytes(b"mp3")
        station = [
            {"file": "station/3-20261210/a1.mp3", "artist": "Band", "album": "Record", "title": "One",
             "source": "mixtape/band-record/one.mp3"},
            {"file": "keep.mp3", "artist": "Other", "album": "Else", "title": "Stay"}]
        (self.music / "playlist.json").write_text(json.dumps(station), encoding="utf-8")
        return copies

    def test_remove_clears_the_station_on_air_and_the_original_list(self):
        copies = self.put_station_on_air()

        output = self.run_action(admin.remove, "band-record", 7)

        self.assertIn("> Took 3 songs off the radio rotation.", output)
        self.assertEqual([entry["file"] for entry in json.loads((self.music / "playlist.json").read_text(encoding="utf-8"))],
                         ["keep.mp3"])
        self.assertEqual(json.loads((self.music / "playlist.original.json").read_text(encoding="utf-8")), self.entries[2:])
        self.assertEqual(list(copies.iterdir()), [])
        self.assertTrue((self.music / "keep.mp3").exists())

    def test_credit_reaches_the_station_on_air_and_the_original_list(self):
        self.put_station_on_air()

        self.run_action(admin.credit, "band-record", ["Lady Gaga", "Bradley Cooper"])

        joined = "Lady Gaga" + admin.SEPARATOR + "Bradley Cooper"
        original = json.loads((self.music / "playlist.original.json").read_text(encoding="utf-8"))
        on_air = json.loads((self.music / "playlist.json").read_text(encoding="utf-8"))
        self.assertEqual([entry["artist"] for entry in original], [joined, joined, "Other"])
        self.assertEqual([entry["artist"] for entry in on_air], ["Lady Gaga", "Other"])

    def test_radio_names_match_add_to_radio(self):
        self.assertEqual(admin.radio_name("Arctic Monkeys", "AM", "No. 1 Party Anthem"), "4a7f2072074f0258.mp3")

    def test_preview_counts_files_and_radio_songs(self):
        [result] = self.run_action(admin.preview, "band-record")
        facts = json.loads(result.removeprefix("RESULT "))

        self.assertTrue(facts["exists"])
        self.assertEqual(facts["files"], 4)
        self.assertEqual(facts["radio"], ["One", "Two"])
        self.assertEqual(facts["metadata"]["albumTitle"], "Récord")

    def test_remove_archives_deletes_and_clears_the_radio(self):
        output = self.run_action(admin.remove, "band-record", 7)

        self.assertEqual(output[-1], "SUCCESS. Removed band-record.")
        self.assertFalse(self.album.exists())
        self.assertEqual(sorted(path.name for path in (self.removed / "7").iterdir()), ["cover.png", "metadata.json"])
        self.assertEqual(json.loads((self.music / "playlist.json").read_text(encoding="utf-8")), self.entries[2:])
        self.assertEqual(sorted(path.name for path in self.music.iterdir()), ["keep.mp3", "playlist.json"])

    def test_removing_twice_is_harmless(self):
        self.run_action(admin.remove, "band-record", 7)
        output = self.run_action(admin.remove, "band-record", 7)

        self.assertIn("> The album folder was already gone.", output)
        self.assertEqual(output[-1], "SUCCESS. Removed band-record.")
        self.assertTrue((self.removed / "7" / "metadata.json").exists())

    def test_publishing_drops_the_owners_and_keeps_the_rest(self):
        metadata = self.album / "metadata.json"
        album = json.loads(metadata.read_text(encoding="utf-8"))
        metadata.write_text(json.dumps({**album, "owners": ["ann"]}), encoding="utf-8")

        first = self.run_action(admin.publish, "band-record")
        second = self.run_action(admin.publish, "band-record")

        self.assertEqual(first, ["SUCCESS. Published band-record."])
        self.assertEqual(second, ["SUCCESS. band-record was already public."])
        self.assertEqual(json.loads(metadata.read_text(encoding="utf-8")), album)

    @unittest.skipUnless(os.name == "posix", "file modes are a Linux thing")
    def test_published_metadata_stays_readable_by_the_api(self):
        metadata = self.album / "metadata.json"
        album = json.loads(metadata.read_text(encoding="utf-8"))
        metadata.write_text(json.dumps({**album, "owners": ["ann"]}), encoding="utf-8")

        self.run_action(admin.publish, "band-record")

        self.assertEqual(metadata.stat().st_mode & 0o777, 0o644)

    def test_an_album_without_metadata_is_left_alone(self):
        (self.album / "metadata.json").unlink()

        output = self.run_action(admin.remove, "band-record", 8)

        self.assertTrue(output[-1].startswith("ERROR:"))
        self.assertTrue(self.album.exists())


if __name__ == "__main__":
    unittest.main()
