import json
import urllib.error
import urllib.parse
from datetime import UTC, datetime

import pytest
from fastapi.testclient import TestClient
from sqlalchemy import select

from caligo_ml.service import gather
from caligo_ml.service.app import app
from caligo_ml.service.settings import Settings
from caligo_ml.service.store import artist_info, artist_news, connect, release_info

API = "http://api.test"
SITE = "https://caligo.example.test"
FEED = "https://news.example.test/feed"

ANSWERS = {
    f"{API}/api/releases/artists": [{"id": 7, "name": "Band"}],
    f"{API}/api/releases?limit=50": {"items": [{"kind": "album", "id": 3, "title": "Record", "artists": ["Band"]}],
                                      "nextCursor": None},
    "https://musicbrainz.org/ws/2/artist?query=": {"artists": [{"id": "mb-artist", "name": "Band", "score": 100}]},
    "https://musicbrainz.org/ws/2/artist/mb-artist?inc=url-rels": {
        "relations": [{"type": "wikidata", "url": {"resource": "https://www.wikidata.org/wiki/Q42"}}]},
    "https://www.wikidata.org/wiki/Special:EntityData/Q42.json": {
        "entities": {"Q42": {"sitelinks": {"enwiki": {"title": "Band (group)"}}}}},
    "https://en.wikipedia.org/api/rest_v1/page/summary/Band_%28group%29": {
        "type": "standard", "extract": "Band is a group.",
        "content_urls": {"desktop": {"page": "https://en.wikipedia.org/wiki/Band_(group)"}}},
    "https://musicbrainz.org/ws/2/release-group?query=": {
        "release-groups": [{"id": "mb-record", "title": "Record", "score": 100}]},
    "https://musicbrainz.org/ws/2/release-group/mb-record?inc=url-rels": {"relations": []},
    FEED: """<rss><channel>
      <item><title>Band announces a new tour</title><link>https://news.example.test/1</link>
        <pubDate>Tue, 01 Dec 2026 10:00:00 GMT</pubDate></item>
      <item><title>The bandwagon effect, explained</title><link>https://news.example.test/2</link></item>
      <item><title>Something else entirely</title><link>https://news.example.test/3</link></item>
    </channel></rss>""",
}


class State:
    def __init__(self, engine, settings):
        self.engine = engine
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


def web(asked):
    def get(url, agent, accept="application/json"):
        asked.append((url, agent))
        for prefix, body in ANSWERS.items():
            if url.startswith(prefix):
                return body if isinstance(body, str) else json.dumps(body)
        raise OSError(f"nothing answers {url}")
    return get


@pytest.fixture
def database(tmp_path):
    return f"sqlite:///{(tmp_path / 'caligoml.db').as_posix()}"


@pytest.fixture
def state(tmp_path, database):
    settings = Settings(root=tmp_path, database_url=database, music_root=None, catalog_url=None, schedule=False,
                        site_url=SITE, api_url=API, news_feeds=(FEED,))
    return State(connect(database), settings)


def test_details_come_from_wikipedia_through_musicbrainz_and_wikidata_politely(state):
    asked, clock = [], Clock()

    result = gather.gather_info(state, get=web(asked), clock=clock)

    with state.engine.connect() as connection:
        artist = connection.execute(select(artist_info)).mappings().one()
        release = connection.execute(select(release_info)).mappings().one()
    musicbrainz = [agent for url, agent in asked if "musicbrainz.org" in url]
    assert artist["summary"] == "Band is a group."
    assert artist["source_url"] == "https://en.wikipedia.org/wiki/Band_(group)"
    assert release["release_key"] == "album:3" and release["mbid"] == "mb-record" and release["summary"] is None
    assert result["summaries_found"] == 1 and result["failed"] == 0 and not result["stopped_early"]
    assert all(agent == f"Caligo/1.0 (+{SITE})" for agent in musicbrainz)
    assert clock.slept == [pytest.approx(gather.MUSICBRAINZ_PAUSE)] * (len(musicbrainz) - 1)


