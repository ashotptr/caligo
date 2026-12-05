import json
import urllib.error
import urllib.parse
from datetime import UTC, datetime, timedelta

import pytest
from fastapi.testclient import TestClient
from sqlalchemy import create_engine, event, select, text, update

from caligo_ml.service import gather
from caligo_ml.service.app import app
from caligo_ml.service.settings import Settings
from caligo_ml.service.store import connect, lyrics

SITE = "https://caligo.example.test"
SYNCED = "[00:01.00] First line\n[00:04.50] Second line"


class State:
    def __init__(self, engine, catalog, settings):
        self.engine = engine
        self.catalog = catalog
        self.settings = settings


class Clock:
    def __init__(self):
        self.now = 0.0
        self.slept = []

    def monotonic(self):
        return self.now

    def sleep(self, seconds):
        self.slept.append(seconds)
        self.now += seconds


def catalog(folder):
    engine = create_engine("sqlite://")

    @event.listens_for(engine, "connect")
    def attach(connection, _):
        connection.execute(f"ATTACH DATABASE '{(folder / 'catalog.db').as_posix()}' AS streamingservice")

    tables = [
        "CREATE TABLE streamingservice.content (content_id INTEGER PRIMARY KEY, title TEXT, duration REAL)",
        "CREATE TABLE streamingservice.song "
        "(song_id INTEGER PRIMARY KEY, content_id INTEGER, audio_uri TEXT, lyrics TEXT)",
        "CREATE TABLE streamingservice.artist (artist_id INTEGER PRIMARY KEY, name TEXT)",
        "CREATE TABLE streamingservice.songartist (song_id INTEGER, artist_id INTEGER, role TEXT)",
        "CREATE TABLE streamingservice.album (album_id INTEGER PRIMARY KEY, title TEXT)",
        "CREATE TABLE streamingservice.albumsong (album_id INTEGER, song_id INTEGER)",
        "CREATE TABLE streamingservice.single (single_id INTEGER PRIMARY KEY, title TEXT)",
        "CREATE TABLE streamingservice.singlesong (single_id INTEGER, song_id INTEGER)",
        "CREATE TABLE streamingservice.musicremoval (removal_id INTEGER PRIMARY KEY, status TEXT)",
        "CREATE TABLE streamingservice.musicremovalitem (removal_id INTEGER, song_id INTEGER, content_id INTEGER)",
    ]
    rows = [
        "INSERT INTO streamingservice.artist VALUES (1, 'Band'), (2, 'Guest')",
        "INSERT INTO streamingservice.album VALUES (1, 'Record')",
        "INSERT INTO streamingservice.single VALUES (1, 'Loose')",
        "INSERT INTO streamingservice.content VALUES (10, 'Song One', 3.5), (11, 'Song Two', 2.0), "
        "(12, 'Own Words', 3.0), (13, 'Taken Away', 3.0), (14, 'Secret', 3.0), (15, 'Alone', 2.5)",
        "INSERT INTO streamingservice.song VALUES (1, 10, '/mixtape/band-record/one.mp3', NULL), "
        "(2, 11, '/mixtape/band-record/two.mp3', NULL), (3, 12, '/mixtape/band-record/three.mp3', 'Written here'), "
        "(4, 13, '/mixtape/band-record/four.mp3', NULL), (5, 14, '/mixtape/hidden-tape/five.mp3', NULL), "
        "(6, 15, '/mixtape/band-loose/six.mp3', NULL)",
        "INSERT INTO streamingservice.songartist VALUES (1, 2, 'featured'), (1, 1, 'primary'), (2, 1, 'primary'), "
        "(3, 1, 'primary'), (4, 1, 'primary'), (5, 1, 'primary'), (6, 1, 'primary')",
        "INSERT INTO streamingservice.albumsong VALUES (1, 1), (1, 2), (1, 3), (1, 4)",
        "INSERT INTO streamingservice.singlesong VALUES (1, 6)",
        "INSERT INTO streamingservice.musicremoval VALUES (1, 'removed')",
        "INSERT INTO streamingservice.musicremovalitem VALUES (1, 4, 13)",
    ]
    with engine.begin() as connection:
        for statement in tables + rows:
            connection.execute(text(statement))
    return engine


def music(folder):
    root = folder / "music"
    for album, files in {"band-record": ["one", "two", "three", "four"], "hidden-tape": ["five"],
                         "band-loose": ["six"]}.items():
        (root / "mixtape" / album).mkdir(parents=True)
        for name in files:
            (root / "mixtape" / album / f"{name}.mp3").write_bytes(b"ID3")
    (root / "mixtape" / "hidden-tape" / "metadata.json").write_text(json.dumps({"owners": ["someone"]}))
    return root


def lrclib(asked, answers):
    def get(url, agent, accept="application/json"):
        asked.append((url, agent))
        for prefix, body in answers.items():
            if url.startswith(prefix):
                if isinstance(body, int):
                    raise urllib.error.HTTPError(url, body, "no", None, None)
                return json.dumps(body)
        if url.startswith(f"{gather.LRCLIB}search?"):
            return "[]"
        raise urllib.error.HTTPError(url, 404, "not found", None, None)
    return get


def found_url(**query):
    return f"{gather.LRCLIB}get?{urllib.parse.urlencode(query)}"


