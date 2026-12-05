import json
import math
import urllib.error
import urllib.parse
from datetime import UTC, datetime, timedelta

import numpy as np
import pytest
from fastapi.testclient import TestClient
from sqlalchemy import create_engine, event, insert, select, text, update

from caligo_ml.service import gather, love
from caligo_ml.service.app import app
from caligo_ml.service.settings import Settings
from caligo_ml.service.store import artist_info, connect, love_predictions, outside_artists, outside_tracks

SITE = "https://caligo.example.test"
NAMES = {1: "Aurora Line", 2: "Basalt", 3: "Cinder", 4: "Unknown", 5: "Secret Act", 6: "Obsidian"}


class State:
    def __init__(self, engine, catalog, settings):
        self.engine = engine
        self.catalog = catalog
        self.settings = settings


class Clock:
    def __init__(self):
        self.now = 0.0

    def monotonic(self):
        return self.now

    def sleep(self, seconds):
        self.now += seconds


def day(number):
    return datetime(2026, 1, number, 12)


def listeners():
    people = [(1 + index, f"a{index}@demo.invalid", [101, 102, 103, 104, 105, 106 + index % 3]) for index in range(10)]
    for index in range(6):
        people.append((11 + index, f"b{index}@example.test", [201, 202, 203, 204, 205, 206 + index % 3]))
        people.append((21 + index, f"c{index}@example.test", [301, 302, 303, 304, 305, 306 + index % 3]))
    people.append((40, "d@example.test", [501, 601, 101]))
    return people


