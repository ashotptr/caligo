import json
import re
import time
import urllib.error
import urllib.parse
import urllib.request
import xml.etree.ElementTree as ElementTree
from datetime import UTC, datetime, timedelta
from email.utils import parsedate_to_datetime

from sqlalchemy import delete, select, text

from caligo_ml.service import love
from caligo_ml.service.library import private_path, song_key
from caligo_ml.service.store import (
    artist_info,
    artist_news,
    lyrics,
    news_checks,
    outside_artists,
    outside_tracks,
    release_info,
    upsert,
)

MUSICBRAINZ = "https://musicbrainz.org/ws/2/"
WIKIDATA = "https://www.wikidata.org/wiki/Special:EntityData/{}.json"
WIKIPEDIA = "https://en.wikipedia.org/api/rest_v1/page/summary/{}"
REFRESH = timedelta(days=7)
NEWS_KEPT = timedelta(days=90)
MATCH = 95
MUSICBRAINZ_PAUSE = 1.5
BUSY = 503
PER_RUN = 25
MAX_SUMMARY = 1200
MAX_RELEASES = 5000
ARTIST = "{artist}"
NEWS_PER_RUN = 20
NEWS_PAUSE = 2.0
FAILURES = (OSError, ValueError, KeyError, TypeError, AttributeError)
LRCLIB = "https://lrclib.net/api/"
LYRICS_PER_RUN = 30
LYRICS_PAUSE = 1.0
LYRICS_RETRY = timedelta(days=30)
LYRICS_SLACK = 3
MAX_LYRICS = 20_000
TOO_MANY = 429
DEEZER = "https://api.deezer.com/"
DEEZER_QUOTA = 4
OUTSIDE_PER_RUN = 20
OUTSIDE_REFRESH = timedelta(days=30)
TAGS_RETRY = timedelta(days=1)
RELATED_KEPT = 20
TAGS_KEPT = 15
TAG_LENGTH = 64
CATALOG_SONGS = """
SELECT s.content_id, s.audio_uri, c.title, c.duration AS minutes,
  (SELECT a.name FROM streamingservice.songartist sa
     JOIN streamingservice.artist a ON a.artist_id = sa.artist_id
    WHERE sa.song_id = s.song_id
    ORDER BY CASE WHEN sa.role = 'primary' THEN 0 ELSE 1 END, a.artist_id LIMIT 1) AS artist,
  COALESCE(
    (SELECT al.title FROM streamingservice.albumsong x
       JOIN streamingservice.album al ON al.album_id = x.album_id
      WHERE x.song_id = s.song_id ORDER BY al.album_id LIMIT 1),
    (SELECT si.title FROM streamingservice.singlesong y
       JOIN streamingservice.single si ON si.single_id = y.single_id
      WHERE y.song_id = s.song_id ORDER BY si.single_id LIMIT 1)) AS album
FROM streamingservice.song s
JOIN streamingservice.content c ON c.content_id = s.content_id
WHERE s.audio_uri IS NOT NULL
  AND (s.lyrics IS NULL OR s.lyrics = '')
  AND NOT EXISTS (
    SELECT 1 FROM streamingservice.musicremovalitem i
    JOIN streamingservice.musicremoval r ON r.removal_id = i.removal_id
    WHERE i.song_id = s.song_id AND r.status <> 'restored')
"""


def now():
    return datetime.now(UTC)


def aware(moment):
    return None if moment is None else moment.replace(tzinfo=moment.tzinfo or UTC)


def fetch(url, agent, accept="application/json"):
    request = urllib.request.Request(url, headers={"User-Agent": agent, "Accept": accept})
    with urllib.request.urlopen(request, timeout=20) as response:
        return response.read(2_000_000).decode("utf-8", errors="replace")


class Web:
    def __init__(self, site_url, get=fetch, pause=MUSICBRAINZ_PAUSE, clock=time):
        self.agent = f"Caligo/1.0 (+{site_url})"
        self.get = get
        self.pause = pause
        self.clock = clock
        self.last = None

    def json(self, url, polite=False):
        if polite:
            self.wait()
        return json.loads(self.get(url, self.agent))

    def text(self, url, polite=False):
        if polite:
            self.wait()
        return self.get(url, self.agent, "application/rss+xml, application/atom+xml, text/xml")

    def wait(self):
        if self.last is not None:
            pause = self.last + self.pause - self.clock.monotonic()
            if pause > 0:
                self.clock.sleep(pause)
        self.last = self.clock.monotonic()


def same(left, right):
    return " ".join(str(left or "").casefold().split()) == " ".join(str(right or "").casefold().split())


