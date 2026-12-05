import math
import time
from collections import defaultdict
from datetime import UTC, datetime, timedelta

from sqlalchemy import delete, insert, select, text, update

from caligo_ml.service import gather, love
from caligo_ml.service.store import music_suggestions, outside_artists

SOURCES = 15
RELATED_USED = 40
ALBUMS_PER_ARTIST = 50
PER_ARTIST = 2
KEPT = 30
REAL_WEIGHT = 3.0
RECENT = timedelta(days=2 * 365)
RECENT_BONUS = 0.25
FANS_WEIGHT = 0.05
KINDS = ("album", "ep")
NEW = "new"
QUEUED = "queued"
DISMISSED = "dismissed"
DECISIONS = (QUEUED, DISMISSED)
REASON_LENGTH = 200
RETRY = 6 * 3600

CATALOG_RELEASES = """
SELECT al.title, a.name FROM streamingservice.album al
JOIN streamingservice.albumartist aa ON aa.album_id = al.album_id
JOIN streamingservice.artist a ON a.artist_id = aa.artist_id
UNION ALL
SELECT si.title, a.name FROM streamingservice.single si
JOIN streamingservice.singleartist sa ON sa.single_id = si.single_id
JOIN streamingservice.artist a ON a.artist_id = sa.artist_id
UNION ALL
SELECT title, artist FROM streamingservice.musicremoval WHERE status <> 'restored'
"""
REQUESTS = "SELECT query, title, artist FROM streamingservice.musicrequest"


def now():
    return datetime.now(UTC)


def pair(artist, title):
    return f"{love.folded(artist)}\n{love.folded(title)}"


def asked_for(artist, title):
    return love.folded(f"{artist} - {title}")


def known_releases(catalog):
    with love.reading(catalog) as connection:
        releases = connection.execute(text(CATALOG_RELEASES)).all()
        requests = connection.execute(text(REQUESTS)).all()
    pairs = {pair(artist, title) for title, artist in releases if title}
    pairs |= {pair(artist, title) for _, title, artist in requests if title and artist}
    return pairs, {love.folded(query) for query, _, _ in requests if query}


def loved_artists(taste):
    weights = defaultdict(float)
    for (user, song), value in love.preferences(taste.ratings, taste.plays).items():
        credited = taste.artists.get(song)
        if value > 0 and credited:
            weights[credited[0][0]] += value * (1.0 if user in taste.demo else REAL_WEIGHT)
    return dict(weights)


def most_loved(weights):
    return sorted(weights, key=lambda artist: (-weights[artist], artist))[:SOURCES]


def related_artists(weights, sources, outside, names):
    top = max((weights[artist] for artist in sources), default=0.0)
    score, fans, credit, name = defaultdict(float), {}, defaultdict(dict), {}
    for source in sources:
        listed = outside.get(source) or []
        for position, entry in enumerate(listed):
            if not isinstance(entry, dict) or not entry.get("id") or not str(entry.get("name") or "").strip():
                continue
            related = int(entry["id"])
            share = weights[source] / top * (1.0 - position / max(len(listed), 1))
            score[related] += share
            credit[related][source] = credit[related].get(source, 0.0) + share
            fans[related] = int(entry.get("fans") or 0)
            name[related] = str(entry["name"]).strip()
    chosen = sorted(score, key=lambda artist: (-score[artist], artist))[:RELATED_USED]
    return [{"id": artist, "name": name[artist], "score": score[artist], "fans": fans[artist],
             "reason": reason([names[source] for source in sorted(credit[artist], key=lambda source: (
                 -credit[artist][source], source))])} for artist in chosen]


def reason(sources):
    named = [source for source in sources if source][:2]
    return f"Fans of {' and '.join(named)}"[:REASON_LENGTH] if named else "Close to what people love here"


def released(value):
    try:
        return datetime.strptime(str(value), "%Y-%m-%d").replace(tzinfo=UTC)
    except ValueError:
        return None


def albums_of(web, artist):
    found = gather.deezer(web, f"artist/{artist['id']}/albums?limit={ALBUMS_PER_ARTIST}").get("data", [])
    albums = []
    for entry in found:
        title = str(entry.get("title") or "").strip()
        if entry.get("record_type") not in KINDS or not title or not entry.get("id"):
            continue
        day = released(entry.get("release_date"))
        recent = day is not None and now() - day <= RECENT
        score = artist["score"] + RECENT_BONUS * recent + FANS_WEIGHT * math.log10(1 + int(entry.get("fans") or 0))
        albums.append({"deezer_id": int(entry["id"]), "title": title[:500], "artist": artist["name"][:255],
                       "cover": str(entry.get("cover_medium") or "")[:500] or None,
                       "release_date": str(entry.get("release_date") or "")[:10] or None,
                       "score": round(score, 6), "reason": artist["reason"], "fans": int(entry.get("fans") or 0)})
    return albums


