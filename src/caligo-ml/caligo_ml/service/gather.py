import json
import re
import time
import urllib.error
import urllib.parse
import urllib.request
import xml.etree.ElementTree as ElementTree
from datetime import UTC, datetime, timedelta
from email.utils import parsedate_to_datetime

from sqlalchemy import delete, select

from caligo_ml.service.store import artist_info, artist_news, news_checks, release_info, upsert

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


def due(items, checked, key, limit):
    stale = now() - REFRESH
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