def catalog(folder, people):
    engine = create_engine("sqlite://")

    @event.listens_for(engine, "connect")
    def attach(connection, _):
        connection.execute(f"ATTACH DATABASE '{(folder / 'catalog.db').as_posix()}' AS streamingservice")

    tables = [
        "CREATE TABLE streamingservice.content (content_id INTEGER PRIMARY KEY, title TEXT)",
        "CREATE TABLE streamingservice.song (song_id INTEGER PRIMARY KEY, content_id INTEGER, audio_uri TEXT)",
        "CREATE TABLE streamingservice.artist (artist_id INTEGER PRIMARY KEY, name TEXT)",
        "CREATE TABLE streamingservice.songartist (song_id INTEGER, artist_id INTEGER, role TEXT)",
        "CREATE TABLE streamingservice.contentgenres (content_id INTEGER, genre_id INTEGER)",
        "CREATE TABLE streamingservice.musicremoval "
        "(removal_id INTEGER PRIMARY KEY, status TEXT, title TEXT, artist TEXT)",
        "CREATE TABLE streamingservice.album (album_id INTEGER PRIMARY KEY, title TEXT)",
        "CREATE TABLE streamingservice.albumartist (album_id INTEGER, artist_id INTEGER)",
        "CREATE TABLE streamingservice.single (single_id INTEGER PRIMARY KEY, title TEXT)",
        "CREATE TABLE streamingservice.singleartist (single_id INTEGER, artist_id INTEGER)",
        "CREATE TABLE streamingservice.musicrequest (query TEXT, title TEXT, artist TEXT)",
        "CREATE TABLE streamingservice.musicremovalitem (removal_id INTEGER, song_id INTEGER, content_id INTEGER)",
        'CREATE TABLE streamingservice."user" (user_id INTEGER PRIMARY KEY, email TEXT)',
        "CREATE TABLE streamingservice.usercontentinteraction "
        "(content_id INTEGER, user_id INTEGER, liked INTEGER, rating REAL)",
        'CREATE TABLE streamingservice.watchhistory (content_id INTEGER, user_id INTEGER, "date" TEXT)',
    ]
    songs = [(base + number, f"{NAMES[artist]} {number}", f"/mixtape/{place}/{number}.mp3", artist)
             for artist, base, place in ((1, 100, "aurora"), (2, 200, "basalt"), (3, 300, "cinder"))
             for number in range(1, 9)]
    songs += [(401, "Nobody Knows", "/mixtape/loose/401.mp3", 4), (501, "Hidden Song", "/mixtape/hidden-tape/1.mp3", 5),
              (601, "Taken Away", "/mixtape/aurora/601.mp3", 1)]
    plays, ratings = [], []
    for user, _, heard in people:
        for number, song in enumerate(heard, start=1):
            plays.append({"song": song, "user": user, "date": str(day(number))})
            ratings.append({"song": song, "user": user})
        plays.append({"song": heard[0], "user": user, "date": str(day(28))})
    with engine.begin() as connection:
        for statement in tables:
            connection.execute(text(statement))
        connection.execute(text("INSERT INTO streamingservice.artist VALUES (:id, :name)"),
                           [{"id": key, "name": name} for key, name in NAMES.items()])
        connection.execute(text("INSERT INTO streamingservice.content VALUES (:id, :title)"),
                           [{"id": song[0], "title": song[1]} for song in songs])
        connection.execute(text("INSERT INTO streamingservice.song VALUES (:id, :id, :uri)"),
                           [{"id": song[0], "uri": song[2]} for song in songs])
        connection.execute(text("INSERT INTO streamingservice.songartist VALUES (108, 2, 'featured')"))
        connection.execute(text("INSERT INTO streamingservice.songartist VALUES (:song, :artist, 'primary')"),
                           [{"song": song[0], "artist": song[3]} for song in songs])
        connection.execute(text("INSERT INTO streamingservice.contentgenres VALUES (:song, 1)"),
                           [{"song": song[0]} for song in songs])
        connection.execute(text("INSERT INTO streamingservice.musicremoval VALUES "
                                "(1, 'removed', 'Taken Away', 'Aurora Line'), "
                                "(2, 'removed', 'Gone Album', 'Obsidian'), (3, 'restored', 'Back Again', 'Obsidian')"))
        connection.execute(text("INSERT INTO streamingservice.album VALUES (1, 'Known Record')"))
        connection.execute(text("INSERT INTO streamingservice.albumartist VALUES (1, 6)"))
        connection.execute(text("INSERT INTO streamingservice.single VALUES (1, 'Known Single')"))
        connection.execute(text("INSERT INTO streamingservice.singleartist VALUES (1, 6)"))
        connection.execute(text("INSERT INTO streamingservice.musicrequest VALUES "
                                "('Obsidian - Asked Before', NULL, NULL), "
                                "('obsidian resolved', 'Resolved Title', 'Obsidian')"))
        connection.execute(text("INSERT INTO streamingservice.musicremovalitem VALUES (1, 601, 601)"))
        connection.execute(text('INSERT INTO streamingservice."user" VALUES (:id, :email)'),
                           [{"id": user, "email": email} for user, email, _ in people])
        connection.execute(text("INSERT INTO streamingservice.watchhistory VALUES (:song, :user, :date)"), plays)
        connection.execute(text("INSERT INTO streamingservice.usercontentinteraction VALUES (:song, :user, 1, 8)"),
                           ratings)
    return engine


def music(folder):
    root = folder / "music"
    (root / "mixtape" / "hidden-tape").mkdir(parents=True)
    (root / "mixtape" / "hidden-tape" / "metadata.json").write_text(json.dumps({"owners": ["someone"]}))
    return root


@pytest.fixture
def database(tmp_path):
    return f"sqlite:///{(tmp_path / 'caligoml.db').as_posix()}"


def make_state(tmp_path, database, people):
    settings = Settings(root=tmp_path, database_url=database, music_root=music(tmp_path), catalog_url=None,
                        schedule=False, site_url=SITE)
    return State(connect(database), catalog(tmp_path, people), settings)


@pytest.fixture
def state(tmp_path, database):
    return make_state(tmp_path, database, listeners())


def picks(state):
    found = {}
    with state.engine.connect() as connection:
        for row in connection.execute(select(love_predictions).order_by(love_predictions.c.user_id,
                                                                        love_predictions.c.position)).mappings():
            found.setdefault(row["user_id"], []).append((row["content_id"], row["reason"]))
    return found