def suggest_music(state, get=gather.fetch, clock=time):
    settings = state.settings
    if state.catalog is None or not settings.site_url:
        return {"skipped": "set ML_CATALOG_DATABASE_URL and ML_SITE_URL to suggest new music"}
    taste = love.read_taste(state.catalog, settings.music_root)
    names = {artist_id: name for credited in taste.artists.values() for artist_id, name in credited}
    with state.engine.connect() as connection:
        outside = dict(connection.execute(select(outside_artists.c.artist_id, outside_artists.c.related)).all())
        decided = connection.execute(select(music_suggestions.c.deezer_id, music_suggestions.c.match_key)
                                     .where(music_suggestions.c.status.in_(DECISIONS))).all()
    weights = loved_artists(taste)
    sources = most_loved(weights)
    waiting = [artist for artist in sources if artist not in outside]
    if not sources:
        return {"skipped": "nothing is loved yet", "again": RETRY}
    if waiting:
        return {"skipped": "waiting for outside data on the most loved artists", "waiting": len(waiting),
                "again": RETRY}
    related = related_artists(weights, sources, outside, names)
    if not related:
        return {"skipped": "no related artists", "kept": 0}
    pairs, queries = known_releases(state.catalog)
    pairs |= {key for _, key in decided}
    skipped_ids = {deezer_id for deezer_id, _ in decided}
    web = gather.Web(settings.site_url, get, clock=clock)
    found, failed = [], 0
    for artist in related:
        albums, busy = gather.attempt(lambda item: albums_of(web, item), artist)
        if busy:
            return {"stopped_early": True, "artists": len(related), "kept": None, "again": RETRY}
        if albums is None:
            failed += 1
            continue
        found.extend(albums)
    chosen, seen, per_artist = [], set(), defaultdict(int)
    for album in sorted(found, key=lambda album: (-album["fans"], -album["score"], album["deezer_id"])):
        key = pair(album["artist"], album["title"])
        if (key in pairs or key in seen or album["deezer_id"] in skipped_ids
                or per_artist[album["artist"]] >= PER_ARTIST
                or asked_for(album["artist"], album["title"]) in queries):
            continue
        seen.add(key)
        per_artist[album["artist"]] += 1
        chosen.append(album)
    kept = [{**{name: value for name, value in album.items() if name != "fans"},
             "match_key": pair(album["artist"], album["title"])[:520], "status": NEW, "suggested_at": now(),
             "decided_at": None}
            for album in sorted(chosen, key=lambda album: (-album["score"], album["deezer_id"]))[:KEPT]]
    with state.engine.begin() as connection:
        connection.execute(delete(music_suggestions).where(music_suggestions.c.status == NEW))
        if kept:
            connection.execute(insert(music_suggestions), kept)
    return {"artists": len(related), "albums": len(found), "kept": len(kept), "failed": failed,
            "stopped_early": False}


def shown(row):
    return {"id": row["id"], "title": row["title"], "artist": row["artist"], "cover": row["cover"],
            "releaseDate": row["release_date"], "reason": row["reason"]}


def open_suggestions(engine):
    with engine.connect() as connection:
        rows = connection.execute(select(music_suggestions).where(music_suggestions.c.status == NEW)
                                  .order_by(music_suggestions.c.score.desc(), music_suggestions.c.id)).mappings()
        return [shown(row) for row in rows]


def open_suggestion(engine, suggestion_id):
    with engine.connect() as connection:
        row = connection.execute(select(music_suggestions).where(
            (music_suggestions.c.id == suggestion_id) & (music_suggestions.c.status == NEW))).mappings().first()
    return None if row is None else shown(row)


def decide(engine, suggestion_id, decision):
    with engine.begin() as connection:
        changed = connection.execute(update(music_suggestions).where(
            (music_suggestions.c.id == suggestion_id) & (music_suggestions.c.status == NEW))
            .values(status=decision, decided_at=now()))
    return changed.rowcount == 1