ANSWERS = {
    found_url(track_name="Song One", artist_name="Band", album_name="Record", duration=210): {
        "trackName": "Song One", "artistName": "Band", "duration": 211, "instrumental": False,
        "plainLyrics": "First line\nSecond line", "syncedLyrics": SYNCED},
    f"{gather.LRCLIB}search?{urllib.parse.urlencode({'track_name': 'Song Two', 'artist_name': 'Band'})}": [
        {"trackName": "Song Two", "artistName": "Someone Else", "duration": 120, "plainLyrics": "Wrong"},
        {"trackName": "song two", "artistName": "BAND", "duration": 300, "plainLyrics": "Too long"},
        {"trackName": "Song Two", "artistName": "Band", "duration": 121, "instrumental": True,
         "plainLyrics": None, "syncedLyrics": None}],
}


@pytest.fixture
def database(tmp_path):
    return f"sqlite:///{(tmp_path / 'caligoml.db').as_posix()}"


@pytest.fixture
def state(tmp_path, database):
    root = music(tmp_path)
    settings = Settings(root=tmp_path, database_url=database, music_root=root, catalog_url=None, schedule=False,
                        site_url=SITE)
    return State(connect(database), catalog(tmp_path), settings)


def stored(state):
    with state.engine.connect() as connection:
        return {row["content_id"]: row for row in connection.execute(select(lyrics)).mappings()}


def test_lyrics_come_from_lrclib_for_public_songs_only(state):
    asked, clock = [], Clock()

    result = gather.gather_lyrics(state, get=lrclib(asked, ANSWERS), clock=clock)
    rows = stored(state)

    assert set(rows) == {10, 11, 15}
    assert rows[10]["synced"] == SYNCED and rows[10]["plain"] == "First line\nSecond line" and rows[10]["found"]
    assert rows[10]["path"] == "mixtape/band-record/one.mp3"
    assert rows[11]["instrumental"] and rows[11]["found"] and rows[11]["plain"] is None
    assert not rows[15]["found"]
    assert result == {"songs": 3, "found": 2, "missing": 1, "failed": 0, "stopped_early": False}
    assert all(agent == f"Caligo/1.0 (+{SITE})" for _, agent in asked)
    assert all("Secret" not in url and "Taken" not in url and "Own" not in url for url, _ in asked)
    assert clock.slept == [pytest.approx(gather.LYRICS_PAUSE)] * (len(asked) - 1)


def test_found_lyrics_are_kept_and_misses_wait_thirty_days(state):
    gather.gather_lyrics(state, get=lrclib([], ANSWERS), clock=Clock())
    again = []

    gather.gather_lyrics(state, get=lrclib(again, ANSWERS), clock=Clock())
    assert again == []

    with state.engine.begin() as connection:
        connection.execute(update(lyrics).where(lyrics.c.content_id == 15)
                           .values(checked_at=datetime.now(UTC) - timedelta(days=31)))
    later = []
    gather.gather_lyrics(state, get=lrclib(later, ANSWERS), clock=Clock())

    assert [urllib.parse.unquote_plus(url) for url, _ in later] == [
        f"{gather.LRCLIB}get?track_name=Alone&artist_name=Band&album_name=Loose&duration=150",
        f"{gather.LRCLIB}search?track_name=Alone&artist_name=Band"]


def test_a_busy_lrclib_stops_the_run(state):
    result = gather.gather_lyrics(state, get=lrclib([], {gather.LRCLIB: 429}), clock=Clock())

    assert result["stopped_early"] and result["failed"] == 1 and stored(state) == {}


def test_without_a_catalog_nothing_is_gathered(state):
    quiet = State(state.engine, None, state.settings)

    assert "skipped" in gather.gather_lyrics(quiet, get=lrclib([], ANSWERS))


def test_lyrics_are_served_only_while_the_song_is_public(state, tmp_path, database, monkeypatch):
    gather.gather_lyrics(state, get=lrclib([], ANSWERS), clock=Clock())
    with state.engine.begin() as connection:
        connection.execute(lyrics.insert().values(content_id=14, path="mixtape/hidden-tape/five.mp3", plain="Hidden",
                                                  synced=None, instrumental=False, found=True,
                                                  checked_at=datetime.now(UTC)))
    (state.settings.music_root / "mixtape" / "band-record" / "two.mp3").unlink()
    monkeypatch.setenv("ML_ROOT", str(tmp_path))
    monkeypatch.setenv("ML_DATABASE_URL", database)
    monkeypatch.setenv("ML_MUSIC_ROOT", str(state.settings.music_root))
    monkeypatch.setenv("ML_SCHEDULE", "off")
    monkeypatch.delenv("ML_CATALOG_DATABASE_URL", raising=False)

    with TestClient(app) as client:
        song = client.get("/lyrics/10")
        statuses = [client.get(f"/lyrics/{content_id}").status_code for content_id in (11, 14, 15, 99)]

    assert song.status_code == 200
    assert song.json() == {"plain": "First line\nSecond line", "synced": SYNCED, "instrumental": False,
                           "sourceName": "LRCLIB", "sourceUrl": "https://lrclib.net"}
    assert statuses == [404, 404, 404, 404]
