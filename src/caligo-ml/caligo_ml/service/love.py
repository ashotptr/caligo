import math
from collections import Counter, defaultdict
from contextlib import contextmanager
from dataclasses import dataclass
from datetime import UTC, datetime

import numpy as np
from sqlalchemy import delete, insert, select, text

from caligo_ml.algorithms.factorisation import AlternatingLeastSquares
from caligo_ml.service.library import private_path, song_key
from caligo_ml.service.store import love_predictions, outside_artists, outside_tracks, songs

TOP = 20
K = 10
TEST_SHARE = 0.2
MIN_HEARD = 5
MIN_TEST_PEOPLE = 5
BLENDS = (0.0, 0.25, 0.5, 0.75, 1.0)
DEMO = "@demo.invalid"
UNKNOWN = "unknown"
LIKE_WEIGHT = 2.0
MOOD = ("energy", "valence", "danceability")
MOOD_SIZE = len(MOOD) + 1
SLOW_BPM = 60.0
BPM_SPAN = 120.0
WEIGHTS = {"genre": 0.35, "artist": 0.25, "related": 0.15, "tags": 0.15, "mood": 0.10}
SAME_GENRE = 0.5
SAME_MOOD = 0.9
SEED = 7
REASON_LENGTH = 200

SONGS = """
SELECT s.content_id, s.audio_uri, c.title
FROM streamingservice.song s
JOIN streamingservice.content c ON c.content_id = s.content_id
WHERE s.audio_uri IS NOT NULL
  AND NOT EXISTS (
    SELECT 1 FROM streamingservice.musicremovalitem i
    JOIN streamingservice.musicremoval r ON r.removal_id = i.removal_id
    WHERE i.song_id = s.song_id AND r.status <> 'restored')
"""
ARTISTS = """
SELECT s.content_id, a.artist_id, a.name, sa.role
FROM streamingservice.songartist sa
JOIN streamingservice.song s ON s.song_id = sa.song_id
JOIN streamingservice.artist a ON a.artist_id = sa.artist_id
"""
GENRES = "SELECT content_id, genre_id FROM streamingservice.contentgenres"
PEOPLE = 'SELECT user_id, email FROM streamingservice."user"'
RATINGS = ("SELECT user_id, content_id, CAST(liked AS integer) AS liked, rating "
           "FROM streamingservice.usercontentinteraction")
PLAYS = 'SELECT user_id, content_id, "date" AS played_at FROM streamingservice.watchhistory'


def now():
    return datetime.now(UTC)


def folded(value):
    return " ".join(str(value or "").casefold().split())


@dataclass
class Taste:
    songs: dict
    artists: dict
    genres: dict
    demo: set
    ratings: list
    plays: list


@dataclass
class Outside:
    related: dict
    tags: dict
    mood: dict
    rank: dict


@contextmanager
def reading(catalog):
    with catalog.connect() as connection:
        if connection.dialect.name == "postgresql":
            connection.execute(text("SET TRANSACTION READ ONLY"))
        yield connection


def read_songs(connection, root):
    public = {}
    for row in connection.execute(text(SONGS)).mappings():
        path = song_key(row["audio_uri"] or "")
        if path is not None and not private_path(root, path):
            public[row["content_id"]] = {"title": row["title"], "path": path}
    artists = defaultdict(list)
    rows = connection.execute(text(ARTISTS)).mappings().all()
    for row in sorted(rows, key=lambda row: (row["role"] != "primary", row["artist_id"])):
        name = folded(row["name"])
        credited = artists[row["content_id"]]
        if row["content_id"] in public and name and name != UNKNOWN and all(
                row["artist_id"] != known for known, _ in credited):
            credited.append((row["artist_id"], row["name"]))
    return public, {song: credited for song, credited in artists.items() if credited}


def public_catalog(catalog, root):
    with reading(catalog) as connection:
        return read_songs(connection, root)


def read_taste(catalog, root):
    with reading(catalog) as connection:
        public, artists = read_songs(connection, root)
        genre_rows = connection.execute(text(GENRES)).all()
        people = connection.execute(text(PEOPLE)).all()
        ratings = connection.execute(text(RATINGS)).all()
        plays = connection.execute(text(PLAYS)).all()
    genres = defaultdict(set)
    for content_id, genre_id in genre_rows:
        if content_id in public:
            genres[content_id].add(genre_id)
    demo = {user for user, email in people if folded(email).endswith(DEMO)}
    return Taste(public, artists, {song: frozenset(found) for song, found in genres.items()}, demo,
                 [tuple(row) for row in ratings if row[1] in public],
                 [tuple(row) for row in plays if row[1] in public])


def tempo(bpm):
    return min(max((float(bpm) - SLOW_BPM) / BPM_SPAN, 0.0), 1.0)