def test_only_public_names_leave_the_site_and_nothing_is_asked_twice_in_a_week(state):
    asked = []

    gather.gather_info(state, get=web(asked), clock=Clock())
    searched = {urllib.parse.unquote(url) for url, _ in asked if "query=" in url and "musicbrainz" in url}
    again = []
    gather.gather_info(state, get=web(again), clock=Clock())

    assert searched == {
        'https://musicbrainz.org/ws/2/artist?query=artist:"Band"&fmt=json&limit=5',
        'https://musicbrainz.org/ws/2/release-group?query=releasegroup:"Record" AND artist:"Band"&fmt=json&limit=5',
    }
    assert not [url for url, _ in again if "musicbrainz" in url]


def test_news_keeps_whole_word_matches_once(state):
    for _ in range(2):
        result = gather.gather_news(state, get=web([]))

    with state.engine.connect() as connection:
        news = connection.execute(select(artist_news)).mappings().all()
    assert [(row["artist_id"], row["title"]) for row in news] == [(7, "Band announces a new tour")]
    assert result == {"feeds": 1, "matches": 1, "failed": 0}


def test_recent_news_lists_each_headline_once_from_the_given_time(state, database, tmp_path, monkeypatch):
    gather.gather_news(state, get=web([]))
    found = datetime(2026, 12, 1, 11, tzinfo=UTC)
    with state.engine.begin() as connection:
        connection.execute(artist_news.insert(), [
            {"artist_id": 8, "title": "Band announces a new tour", "link": "https://news.example.test/1",
             "source": "news.example.test", "published_at": datetime(2026, 12, 1, 10, tzinfo=UTC),
             "found_at": found},
            {"artist_id": 9, "title": "Band announces a new tour", "link": "https://news.example.test/1",
             "source": "news.example.test", "published_at": datetime(2026, 12, 1, 10, tzinfo=UTC),
             "found_at": found},
            {"artist_id": 8, "title": "Old news", "link": "https://news.example.test/old",
             "source": "news.example.test", "published_at": datetime(2026, 11, 1, 10, tzinfo=UTC), "found_at": found}])
    monkeypatch.setenv("ML_ROOT", str(tmp_path))
    monkeypatch.setenv("ML_DATABASE_URL", database)
    monkeypatch.setenv("ML_SCHEDULE", "off")
    monkeypatch.delenv("ML_CATALOG_DATABASE_URL", raising=False)

    with TestClient(app) as client:
        recent = client.get("/news/recent", params={"since": "2026-11-30T00:00:00+00:00"}).json()
        later = client.get("/news/recent", params={"since": "2026-12-02T00:00:00+00:00", "limit": 5}).json()
        before = client.get("/news/recent", params={"since": "2026-10-30T00:00:00+00:00",
                                                    "until": "2026-12-01T00:00:00+00:00"}).json()

    assert [item["title"] for item in recent] == ["Band announces a new tour"]
    assert recent[0]["link"] == "https://news.example.test/1" and recent[0]["publishedAt"].startswith("2026-12-01")
    assert later == []
    assert [item["title"] for item in before] == ["Old news"]


def test_without_addresses_nothing_is_gathered(tmp_path, database):
    quiet = State(connect(database), Settings(root=tmp_path, database_url=database, music_root=None, catalog_url=None,
                                              schedule=False))

    assert "skipped" in gather.gather_info(quiet, get=web([]))
    assert "skipped" in gather.gather_news(quiet, get=web([]))


