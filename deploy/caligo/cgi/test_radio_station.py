import contextlib
import importlib.machinery
import importlib.util
import io
import json
import os
import sys
import tempfile
import unittest
from pathlib import Path

SCRIPT = Path(__file__).with_name("radio_station")

FAKE_TOOL = """#!{python}
import sys
args = dict(zip(sys.argv[1::2], sys.argv[2::2]))
value = 0xcbf29ce484222325
for part in (args["-a"], args["-l"], args["-t"]):
    for octet in part.encode("utf-8") + b"|":
        value ^= octet
        value = (value * 0x100000001b3) & 0xFFFFFFFFFFFFFFFF
if "broken" not in open(args["-f"], "rb").read().decode("latin-1"):
    with open(args["-o"] + "/%x.mp3" % value, "wb") as target:
        target.write(b"m" * 2048)
"""


def load():
    loader = importlib.machinery.SourceFileLoader("radio_station", str(SCRIPT))
    spec = importlib.util.spec_from_loader("radio_station", loader)
    module = importlib.util.module_from_spec(spec)
    loader.exec_module(module)
    return module


station = load()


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


class RadioStationTests(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp())
        self.album = self.root / "public_html" / "mixtape" / "band-record"
        self.music = self.root / "public_html" / "music"
        self.album.mkdir(parents=True)
        self.music.mkdir(parents=True)
        (self.album / "one.opus").write_bytes(b"1" * 4000)
        (self.album / "two.opus").write_bytes(b"broken" * 100)
        (self.music / "old.mp3").write_bytes(b"o" * 3000)
        self.original = [{"file": "old.mp3", "artist": "Old", "album": "Radio", "title": "Old Song"}]
        (self.music / "playlist.json").write_text(json.dumps(self.original), encoding="utf-8")
        tool = self.root / "add_to_radio"
        tool.write_text(FAKE_TOOL.format(python=sys.executable), encoding="utf-8")
        tool.chmod(0o755)
        station.TOOL = str(tool)
        station.MARGIN = 0
        station.LOCK = str(self.root / "station.lock")
        self.previous = os.getcwd()
        os.chdir(self.root)

    def tearDown(self):
        os.chdir(self.previous)

    def run_action(self, action, *args):
        output = io.BytesIO()
        wrapper = io.TextIOWrapper(output)
        with contextlib.redirect_stdout(wrapper):
            action(*args)
        wrapper.detach()
        return lines(output)

    def playlist(self):
        return json.loads((self.music / "playlist.json").read_text(encoding="utf-8"))

    def stations(self):
        folder = self.music / "station"
        return sorted(path.name for path in folder.iterdir()) if folder.is_dir() else []

    def tracks(self, *names):
        return [{"source": "mixtape", "folder": "band-record", "file": name, "artist": "Band",
                 "album": "Record", "title": name.split(".")[0].title()} for name in names]

    def test_a_station_goes_on_air_with_converted_and_kept_songs(self):
        said = self.run_action(station.publish, 3, "Night drive", self.tracks("one.opus") + [
            {"source": "music", "file": "old.mp3", "artist": "Old", "album": "Radio", "title": "Old Song"}])

        self.assertIn(">> Queueing 1 tracks", said)
        self.assertIn("[1/1] Converting: One", said)
        self.assertTrue(said[-1].startswith("SUCCESS. Night drive is on air with 2 songs"))
        playlist = self.playlist()
        self.assertEqual(playlist[0]["file"], "old.mp3")
        converted = playlist[1]["file"]
        self.assertTrue(converted.startswith("station/3-"))
        self.assertEqual(playlist[1]["source"], "mixtape/band-record/one.opus")
        self.assertTrue((self.music / converted).is_file())
        self.assertEqual(json.loads((self.music / "playlist.original.json").read_text(encoding="utf-8")), self.original)
        on_air = json.loads((self.music / "station.json").read_text(encoding="utf-8"))
        self.assertEqual((on_air["id"], on_air["name"], on_air["songs"]), (3, "Night drive", 2))
        self.assertEqual(len(self.stations()), 1)
        self.assertFalse(self.stations()[0].endswith(".tmp"))

    def test_the_next_station_replaces_the_files_of_the_last_one(self):
        self.run_action(station.publish, 3, "Night drive", self.tracks("one.opus"))
        first = self.stations()

        self.run_action(station.publish, 4, "Morning", self.tracks("one.opus"))

        self.assertEqual(len(self.stations()), 1)
        self.assertNotEqual(self.stations(), first)
        self.assertTrue(self.stations()[0].startswith("4-"))
        self.assertEqual(json.loads((self.music / "playlist.original.json").read_text(encoding="utf-8")), self.original)

    def test_the_original_radio_comes_back_and_station_files_go(self):
        self.run_action(station.publish, 3, "Night drive", self.tracks("one.opus"))

        said = self.run_action(station.original)

        self.assertEqual(said[-1], "SUCCESS. The original radio is on air.")
        self.assertEqual(self.playlist(), self.original)
        self.assertFalse((self.music / "playlist.original.json").exists())
        self.assertFalse((self.music / "station.json").exists())
        self.assertEqual(self.stations(), [])

    def test_a_song_that_cant_be_converted_is_left_out(self):
        said = self.run_action(station.publish, 3, "Night drive", self.tracks("one.opus", "two.opus"))

        self.assertIn("> Left out Two: it couldn't be converted.", said)
        self.assertEqual([entry["title"] for entry in self.playlist()], ["One"])

    def test_nothing_changes_without_enough_disk_space(self):
        station.MARGIN = 1 << 60
        try:
            said = self.run_action(station.publish, 3, "Night drive", self.tracks("one.opus"))
        finally:
            station.MARGIN = 0

        self.assertTrue(said[-1].startswith("ERROR: not enough disk space"))
        self.assertEqual(self.playlist(), self.original)
        self.assertFalse((self.music / "station.json").exists())
        self.assertEqual(self.stations(), [])

    def test_paths_that_leave_the_library_are_refused(self):
        said = self.run_action(station.publish, 3, "Night drive", [
            {"source": "mixtape", "folder": "..", "file": "passwd"},
            {"source": "music", "file": "../playlist.json"}])

        self.assertEqual(said[-1], "ERROR: none of the station's songs were found.")
        self.assertEqual(self.playlist(), self.original)

    def test_a_restore_without_the_saved_list_keeps_the_station(self):
        self.run_action(station.publish, 3, "Night drive", self.tracks("one.opus"))
        (self.music / "playlist.original.json").unlink()

        said = self.run_action(station.original)

        self.assertTrue(said[-1].startswith("ERROR"))
        self.assertTrue((self.music / "station.json").exists())
        self.assertEqual(len(self.stations()), 1)


if __name__ == "__main__":
    unittest.main()