def read_outside(engine, taste):
    with engine.connect() as connection:
        artist_rows = connection.execute(select(outside_artists.c.artist_id, outside_artists.c.related,
                                                outside_artists.c.tags)).all()
        track_rows = connection.execute(select(outside_tracks.c.content_id, outside_tracks.c.bpm,
                                               outside_tracks.c.rank)).all()
        analysed = connection.execute(select(songs.c.path, *(songs.c[name] for name in MOOD))
                                      .where(songs.c.problem.is_(None))).mappings().all()
    related = {artist: {folded(entry.get("name")) for entry in listed or [] if isinstance(entry, dict)
                        and folded(entry.get("name"))} for artist, listed, _ in artist_rows}
    tags = {artist: {folded(tag) for tag in labels or [] if folded(tag)} for artist, _, labels in artist_rows}
    tempos = {song: tempo(bpm) for song, bpm, _ in track_rows if bpm}
    rank = {song: float(value) for song, _, value in track_rows if value}
    by_path = {row["path"]: row for row in analysed}
    mood = {}
    for content_id, song in taste.songs.items():
        row = by_path.get(song["path"])
        values = [math.nan if row is None or row[name] is None else float(row[name]) for name in MOOD]
        values.append(tempos.get(content_id, math.nan))
        if not all(math.isnan(value) for value in values):
            mood[content_id] = np.array(values)
    return Outside(related, tags, mood, rank)


def preferences(ratings, plays):
    score = defaultdict(float)
    for (user, song), count in Counter((user, song) for user, song, _ in plays).items():
        score[user, song] += math.log1p(count)
    for user, song, liked, rating in ratings:
        value = LIKE_WEIGHT if liked == 1 else -LIKE_WEIGHT if liked == 0 else 0.0
        if rating is not None:
            value += (float(rating) - 5.0) / 2.5
        score[user, song] += value
    return dict(score)


def split(ratings, plays, share=TEST_SHARE):
    first = {}
    for user, song, played_at in plays:
        if (user, song) not in first or played_at < first[user, song]:
            first[user, song] = played_at
    heard = defaultdict(list)
    for (user, song), played_at in first.items():
        heard[user].append((played_at, song))
    full = preferences(ratings, plays)
    removed, wanted = {}, {}
    for user, songs_heard in heard.items():
        if len(songs_heard) < MIN_HEARD:
            continue
        songs_heard.sort()
        latest = {song for _, song in songs_heard[-max(1, round(len(songs_heard) * share)):]}
        removed[user] = latest
        liked = {song for song in latest if full.get((user, song), 0.0) > 0}
        if liked:
            wanted[user] = liked
    kept_plays = [play for play in plays if play[1] not in removed.get(play[0], ())]
    kept_ratings = [rating for rating in ratings if rating[1] not in removed.get(rating[0], ())]
    return kept_ratings, kept_plays, wanted


def rank_scale(values):
    order = np.argsort(np.argsort(values, kind="stable"), kind="stable")
    return order / max(len(values) - 1, 1)


def apart(left, right):
    squared = (left - right) ** 2
    present = ~np.isnan(squared)
    return math.sqrt(float(squared[present].mean())) if present.any() else math.inf