def quoted(value):
    return str(value).replace('"', " ")


def best(entries, name):
    for entry in entries:
        if int(entry.get("score", 0)) >= MATCH and same(entry.get("name") or entry.get("title"), name):
            return entry.get("id")
    return None


def find_artist(web, name):
    query = urllib.parse.quote(f'artist:"{quoted(name)}"')
    return best(web.json(f"{MUSICBRAINZ}artist?query={query}&fmt=json&limit=5", polite=True).get("artists", []), name)


def find_release(web, title, artist):
    query = urllib.parse.quote(f'releasegroup:"{quoted(title)}" AND artist:"{quoted(artist)}"')
    found = web.json(f"{MUSICBRAINZ}release-group?query={query}&fmt=json&limit=5", polite=True)
    return best(found.get("release-groups", []), title)


def summary(web, entity, mbid):
    details = web.json(f"{MUSICBRAINZ}{entity}/{mbid}?inc=url-rels&fmt=json", polite=True)
    for relation in details.get("relations", []):
        if relation.get("type") != "wikidata":
            continue
        qid = str(relation.get("url", {}).get("resource", "")).rstrip("/").rsplit("/", 1)[-1]
        if not re.fullmatch(r"Q\d+", qid):
            continue
        title = web.json(WIKIDATA.format(qid)).get("entities", {}).get(qid, {}).get("sitelinks", {}).get(
            "enwiki", {}).get("title")
        if not title:
            continue
        slug = urllib.parse.quote(title.replace(" ", "_"), safe="")
        page = web.json(WIKIPEDIA.format(slug))
        extract = str(page.get("extract") or "").strip()
        if page.get("type") == "standard" and extract:
            link = page.get("content_urls", {}).get("desktop", {}).get("page") or f"https://en.wikipedia.org/wiki/{slug}"
            return extract[:MAX_SUMMARY], "Wikipedia", link
    return None, None, None


def public_artists(api_url, get):
    return [artist for artist in json.loads(get(f"{api_url}/api/releases/artists", "Caligo-ML"))
            if isinstance(artist.get("id"), int) and str(artist.get("name") or "").strip()]


def public_releases(api_url, get):
    releases, cursor = [], None
    while len(releases) < MAX_RELEASES:
        url = f"{api_url}/api/releases?limit=50" + (f"&cursor={urllib.parse.quote(cursor)}" if cursor else "")
        page = json.loads(get(url, "Caligo-ML"))
        releases.extend(release for release in page.get("items", []) if release.get("artists"))
        cursor = page.get("nextCursor")
        if not cursor:
            break
    return releases


def due(items, checked, key, limit, refresh=REFRESH):
    stale = now() - refresh
    waiting = [item for item in items if aware(checked.get(key(item))) is None or aware(checked[key(item)]) < stale]
    waiting.sort(key=lambda item: aware(checked.get(key(item))) or datetime.min.replace(tzinfo=UTC))
    return waiting[:limit]


def release_key(release):
    return f"{release.get('kind', 'album')}:{release['id']}"


def gather_info(state, limit=PER_RUN, get=fetch, clock=time):
    settings = state.settings
    if not settings.site_url or not settings.api_url:
        return {"skipped": "set ML_SITE_URL and ML_API_URL to gather artist and album details"}
    web = Web(settings.site_url, get, clock=clock)
    artists = public_artists(settings.api_url, get)
    releases = public_releases(settings.api_url, get)
    with state.engine.connect() as connection:
        artists_checked = dict(connection.execute(select(artist_info.c.artist_id, artist_info.c.checked_at)).all())
        releases_checked = dict(connection.execute(select(release_info.c.release_key, release_info.c.checked_at)).all())
    found, failed, busy = 0, 0, False
    for artist in due(artists, artists_checked, lambda item: item["id"], limit):
        try:
            mbid = find_artist(web, artist["name"])
            text, source, link = summary(web, "artist", mbid) if mbid else (None, None, None)
        except urllib.error.HTTPError as error:
            failed += 1
            if error.code == BUSY:
                busy = True
                break
            continue
        except FAILURES:
            failed += 1
            continue
        found += text is not None
        with state.engine.begin() as connection:
            upsert(connection, artist_info, {"artist_id": artist["id"], "name": artist["name"][:255], "mbid": mbid,
                                             "summary": text, "source_name": source, "source_url": link,
                                             "checked_at": now()}, ["artist_id"])
    for release in [] if busy else due(releases, releases_checked, release_key, limit):
        try:
            mbid = find_release(web, release["title"], release["artists"][0])
            text, source, link = summary(web, "release-group", mbid) if mbid else (None, None, None)
        except urllib.error.HTTPError as error:
            failed += 1
            if error.code == BUSY:
                busy = True
                break
            continue
        except FAILURES:
            failed += 1
            continue
        found += text is not None
        with state.engine.begin() as connection:
            upsert(connection, release_info, {"release_key": release_key(release), "title": release["title"][:255],
                                              "mbid": mbid, "summary": text, "source_name": source,
                                              "source_url": link, "checked_at": now()}, ["release_key"])
    return {"artists": len(artists), "releases": len(releases), "summaries_found": found, "failed": failed,
            "stopped_early": busy}