def test_preferences_mix_plays_likes_and_ratings():
    prefs = love.preferences([(1, 10, 1, 10.0), (1, 11, 0, None), (1, 12, None, 5.0)],
                             [(1, 10, day(1)), (1, 10, day(2)), (1, 12, day(3))])

    assert prefs[1, 10] == pytest.approx(math.log1p(2) + 2 + 2)
    assert prefs[1, 11] == pytest.approx(-2)
    assert prefs[1, 12] == pytest.approx(math.log1p(1))


def test_the_songs_each_person_found_last_are_held_back():
    plays = [(1, song, day(number)) for number, song in enumerate(range(10, 20), start=1)] + [(1, 10, day(28))]
    plays += [(2, song, day(number)) for number, song in enumerate(range(10, 14), start=1)]

    kept_ratings, kept_plays, wanted = love.split([(1, 19, 0, None)], plays)

    assert wanted == {1: {18}}
    assert {song for user, song, _ in kept_plays if user == 1} == set(range(10, 18))
    assert {song for user, song, _ in kept_plays if user == 2} == set(range(10, 14))
    assert kept_ratings == []


def test_mood_compares_only_what_is_known():
    songs = {song: {"title": f"Song {song}", "path": f"mixtape/x/{song}.mp3"} for song in (1, 2, 3)}
    taste = love.Taste(songs, {}, {}, set(), [], [(7, 1, day(1))])
    outside = love.Outside({}, {}, {1: np.array([0.8, 0.2, np.nan, np.nan]), 2: np.array([0.8, 0.2, 0.5, np.nan]),
                                    3: np.array([np.nan, np.nan, np.nan, 1.0])}, {})

    model = love.Model(taste, outside, love.preferences([], taste.plays))

    assert model.closeness(model.liked(7)).tolist() == [1.0, 1.0, 0.0]
    assert love.tempo(120) == 0.5
    assert love.tempo(20) == 0.0
    assert love.tempo(400) == 1.0


def test_the_model_is_not_served_when_it_does_not_beat_the_baselines():
    songs = {song: {"title": f"Song {song}", "path": f"mixtape/x/{song}.mp3"} for song in range(1, 9)}
    plays = [(user, song, day(song)) for user in range(1, 7) for song in range(1, 7)]
    taste = love.Taste(songs, {song: [(1, "Solo")] for song in songs}, {song: frozenset({1}) for song in songs},
                       set(), [], plays)

    report = love.evaluate(taste, love.Outside({}, {}, {}, {}))

    assert report["serve"] is False
    assert report["results"]["blend"]["all"]["precision"] == report["results"]["popularity"]["all"]["precision"]


def test_public_songs_are_read_with_the_main_artist_first(state):
    taste = love.read_taste(state.catalog, state.settings.music_root)

    assert set(taste.songs) == {*range(101, 109), *range(201, 209), *range(301, 309), 401}
    assert taste.artists[108] == [(1, "Aurora Line"), (2, "Basalt")]
    assert 401 not in taste.artists
    assert taste.demo == set(range(1, 11))
    assert {song for user, song, _ in taste.plays if user == 40} == {101}


def test_love_is_predicted_for_real_people_when_it_beats_both_baselines(state):
    with state.engine.begin() as connection:
        related = [{"id": 31, "name": "Cinder", "fans": 5}, {"id": 32, "name": "Other", "fans": 1}]
        connection.execute(insert(outside_artists).values(artist_id=2, name="Basalt", deezer_id=77, fans=10,
                                                          related=related, tags=[], checked_at=datetime.now(UTC)))
        connection.execute(insert(outside_tracks).values(content_id=207, deezer_id=3_000_000_001, bpm=120.0,
                                                         rank=500_000, checked_at=datetime.now(UTC)))
        connection.execute(insert(love_predictions).values(user_id=99, position=1, content_id=101, score=1.0,
                                                           reason="Old", created_at=datetime.now(UTC)))

    report = love.predict_love(state)
    found = picks(state)

    blend, results = report["results"]["blend"], report["results"]
    assert report["serve"] is True
    assert blend["all"]["precision"] > max(results["popularity"]["all"]["precision"],
                                           results["genre"]["all"]["precision"])
    assert (blend["demo"]["people"], blend["real"]["people"]) == (10, 12)
    assert set(found) == {*range(11, 17), *range(21, 27), 40}
    mine = found[11]
    reasons = dict(mine)
    assert len(mine) == 19
    assert {song for song, _ in mine[:2]} == {207, 208}
    assert reasons[207] == reasons[208] == reasons[108] == "More from Basalt"
    assert {reasons[song] for song in range(301, 309)} == {"Fans of Basalt play this"}
    assert {reasons[song] for song in range(101, 108)} == {"Because you liked Basalt 1"}
    assert all(song not in (501, 601) for chosen in found.values() for song, _ in chosen)
    assert all(not 200 < song < 207 for song, _ in mine)