class Model:
    def __init__(self, taste, outside, prefs, rank=8, regularisation=2.0, iterations=30):
        self.taste, self.outside = taste, outside
        self.ids = sorted(taste.songs)
        self.index = {content_id: position for position, content_id in enumerate(self.ids)}
        self.prefs = {key: value for key, value in prefs.items() if key[1] in self.index}
        self.positives, self.known = defaultdict(set), defaultdict(set)
        for (user, song), value in self.prefs.items():
            self.known[user].add(song)
            if value > 0:
                self.positives[user].add(song)
        self.popularity = np.zeros(len(self.ids))
        for liked in self.positives.values():
            for song in liked:
                self.popularity[self.index[song]] += 1
        outside_rank = np.array([outside.rank.get(song, 0.0) for song in self.ids])
        self.tie = (self.popularity / (self.popularity.max(initial=0.0) + 1.0) * 1e-6
                    + outside_rank / (outside_rank.max(initial=0.0) + 1.0) * 1e-7)
        self.genre_matrix = self.matrix(lambda song: taste.genres.get(song, ()))
        self.artist_matrix = self.matrix(lambda song: [artist for artist, _ in taste.artists.get(song, [])])
        self.tag_matrix = self.matrix(lambda song: set().union(
            *(outside.tags.get(artist, set()) for artist, _ in taste.artists.get(song, []))))
        self.names = [{folded(name) for _, name in taste.artists.get(song, [])} for song in self.ids]
        blank = np.full(MOOD_SIZE, np.nan)
        self.mood = np.array([outside.mood.get(song, blank) for song in self.ids]).reshape(len(self.ids), MOOD_SIZE)
        self.fit(rank, regularisation, iterations)

    def matrix(self, labels_of):
        labels, rows, cols = {}, [], []
        for position, song in enumerate(self.ids):
            for label in labels_of(song):
                rows.append(position)
                cols.append(labels.setdefault(label, len(labels)))
        grid = np.zeros((len(self.ids), max(len(labels), 1)))
        if rows:
            grid[rows, cols] = 1.0
        return grid

    def fit(self, rank, regularisation, iterations):
        rng = np.random.default_rng(SEED)
        self.people = {user: position for position, user in enumerate(sorted({user for user, _ in self.prefs}))}
        users, items, targets = [], [], []
        for (user, song), value in self.prefs.items():
            users.append(self.people[user])
            items.append(self.index[song])
            targets.append(value)
        for user, person in self.people.items():
            unknown = [position for position, song in enumerate(self.ids) if song not in self.known[user]]
            count = min(len(unknown), max(3, len(self.positives[user])))
            for position in rng.choice(unknown, size=count, replace=False) if count else []:
                users.append(person)
                items.append(int(position))
                targets.append(0.0)
        self.als = AlternatingLeastSquares(rank=rank, regularisation=regularisation, iterations=iterations,
                                           random_state=SEED).fit(users, items, targets) if targets else None

    def liked(self, user):
        return sorted(self.index[song] for song in self.positives[user])

    def collaborative(self, user):
        if self.als is None or user not in self.people:
            return self.popularity.copy()
        person = self.people[user]
        scores = np.full(len(self.ids), self.als.mean_ + self.als.user_bias_[person])
        seen = min(self.als.n_items_, len(self.ids))
        scores[:seen] += self.als.item_bias_[:seen] + self.als.item_factors_[:seen] @ self.als.user_factors_[person]
        return scores

    def genre(self, user):
        liked = self.liked(user)
        if not liked:
            return np.zeros(len(self.ids)), None
        own = self.genre_matrix[liked]
        overlap = self.genre_matrix @ own.T
        union = self.genre_matrix.sum(axis=1)[:, None] + own.sum(axis=1)[None, :] - overlap
        jaccard = np.divide(overlap, union, out=np.zeros_like(overlap), where=union > 0)
        return jaccard.max(axis=1), np.array(liked)[jaccard.argmax(axis=1)]

    def closeness(self, liked):
        own = self.mood[liked]
        seen = ~np.isnan(own)
        counts = seen.sum(axis=0)
        center = np.where(counts > 0, np.where(seen, own, 0.0).sum(axis=0) / np.maximum(counts, 1), np.nan)
        squared = (self.mood - center) ** 2
        present = ~np.isnan(squared)
        dims = present.sum(axis=1)
        distance = np.sqrt(np.where(present, squared, 0.0).sum(axis=1) / np.maximum(dims, 1))
        return np.where(dims > 0, 1.0 - distance, 0.0)

    def features(self, user):
        liked = self.liked(user)
        genre, closest = self.genre(user)
        empty = np.zeros(len(self.ids))
        if not liked:
            return {"genre": genre, "artist": empty, "related": empty, "tags": empty, "mood": empty}, closest, set()
        artist = (self.artist_matrix @ self.artist_matrix[liked].max(axis=0) > 0).astype(float)
        loved = {artist_id for song in self.positives[user] for artist_id, _ in self.taste.artists.get(song, [])}
        near = set().union(*(self.outside.related.get(artist_id, set()) for artist_id in loved))
        related = np.array([1.0 if names & near else 0.0 for names in self.names])
        own_tags = self.tag_matrix[liked].max(axis=0)
        overlap = self.tag_matrix @ own_tags
        union = self.tag_matrix.sum(axis=1) + own_tags.sum() - overlap
        tags = np.divide(overlap, union, out=np.zeros_like(overlap), where=union > 0)
        parts = {"genre": genre, "artist": artist, "related": related, "tags": tags, "mood": self.closeness(liked)}
        return parts, closest, near

    def content(self, user):
        parts, _, _ = self.features(user)
        return sum(WEIGHTS[name] * parts[name] for name in WEIGHTS)

    def scores(self, user, kind, blend=0.5):
        if kind == "popularity":
            return self.popularity + self.tie
        if kind == "genre":
            return self.genre(user)[0] + self.tie
        if kind == "collaborative":
            return self.collaborative(user) + self.tie
        if kind == "content":
            return self.content(user) + self.tie
        return blend * rank_scale(self.collaborative(user)) + (1 - blend) * rank_scale(self.content(user)) + self.tie

    def top(self, user, kind, blend=0.5, count=K):
        scores = self.scores(user, kind, blend)
        picks = np.array([position for position, song in enumerate(self.ids) if song not in self.known[user]],
                         dtype=int)
        ordered = picks[np.argsort(-scores[picks], kind="stable")][:count]
        return [(self.ids[position], float(scores[position])) for position in ordered]