def feed_items(document):
    root = ElementTree.fromstring(document)
    atom = "{http://www.w3.org/2005/Atom}"
    for item in root.iter("item"):
        yield ((item.findtext("title") or "").strip(), (item.findtext("link") or "").strip(),
               dated(item.findtext("pubDate")))
    for entry in root.iter(f"{atom}entry"):
        link = entry.find(f"{atom}link")
        yield ((entry.findtext(f"{atom}title") or "").strip(), (link.get("href") if link is not None else "") or "",
               dated(entry.findtext(f"{atom}updated") or entry.findtext(f"{atom}published")))


def dated(value):
    if not value:
        return None
    try:
        moment = parsedate_to_datetime(value)
    except (TypeError, ValueError):
        try:
            moment = datetime.fromisoformat(value.strip().replace("Z", "+00:00"))
        except ValueError:
            return None
    return aware(moment)


def keep_news(state, feed, items, patterns):
    source = urllib.parse.urlsplit(feed).hostname or feed
    kept = 0
    with state.engine.begin() as connection:
        for title, link, published in items:
            if not title or not link.startswith(("https://", "http://")):
                continue
            for artist_id, pattern in patterns:
                if pattern.search(title):
                    upsert(connection, artist_news, {"artist_id": artist_id, "title": title[:300], "link": link[:1000],
                                                     "published_at": published, "source": source[:200],
                                                     "found_at": now()}, ["artist_id", "link"])
                    kept += 1
    return kept


def gather_news(state, get=fetch, clock=time, limit=NEWS_PER_RUN):
    settings = state.settings
    if not settings.news_feeds or not settings.site_url or not settings.api_url:
        return {"skipped": "set ML_NEWS_FEEDS, ML_SITE_URL and ML_API_URL to gather artist news"}
    web = Web(settings.site_url, get, pause=NEWS_PAUSE, clock=clock)
    artists = [artist for artist in public_artists(settings.api_url, get) if len(artist["name"].strip()) >= 3]
    patterns = {artist["id"]: re.compile(rf"(?<!\w){re.escape(artist['name'].strip())}(?!\w)", re.IGNORECASE)
                for artist in artists}
    general = [feed for feed in settings.news_feeds if ARTIST not in feed]
    templates = [feed for feed in settings.news_feeds if ARTIST in feed]
    stored, failed, read = 0, 0, 0

    for feed in general:
        try:
            items = list(feed_items(web.text(feed, polite=True)))
        except (OSError, ElementTree.ParseError, ValueError):
            failed += 1
            continue
        read += 1
        stored += keep_news(state, feed, items, list(patterns.items()))

    with state.engine.connect() as connection:
        checked = dict(connection.execute(select(news_checks.c.artist_id, news_checks.c.checked_at)).all())
    turn = sorted(artists, key=lambda artist: aware(checked.get(artist["id"])) or datetime.min.replace(tzinfo=UTC))
    for artist in turn[:limit] if templates else []:
        name = urllib.parse.quote_plus(artist["name"].strip())
        for template in templates:
            feed = template.replace(ARTIST, name)
            try:
                items = list(feed_items(web.text(feed, polite=True)))
            except (OSError, ElementTree.ParseError, ValueError):
                failed += 1
                continue
            read += 1
            stored += keep_news(state, feed, items, [(artist["id"], patterns[artist["id"]])])
        with state.engine.begin() as connection:
            upsert(connection, news_checks, {"artist_id": artist["id"], "checked_at": now()}, ["artist_id"])

    with state.engine.begin() as connection:
        connection.execute(delete(artist_news).where(artist_news.c.found_at < now() - NEWS_KEPT))
    return {"feeds": read, "matches": stored, "failed": failed}


def catalog_songs(catalog, root):
    with catalog.connect() as connection:
        if connection.dialect.name == "postgresql":
            connection.execute(text("SET TRANSACTION READ ONLY"))
        rows = connection.execute(text(CATALOG_SONGS)).mappings().all()
    found = {}
    for row in rows:
        path = song_key(row["audio_uri"] or "")
        if path is None or not str(row["title"] or "").strip() or not str(row["artist"] or "").strip():
            continue
        if private_path(root, path):
            continue
        found.setdefault(row["content_id"], {**row, "path": path})
    return list(found.values())