def test_without_enough_people_to_test_on_nothing_is_served(tmp_path, database):
    state = make_state(tmp_path, database, listeners()[10:13])
    with state.engine.begin() as connection:
        connection.execute(insert(love_predictions).values(user_id=11, position=1, content_id=201, score=1.0,
                                                           reason="Old", created_at=datetime.now(UTC)))

    report = love.predict_love(state)

    assert report["serve"] is False
    assert picks(state) == {}


def test_predictions_are_served_inside_only(state, tmp_path, database, monkeypatch):
    with state.engine.begin() as connection:
        connection.execute(insert(love_predictions), [
            {"user_id": 11, "position": 2, "content_id": 208, "score": 0.5, "reason": "More from Basalt",
             "created_at": datetime.now(UTC)},
            {"user_id": 11, "position": 1, "content_id": 207, "score": 0.9, "reason": "More from Basalt",
             "created_at": datetime.now(UTC)}])
    monkeypatch.setenv("ML_ROOT", str(tmp_path))
    monkeypatch.setenv("ML_DATABASE_URL", database)
    monkeypatch.setenv("ML_MUSIC_ROOT", str(state.settings.music_root))
    monkeypatch.setenv("ML_SCHEDULE", "off")
    monkeypatch.delenv("ML_CATALOG_DATABASE_URL", raising=False)

    with TestClient(app) as client:
        mine = client.get("/love/11")
        nobody = client.get("/love/12")

    assert mine.json() == [{"contentId": 207, "score": 0.9, "reason": "More from Basalt"},
                           {"contentId": 208, "score": 0.5, "reason": "More from Basalt"}]
    assert nobody.json() == []


def outside(asked, quota=False, brainz_busy=False):
    def get(url, agent, accept="application/json"):
        asked.append((urllib.parse.unquote(url), agent))
        plain = urllib.parse.unquote(url)
        if quota:
            return json.dumps({"error": {"type": "Exception", "message": "Quota limit exceeded", "code": 4}})
        if brainz_busy and plain.startswith(gather.MUSICBRAINZ):
            raise urllib.error.HTTPError(url, 503, "busy", None, None)
        if plain.startswith(f"{gather.DEEZER}search/artist?q=Basalt&"):
            return json.dumps({"data": [{"id": 77, "name": "basalt", "nb_fan": 1200}]})
        if plain.startswith(f"{gather.DEEZER}artist/77/related"):
            return json.dumps({"data": [{"id": 31, "name": "Cinder", "nb_fan": 5}, {"id": 30, "name": " "},
                                        {"name": "No Id"}, {"id": 32, "name": "Other"}]})
        if plain.startswith(f"{gather.MUSICBRAINZ}artist/mb-basalt?inc=tags"):
            return json.dumps({"tags": [{"count": 3, "name": "post-rock"}, {"count": 0, "name": "zero"},
                                        {"count": 5, "name": "ambient"}]})
        if plain.startswith(f"{gather.DEEZER}search/track?q=Basalt Basalt 1&"):
            return json.dumps({"data": [{"id": 3_000_000_002, "title": "Basalt 1", "artist": {"name": "Somebody"}},
                                        {"id": 3_000_000_001, "title": "Basalt 1 (Remastered)",
                                         "title_short": "Basalt 1", "artist": {"name": "Basalt"}, "rank": 400}]})
        if plain.startswith(f"{gather.DEEZER}track/3000000001"):
            return json.dumps({"id": 3_000_000_001, "bpm": 128.0, "rank": 650_000})
        if plain.startswith(gather.DEEZER):
            return json.dumps({"data": []})
        raise urllib.error.HTTPError(url, 404, "not found", None, None)
    return get


