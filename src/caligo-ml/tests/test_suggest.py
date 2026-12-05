import json
import urllib.error
import urllib.parse
from datetime import UTC, datetime, timedelta

import pytest
from fastapi.testclient import TestClient
from sqlalchemy import insert, select
from test_love import Clock, listeners, make_state

from caligo_ml.service import gather, suggest
from caligo_ml.service.app import app
from caligo_ml.service.store import music_suggestions, outside_artists

RECENT = (datetime.now(UTC) - timedelta(days=30)).strftime("%Y-%m-%d")
RELATED = {
    1: [{"id": 902, "name": "Borealis", "fans": 100}],
    2: [{"id": 900, "name": "Obsidian", "fans": 5000}, {"id": 901, "name": "Pumice", "fans": 10}],
    3: [{"id": 900, "name": "Obsidian", "fans": 5000}],
}
ALBUMS = {
    900: [
        {"id": 1, "title": "Glass Field", "record_type": "album", "release_date": RECENT, "fans": 1000,
         "cover_medium": "https://cdn.example.test/1.jpg"},
        {"id": 2, "title": "Old Glass", "record_type": "album", "release_date": "1999-01-01", "fans": 10},
        {"id": 3, "title": "One Song", "record_type": "single", "release_date": RECENT},
        {"id": 4, "title": "Known Record", "record_type": "album"},
        {"id": 5, "title": "known single", "record_type": "ep"},
        {"id": 6, "title": "Asked Before", "record_type": "album"},
        {"id": 7, "title": "Resolved Title", "record_type": "album"},
        {"id": 8, "title": "Gone Album", "record_type": "album"},
        {"id": 9, "title": "Back Again", "record_type": "album"},
    ],
    901: [{"id": 10, "title": "Pumice Stone", "record_type": "album", "release_date": "2010-05-05"}],
    902: [{"id": 11, "title": "Northern Lights", "record_type": "ep", "release_date": RECENT}],
}


@pytest.fixture
def database(tmp_path):
    return f"sqlite:///{(tmp_path / 'caligoml.db').as_posix()}"


@pytest.fixture
def state(tmp_path, database):
    state = make_state(tmp_path, database, listeners())
    with state.engine.begin() as connection:
        connection.execute(insert(outside_artists), [
            {"artist_id": artist, "name": f"Artist {artist}", "deezer_id": artist, "fans": 1, "related": related,
             "tags": [], "checked_at": datetime.now(UTC)} for artist, related in RELATED.items()])
    return state


def deezer(asked, quota=False):
    def get(url, agent, accept="application/json"):
        plain = urllib.parse.unquote(url)
        asked.append(plain)
        if quota:
            return json.dumps({"error": {"type": "Exception", "message": "Quota limit exceeded", "code": 4}})
        for artist, albums in ALBUMS.items():
            if plain.startswith(f"{gather.DEEZER}artist/{artist}/albums?"):
                return json.dumps({"data": albums})
        raise urllib.error.HTTPError(url, 404, "not found", None, None)
    return get


def suggested(state):
    return [(item["title"], item["artist"], item["reason"]) for item in suggest.open_suggestions(state.engine)]


def test_albums_close_to_loved_artists_are_suggested_once(state):
    report = suggest.suggest_music(state, get=deezer([]), clock=Clock())
    first = suggest.open_suggestions(state.engine)
    shown = suggested(state)

    assert report["kept"] == 4
    assert first[0] == {"id": first[0]["id"], "title": "Glass Field", "artist": "Obsidian",
                        "cover": "https://cdn.example.test/1.jpg", "releaseDate": RECENT,
                        "reason": "Fans of Basalt and Cinder"}
    assert {title for title, _, _ in shown} == {"Glass Field", "Old Glass", "Pumice Stone", "Northern Lights"}
    assert sum(artist == "Obsidian" for _, artist, _ in shown) == suggest.PER_ARTIST
    assert dict((title, reason) for title, _, reason in shown)["Pumice Stone"] == "Fans of Basalt"
    assert dict((title, reason) for title, _, reason in shown)["Northern Lights"] == "Fans of Aurora Line"

    by_title = {item["title"]: item["id"] for item in first}
    assert suggest.decide(state.engine, by_title["Glass Field"], suggest.QUEUED)
    assert suggest.decide(state.engine, by_title["Old Glass"], suggest.DISMISSED)
    assert not suggest.decide(state.engine, by_title["Old Glass"], suggest.QUEUED)

    suggest.suggest_music(state, get=deezer([]), clock=Clock())

    assert {title for title, _, _ in suggested(state)} == {"Back Again", "Pumice Stone", "Northern Lights"}
    with state.engine.connect() as connection:
        decided = dict(connection.execute(select(music_suggestions.c.title, music_suggestions.c.status)
                                          .where(music_suggestions.c.status != suggest.NEW)).all())
    assert decided == {"Glass Field": "queued", "Old Glass": "dismissed"}


def test_suggestions_wait_until_the_most_loved_artists_are_known_outside(tmp_path, database):
    state = make_state(tmp_path, database, listeners())
    with state.engine.begin() as connection:
        connection.execute(insert(outside_artists).values(artist_id=2, name="Basalt", deezer_id=2, fans=1,
                                                          related=RELATED[2], tags=[], checked_at=datetime.now(UTC)))
    asked = []

    report = suggest.suggest_music(state, get=deezer(asked), clock=Clock())

    assert (report["waiting"], report["again"]) == (2, suggest.RETRY)
    assert asked == []


def test_a_busy_deezer_keeps_the_last_suggestions(state):
    suggest.suggest_music(state, get=deezer([]), clock=Clock())
    before = suggested(state)
    asked = []

    report = suggest.suggest_music(state, get=deezer(asked, quota=True), clock=Clock())

    assert report["stopped_early"] is True
    assert report["again"] == suggest.RETRY
    assert len(asked) == 1
    assert suggested(state) == before


def test_suggestions_are_read_and_decided_inside_only(state, tmp_path, database, monkeypatch):
    suggest.suggest_music(state, get=deezer([]), clock=Clock())
    chosen = suggest.open_suggestions(state.engine)[0]["id"]
    monkeypatch.setenv("ML_ROOT", str(tmp_path))
    monkeypatch.setenv("ML_DATABASE_URL", database)
    monkeypatch.setenv("ML_MUSIC_ROOT", str(state.settings.music_root))
    monkeypatch.setenv("ML_SCHEDULE", "off")
    monkeypatch.delenv("ML_CATALOG_DATABASE_URL", raising=False)

    with TestClient(app) as client:
        listed = client.get("/suggestions").json()
        one = client.get(f"/suggestions/{chosen}")
        unknown = client.post(f"/suggestions/{chosen}/played")
        queued = client.post(f"/suggestions/{chosen}/queued")
        again = client.post(f"/suggestions/{chosen}/dismissed")
        gone = client.get(f"/suggestions/{chosen}")
        after = client.get("/suggestions").json()

    assert len(listed) == 4
    assert one.json()["title"] == "Glass Field"
    assert (unknown.status_code, queued.status_code, again.status_code, gone.status_code) == (422, 204, 404, 404)
    assert [item["title"] for item in after] == [item["title"] for item in listed[1:]]