def test_pages_read_what_was_gathered(state, database, tmp_path, monkeypatch):
    gather.gather_info(state, get=web([]), clock=Clock())
    gather.gather_news(state, get=web([]))
    monkeypatch.setenv("ML_ROOT", str(tmp_path))
    monkeypatch.setenv("ML_DATABASE_URL", database)
    monkeypatch.setenv("ML_SCHEDULE", "off")
    monkeypatch.delenv("ML_CATALOG_DATABASE_URL", raising=False)

    with TestClient(app) as client:
        artist = client.get("/artists/7/info").json()

        assert artist["summary"] == "Band is a group." and artist["sourceName"] == "Wikipedia"
        assert [item["title"] for item in artist["news"]] == ["Band announces a new tour"]
        assert client.get("/artists/8/info").status_code == 404
        assert client.get("/releases/album/3/info").status_code == 404
        assert client.get("/releases/other/3/info").status_code == 422
        assert client.get("/info/artists").json() == [{"artistId": 7, "name": "Band", "summary": "Band is a group."}]


def search_web(artists, asked):
    def get(url, agent, accept="application/json"):
        asked.append(url)
        if url == f"{API}/api/releases/artists":
            return json.dumps(artists)
        name = urllib.parse.parse_qs(urllib.parse.urlsplit(url).query)["q"][0].strip('"')
        return (f"<rss><channel><item><title>{name} plays a secret show</title>"
                f"<link>https://search.example.test/{urllib.parse.quote(name)}</link></item>"
                "<item><title>Someone else entirely</title><link>https://search.example.test/other</link></item>"
                "</channel></rss>")
    return get


def test_one_search_address_covers_every_artist_in_turn(tmp_path, database):
    artists = [{"id": 7, "name": "Band"}, {"id": 8, "name": "Choir Of Two"}]
    settings = Settings(root=tmp_path, database_url=database, music_root=None, catalog_url=None, schedule=False,
                        site_url=SITE, api_url=API, news_feeds=("https://search.example.test/rss?q=%22{artist}%22",))
    state, asked = State(connect(database), settings), []

    for _ in range(3):
        gather.gather_news(state, get=search_web(artists, asked), clock=Clock(), limit=1)

    with state.engine.connect() as connection:
        news = connection.execute(select(artist_news).order_by(artist_news.c.artist_id)).mappings().all()
    searched = [urllib.parse.unquote_plus(url) for url in asked if url.startswith("https://search.example.test")]
    assert searched == ['https://search.example.test/rss?q="Band"',
                        'https://search.example.test/rss?q="Choir Of Two"',
                        'https://search.example.test/rss?q="Band"']
    assert [(row["artist_id"], row["title"]) for row in news] == [(7, "Band plays a secret show"),
                                                                  (8, "Choir Of Two plays a secret show")]


def test_artist_searches_are_spaced_out(tmp_path, database):
    artists = [{"id": 7, "name": "Band"}, {"id": 8, "name": "Choir Of Two"}]
    settings = Settings(root=tmp_path, database_url=database, music_root=None, catalog_url=None, schedule=False,
                        site_url=SITE, api_url=API,
                        news_feeds=("https://search.example.test/rss?q=%22{artist}%22", FEED))
    clock = Clock()

    result = gather.gather_news(State(connect(database), settings), get=search_and_feed(artists),
                                clock=clock)

    assert clock.slept == [pytest.approx(gather.NEWS_PAUSE)] * 2
    assert result == {"feeds": 3, "matches": 3, "failed": 0}


def search_and_feed(artists):
    search = search_web(artists, [])
    general = web([])

    def get(url, agent, accept="application/json"):
        return general(url, agent, accept) if url == FEED else search(url, agent, accept)
    return get


def test_a_busy_musicbrainz_ends_the_run_until_next_time(state):
    asked = []
    answer = web(asked)

    def busy(url, agent, accept="application/json"):
        if "musicbrainz.org" in url:
            asked.append((url, agent))
            raise urllib.error.HTTPError(url, 503, "Service Temporarily Unavailable", None, None)
        return answer(url, agent, accept)

    result = gather.gather_info(state, get=busy, clock=Clock())

    with state.engine.connect() as connection:
        stored = connection.execute(select(artist_info)).all() + connection.execute(select(release_info)).all()
    assert result["stopped_early"] and result["failed"] == 1
    assert len([url for url, _ in asked if "musicbrainz.org" in url]) == 1
    assert stored == []