def test_outside_data_is_gathered_for_public_music_only(state):
    with state.engine.begin() as connection:
        connection.execute(insert(artist_info).values(artist_id=2, name="Basalt", mbid="mb-basalt",
                                                      checked_at=datetime.now(UTC)))
    asked = []

    report = gather.gather_outside(state, limit=50, get=outside(asked), clock=Clock())

    with state.engine.connect() as connection:
        artists = {row["artist_id"]: row for row in connection.execute(select(outside_artists)).mappings()}
        tracks = {row["content_id"]: row for row in connection.execute(select(outside_tracks)).mappings()}
    assert report == {"artists": 3, "tracks": 24, "artists_checked": 3, "tracks_checked": 24, "tags_missed": 0,
                      "failed": 0, "stopped_early": False}
    assert (artists[2]["deezer_id"], artists[2]["fans"], artists[2]["related"], artists[2]["tags"]) == (
        77, 1200, [{"id": 31, "name": "Cinder", "fans": 5}, {"id": 32, "name": "Other", "fans": 0}],
        ["ambient", "post-rock"])
    assert (artists[1]["deezer_id"], artists[1]["related"], artists[1]["tags"]) == (None, [], [])
    assert (tracks[201]["deezer_id"], tracks[201]["bpm"], tracks[201]["rank"]) == (3_000_000_001, 128.0, 650_000)
    assert (tracks[202]["deezer_id"], tracks[202]["bpm"]) == (None, None)
    assert not any(word in url for url, _ in asked for word in ("Secret", "Hidden", "Taken", "Unknown"))
    assert {agent for _, agent in asked} == {f"Caligo/1.0 (+{SITE})"}
    assert not any(field in url for url, _ in asked for field in ('artist:"', 'track:"'))

    again = gather.gather_outside(state, limit=50, get=outside(asked), clock=Clock())

    assert (again["artists_checked"], again["tracks_checked"]) == (0, 0)


def test_a_busy_outside_service_stops_the_run(state):
    asked = []

    report = gather.gather_outside(state, limit=50, get=outside(asked, quota=True), clock=Clock())

    assert report["stopped_early"] is True
    assert (report["artists_checked"], report["tracks_checked"], report["failed"]) == (0, 0, 1)
    assert len(asked) == 1


def test_a_busy_musicbrainz_only_holds_back_tags(state):
    with state.engine.begin() as connection:
        connection.execute(insert(artist_info).values(artist_id=2, name="Basalt", mbid="mb-basalt",
                                                      checked_at=datetime.now(UTC)))

    def tags_of(artist):
        with state.engine.connect() as connection:
            return connection.execute(select(outside_artists.c.tags).where(outside_artists.c.artist_id == artist)
                                      ).scalar_one()

    def checked_days_ago(days):
        with state.engine.begin() as connection:
            connection.execute(update(outside_artists).values(checked_at=datetime.now(UTC) - timedelta(days=days)))

    busy = gather.gather_outside(state, limit=50, get=outside([], brainz_busy=True), clock=Clock())

    assert (busy["artists_checked"], busy["tracks_checked"], busy["tags_missed"], busy["failed"]) == (3, 24, 1, 0)
    assert busy["stopped_early"] is False
    assert tags_of(2) == []
    assert gather.gather_outside(state, limit=50, get=outside([]), clock=Clock())["artists_checked"] == 0

    checked_days_ago(2)
    retried = gather.gather_outside(state, limit=50, get=outside([]), clock=Clock())

    assert (retried["artists_checked"], retried["tags_missed"]) == (1, 0)
    assert tags_of(2) == ["ambient", "post-rock"]

    checked_days_ago(31)
    refreshed = gather.gather_outside(state, limit=50, get=outside([], brainz_busy=True), clock=Clock())

    assert (refreshed["artists_checked"], refreshed["tags_missed"]) == (3, 1)
    assert tags_of(2) == ["ambient", "post-rock"]