def lyrics_due(songs, checked, limit):
    retry = now() - LYRICS_RETRY
    waiting = [song for song in songs if song["content_id"] not in checked
               or (not checked[song["content_id"]][0] and aware(checked[song["content_id"]][1]) < retry)]
    waiting.sort(key=lambda song: aware(checked[song["content_id"]][1]) if song["content_id"] in checked
                 else datetime.min.replace(tzinfo=UTC))
    return waiting[:limit]


def near(entry, seconds):
    duration = entry.get("duration")
    return not seconds or not isinstance(duration, int | float) or abs(duration - seconds) <= LYRICS_SLACK


def find_lyrics(web, song):
    seconds = round(float(song["minutes"] or 0) * 60)
    names = {"track_name": song["title"], "artist_name": song["artist"]}
    if seconds and song["album"]:
        exact = urllib.parse.urlencode({**names, "album_name": song["album"], "duration": seconds})
        try:
            entry = web.json(f"{LRCLIB}get?{exact}", polite=True)
            if isinstance(entry, dict) and near(entry, seconds):
                return entry
        except urllib.error.HTTPError as error:
            if error.code != 404:
                raise
    results = web.json(f"{LRCLIB}search?{urllib.parse.urlencode(names)}", polite=True)
    for entry in results if isinstance(results, list) else []:
        if (isinstance(entry, dict) and same(entry.get("trackName"), song["title"])
                and same(entry.get("artistName"), song["artist"]) and near(entry, seconds)):
            return entry
    return None


def kept(value):
    return str(value or "").strip()[:MAX_LYRICS] or None


def gather_lyrics(state, limit=LYRICS_PER_RUN, get=fetch, clock=time):
    settings = state.settings
    if state.catalog is None or not settings.site_url:
        return {"skipped": "set ML_CATALOG_DATABASE_URL and ML_SITE_URL to gather lyrics"}
    web = Web(settings.site_url, get, pause=LYRICS_PAUSE, clock=clock)
    songs = catalog_songs(state.catalog, settings.music_root)
    with state.engine.connect() as connection:
        checked = {row.content_id: (row.found, row.checked_at) for row in connection.execute(
            select(lyrics.c.content_id, lyrics.c.found, lyrics.c.checked_at))}
    found, missing, failed, busy = 0, 0, 0, False
    for song in lyrics_due(songs, checked, limit):
        try:
            entry = find_lyrics(web, song)
        except urllib.error.HTTPError as error:
            failed += 1
            if error.code in (BUSY, TOO_MANY):
                busy = True
                break
            continue
        except FAILURES:
            failed += 1
            continue
        plain = kept(entry.get("plainLyrics")) if entry else None
        synced = kept(entry.get("syncedLyrics")) if entry else None
        instrumental = bool(entry and entry.get("instrumental"))
        hit = bool(plain or synced or instrumental)
        found += hit
        missing += not hit
        with state.engine.begin() as connection:
            upsert(connection, lyrics, {"content_id": song["content_id"], "path": song["path"], "plain": plain,
                                        "synced": synced, "instrumental": instrumental, "found": hit,
                                        "checked_at": now()}, ["content_id"])
    return {"songs": len(songs), "found": found, "missing": missing, "failed": failed, "stopped_early": busy}


class Busy(Exception):
    pass


def deezer(web, path):
    found = web.json(f"{DEEZER}{path}", polite=True)
    problem = found.get("error") if isinstance(found, dict) else None
    if problem:
        if isinstance(problem, dict) and problem.get("code") == DEEZER_QUOTA:
            raise Busy
        raise ValueError("Deezer could not answer.")
    return found


def plain_query(*words):
    return urllib.parse.quote(" ".join(" ".join(quoted(word).split()) for word in words))


def deezer_artist(web, name):
    for entry in deezer(web, f"search/artist?q={plain_query(name)}&limit=10").get("data", []):
        if same(entry.get("name"), name):
            return entry
    return None


def artist_tags(web, mbid):
    details = web.json(f"{MUSICBRAINZ}artist/{mbid}?inc=tags&fmt=json", polite=True)
    tags = [(int(tag.get("count") or 0), str(tag.get("name") or "").strip()) for tag in details.get("tags", [])]
    return [name[:TAG_LENGTH] for count, name in sorted(tags, key=lambda tag: (-tag[0], tag[1]))
            if count > 0 and name][:TAGS_KEPT]