def quality(model, wanted, kind, blend=0.5):
    groups = defaultdict(lambda: [0.0, 0.0, 0])
    for user, songs_wanted in wanted.items():
        hits = len({song for song, _ in model.top(user, kind, blend)} & songs_wanted)
        for group in ("all", "demo" if user in model.taste.demo else "real"):
            groups[group][0] += hits / K
            groups[group][1] += hits / len(songs_wanted)
            groups[group][2] += 1
    return {group: {"precision": round(total[0] / total[2], 4), "recall": round(total[1] / total[2], 4),
                    "people": total[2]} for group, total in groups.items()}


def choose_blend(taste, outside, ratings, plays):
    inner_ratings, inner_plays, wanted = split(ratings, plays)
    if len(wanted) < MIN_TEST_PEOPLE:
        return 0.5
    model = Model(taste, outside, preferences(inner_ratings, inner_plays))
    scored = [(quality(model, wanted, "blend", blend)["all"]["precision"], -abs(blend - 0.5), blend)
              for blend in BLENDS]
    return max(scored)[2]


def evaluate(taste, outside):
    ratings, plays, wanted = split(taste.ratings, taste.plays)
    if len(wanted) < MIN_TEST_PEOPLE:
        return {"serve": False, "reason": f"{len(wanted)} people to test on, {MIN_TEST_PEOPLE} needed"}
    blend = choose_blend(taste, outside, ratings, plays)
    model = Model(taste, outside, preferences(ratings, plays))
    results = {kind: quality(model, wanted, kind, blend)
               for kind in ("popularity", "genre", "collaborative", "content", "blend")}
    baseline = max(results["popularity"]["all"]["precision"], results["genre"]["all"]["precision"])
    serve = results["blend"]["all"]["precision"] > baseline
    return {"serve": serve, "blend": blend, "results": results,
            "reason": "beats both baselines" if serve else "does not beat the baselines"}


def why(model, user, song, parts, closest, near):
    position = model.index[song]
    credited = model.taste.artists.get(song, [])
    loved = {artist_id for liked in model.positives[user] for artist_id, _ in model.taste.artists.get(liked, [])}
    if parts["artist"][position] > 0 and credited:
        return f"More from {next((name for artist_id, name in credited if artist_id in loved), credited[0][1])}"
    if parts["related"][position] > 0 and near:
        for liked in sorted(model.positives[user]):
            for artist_id, name in model.taste.artists.get(liked, []):
                if model.outside.related.get(artist_id, set()) & model.names[position]:
                    return f"Fans of {name} play this"
    if closest is not None and parts["genre"][position] >= SAME_GENRE:
        return f"Because you liked {model.taste.songs[model.ids[closest[position]]]['title']}"
    if parts["mood"][position] >= SAME_MOOD:
        distances = [(apart(model.mood[other], model.mood[position]), other) for other in model.liked(user)]
        distance, nearest = min(distances, default=(math.inf, None))
        if nearest is not None and distance < math.inf:
            return f"Same mood as {model.taste.songs[model.ids[nearest]]['title']}"
    return "People with your taste play this"


def predict(taste, outside, blend):
    model = Model(taste, outside, preferences(taste.ratings, taste.plays))
    picks = {}
    for user in sorted(model.positives):
        if user in taste.demo:
            continue
        parts, closest, near = model.features(user)
        picks[user] = [(song, score, why(model, user, song, parts, closest, near)[:REASON_LENGTH])
                       for song, score in model.top(user, "blend", blend, TOP)]
    return picks


def predict_love(state):
    if state.catalog is None:
        return {"skipped": "set ML_CATALOG_DATABASE_URL to predict what people will love"}
    taste = read_taste(state.catalog, state.settings.music_root)
    outside = read_outside(state.engine, taste)
    report = evaluate(taste, outside)
    picks = predict(taste, outside, report["blend"]) if report["serve"] else {}
    created = now()
    rows = [{"user_id": user, "position": position, "content_id": song, "score": score, "reason": reason,
             "created_at": created}
            for user, chosen in picks.items() for position, (song, score, reason) in enumerate(chosen, start=1)]
    with state.engine.begin() as connection:
        connection.execute(delete(love_predictions))
        if rows:
            connection.execute(insert(love_predictions), rows)
    return {**report, "people": len(picks), "songs": len(taste.songs)}


def love_for(engine, user_id):
    with engine.connect() as connection:
        rows = connection.execute(select(love_predictions).where(love_predictions.c.user_id == user_id)
                                  .order_by(love_predictions.c.position)).mappings().all()
    return [{"contentId": row["content_id"], "score": row["score"], "reason": row["reason"]} for row in rows]