def outside_artist(web, artist, mbid, previous=(), missed=None):
    found = deezer_artist(web, artist["name"])
    related = []
    if found is not None:
        listed = deezer(web, f"artist/{int(found['id'])}/related?limit={RELATED_KEPT}").get("data", [])
        related = [{"id": int(entry["id"]), "name": str(entry["name"]).strip()[:255],
                    "fans": int(entry.get("nb_fan") or 0)}
                   for entry in listed if entry.get("id") and str(entry.get("name") or "").strip()]
    tags = list(previous or [])
    if mbid:
        try:
            tags = artist_tags(web, mbid)
        except FAILURES:
            if missed is not None:
                missed.append(artist["id"])
    return {"artist_id": artist["id"], "name": artist["name"][:255],
            "deezer_id": int(found["id"]) if found else None, "fans": int(found.get("nb_fan") or 0) if found else None,
            "related": related[:RELATED_KEPT], "tags": tags, "checked_at": now()}


def outside_track(web, song):
    query = plain_query(song["artist"], song["title"])
    for entry in deezer(web, f"search/track?q={query}&limit=10").get("data", []):
        named = same(entry.get("title"), song["title"]) or same(entry.get("title_short"), song["title"])
        if named and same((entry.get("artist") or {}).get("name"), song["artist"]):
            details = deezer(web, f"track/{int(entry['id'])}")
            bpm = float(details.get("bpm") or 0)
            rank = int(details.get("rank") or entry.get("rank") or 0)
            return {"content_id": song["content_id"], "deezer_id": int(entry["id"]), "bpm": bpm if bpm > 0 else None,
                    "rank": rank or None, "checked_at": now()}
    return {"content_id": song["content_id"], "deezer_id": None, "bpm": None, "rank": None, "checked_at": now()}


def attempt(lookup, item):
    try:
        return lookup(item), False
    except Busy:
        return None, True
    except urllib.error.HTTPError as error:
        return None, error.code in (BUSY, TOO_MANY)
    except FAILURES:
        return None, False


def gather_outside(state, limit=OUTSIDE_PER_RUN, get=fetch, clock=time):
    settings = state.settings
    if state.catalog is None or not settings.site_url:
        return {"skipped": "set ML_CATALOG_DATABASE_URL and ML_SITE_URL to gather outside music data"}
    web = Web(settings.site_url, get, clock=clock)
    public, credits = love.public_catalog(state.catalog, settings.music_root)
    artists = {}
    for song in sorted(public):
        for artist_id, name in credits.get(song, []):
            artists.setdefault(artist_id, {"id": artist_id, "name": name})
    tracks = [{"content_id": song, "title": public[song]["title"], "artist": credits[song][0][1]}
              for song in sorted(public) if song in credits and str(public[song]["title"] or "").strip()]
    with state.engine.connect() as connection:
        mbids = dict(connection.execute(select(artist_info.c.artist_id, artist_info.c.mbid)).all())
        stored = {row[0]: (aware(row[1]), row[2]) for row in connection.execute(
            select(outside_artists.c.artist_id, outside_artists.c.checked_at, outside_artists.c.tags)).all()}
        tracks_seen = dict(connection.execute(select(outside_tracks.c.content_id, outside_tracks.c.checked_at)).all())
    early = OUTSIDE_REFRESH - TAGS_RETRY
    artists_seen = {artist_id: checked - early if mbids.get(artist_id) and not tags else checked
                    for artist_id, (checked, tags) in stored.items()}
    missed = []
    jobs = [(outside_artists, "artist_id",
             lambda artist: outside_artist(web, artist, mbids.get(artist["id"]),
                                           (stored.get(artist["id"]) or (None, []))[1], missed),
             due(list(artists.values()), artists_seen, lambda item: item["id"], limit, OUTSIDE_REFRESH)),
            (outside_tracks, "content_id", lambda song: outside_track(web, song),
             due(tracks, tracks_seen, lambda item: item["content_id"], limit, OUTSIDE_REFRESH))]
    checked, failed, busy = {"artist_id": 0, "content_id": 0}, 0, False
    for table, key, lookup, waiting in jobs:
        for item in [] if busy else waiting:
            row, busy = attempt(lookup, item)
            if row is None:
                failed += 1
                if busy:
                    break
                continue
            with state.engine.begin() as connection:
                upsert(connection, table, row, [key])
            checked[key] += 1
    return {"artists": len(artists), "tracks": len(tracks), "artists_checked": checked["artist_id"],
            "tracks_checked": checked["content_id"], "tags_missed": len(missed), "failed": failed,
            "stopped_early": busy}
