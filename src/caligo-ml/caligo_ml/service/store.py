from pathlib import Path

from alembic import command
from alembic.config import Config
from sqlalchemy import (
    JSON,
    BigInteger,
    Boolean,
    Column,
    DateTime,
    Float,
    Integer,
    MetaData,
    String,
    Table,
    Text,
    UniqueConstraint,
    create_engine,
    func,
    text,
)
from sqlalchemy.dialects.postgresql import insert as postgres_insert
from sqlalchemy.dialects.sqlite import insert as sqlite_insert
from sqlalchemy.engine import make_url

metadata = MetaData()


def upsert(connection, table, values, keys):
    build = postgres_insert if connection.dialect.name == "postgresql" else sqlite_insert
    statement = build(table).values(values)
    changed = {column: statement.excluded[column] for column in values if column not in keys}
    connection.execute(statement.on_conflict_do_update(index_elements=keys, set_=changed))


artist_info = Table(
    "artist_info", metadata,
    Column("artist_id", Integer, primary_key=True, autoincrement=False),
    Column("name", String(255), nullable=False),
    Column("mbid", String(36)),
    Column("summary", Text),
    Column("source_name", String(64)),
    Column("source_url", String(512)),
    Column("checked_at", DateTime(timezone=True), nullable=False),
)

release_info = Table(
    "release_info", metadata,
    Column("release_key", String(32), primary_key=True),
    Column("title", String(255), nullable=False),
    Column("mbid", String(36)),
    Column("summary", Text),
    Column("source_name", String(64)),
    Column("source_url", String(512)),
    Column("checked_at", DateTime(timezone=True), nullable=False),
)

news_checks = Table(
    "news_check", metadata,
    Column("artist_id", Integer, primary_key=True, autoincrement=False),
    Column("checked_at", DateTime(timezone=True), nullable=False),
)

artist_news = Table(
    "artist_news", metadata,
    Column("id", Integer, primary_key=True, autoincrement=True),
    Column("artist_id", Integer, nullable=False, index=True),
    Column("title", String(300), nullable=False),
    Column("link", String(1000), nullable=False),
    Column("published_at", DateTime(timezone=True)),
    Column("source", String(200), nullable=False),
    Column("found_at", DateTime(timezone=True), nullable=False),
    UniqueConstraint("artist_id", "link", name="artist_news_artist_link"),
)

lyrics = Table(
    "lyrics", metadata,
    Column("content_id", Integer, primary_key=True, autoincrement=False),
    Column("path", String(600), nullable=False),
    Column("plain", Text),
    Column("synced", Text),
    Column("instrumental", Boolean, nullable=False),
    Column("found", Boolean, nullable=False),
    Column("checked_at", DateTime(timezone=True), nullable=False),
)

outside_artists = Table(
    "outside_artist", metadata,
    Column("artist_id", Integer, primary_key=True, autoincrement=False),
    Column("name", String(255), nullable=False),
    Column("deezer_id", BigInteger),
    Column("fans", Integer),
    Column("related", JSON, nullable=False),
    Column("tags", JSON, nullable=False),
    Column("checked_at", DateTime(timezone=True), nullable=False),
)

outside_tracks = Table(
    "outside_track", metadata,
    Column("content_id", Integer, primary_key=True, autoincrement=False),
    Column("deezer_id", BigInteger),
    Column("bpm", Float),
    Column("rank", Integer),
    Column("checked_at", DateTime(timezone=True), nullable=False),
)

music_suggestions = Table(
    "music_suggestion", metadata,
    Column("id", Integer, primary_key=True, autoincrement=True),
    Column("deezer_id", BigInteger, nullable=False),
    Column("match_key", String(520), nullable=False, index=True),
    Column("title", String(500), nullable=False),
    Column("artist", String(255), nullable=False),
    Column("cover", String(500)),
    Column("release_date", String(10)),
    Column("score", Float, nullable=False),
    Column("reason", String(200), nullable=False),
    Column("status", String(10), nullable=False, index=True),
    Column("suggested_at", DateTime(timezone=True), nullable=False),
    Column("decided_at", DateTime(timezone=True)),
    UniqueConstraint("deezer_id", name="music_suggestion_deezer_id"),
)

love_predictions = Table(
    "love_prediction", metadata,
    Column("user_id", Integer, primary_key=True, autoincrement=False),
    Column("position", Integer, primary_key=True, autoincrement=False),
    Column("content_id", Integer, nullable=False),
    Column("score", Float, nullable=False),
    Column("reason", String(200), nullable=False),
    Column("created_at", DateTime(timezone=True), nullable=False),
)

predictions = Table(
    "prediction_log", metadata,
    Column("id", Integer, primary_key=True, autoincrement=True),
    Column("created_at", DateTime(timezone=True), server_default=func.now(), nullable=False, index=True),
    Column("task", String(32), nullable=False, index=True),
    Column("model_version", Integer, nullable=False),
    Column("source", String(16), nullable=False),
    Column("subject", String(512)),
    Column("profile", JSON, nullable=False),
    Column("output", JSON, nullable=False),
    Column("latency_ms", Float, nullable=False),
)

songs = Table(
    "song_analysis", metadata,
    Column("path", String(512), primary_key=True),
    Column("title", String(255)),
    Column("artist", String(255)),
    Column("album", String(255)),
    Column("analyzed_at", DateTime(timezone=True), nullable=False),
    Column("file_size", Integer, nullable=False),
    Column("modified", Float, nullable=False),
    Column("problem", String(32)),
    Column("features", JSON),
    Column("genre", String(32)),
    Column("genres", JSON),
    Column("energy", Float),
    Column("valence", Float),
    Column("danceability", Float),
    Column("instrumental", Float),
    Column("sound_group", Integer),
    Column("genre_features", String(32)),
    Column("genre_cnn", String(32)),
    Column("spectrum", JSON),
    Column("embedding", JSON),
    Column("cnn_chances", JSON),
    Column("versions", JSON, nullable=False),
    Column("genre_label", String(32)),
    Column("labelled_at", DateTime(timezone=True)),
)

albums = Table(
    "album_palette", metadata,
    Column("folder", String(255), primary_key=True),
    Column("cover", String(512), nullable=False),
    Column("colors", JSON, nullable=False),
    Column("accent", String(7)),
    Column("updated_at", DateTime(timezone=True), nullable=False),
)

comments = Table(
    "comment_moderation", metadata,
    Column("comment_id", Integer, primary_key=True, autoincrement=False),
    Column("content_id", Integer, nullable=False),
    Column("text", Text, nullable=False),
    Column("scored_at", DateTime(timezone=True), nullable=False),
    Column("spam", Float),
    Column("toxicity", Float),
    Column("flagged", Boolean, nullable=False, index=True),
    Column("reasons", JSON, nullable=False),
    Column("versions", JSON, nullable=False),
    Column("label", String(16)),
    Column("labelled_at", DateTime(timezone=True)),
)

drift = Table(
    "drift_report", metadata,
    Column("id", Integer, primary_key=True, autoincrement=True),
    Column("created_at", DateTime(timezone=True), server_default=func.now(), nullable=False, index=True),
    Column("task", String(32), nullable=False),
    Column("kind", String(16), nullable=False),
    Column("name", String(128), nullable=False),
    Column("psi", Float, nullable=False),
    Column("status", String(8), nullable=False),
    Column("rows", Integer, nullable=False),
)

problems = Table(
    "input_problem", metadata,
    Column("id", Integer, primary_key=True, autoincrement=True),
    Column("created_at", DateTime(timezone=True), server_default=func.now(), nullable=False, index=True),
    Column("source", String(64), nullable=False),
    Column("problem", String(256), nullable=False),
)

job_runs = Table(
    "job_run", metadata,
    Column("id", Integer, primary_key=True, autoincrement=True),
    Column("job", String(32), nullable=False, index=True),
    Column("started_at", DateTime(timezone=True), nullable=False),
    Column("finished_at", DateTime(timezone=True)),
    Column("status", String(16), nullable=False),
    Column("detail", JSON),
)

MIGRATIONS = Path(__file__).with_name("migrations")


def create_database(url):
    address = make_url(url)
    if not address.drivername.startswith("postgresql"):
        return
    server = create_engine(address.set(database="postgres"), isolation_level="AUTOCOMMIT")
    with server.connect() as connection:
        found = connection.execute(text("SELECT 1 FROM pg_database WHERE datname = :name"),
                                   {"name": address.database}).first()
        if found is None:
            connection.execute(text(f'CREATE DATABASE "{address.database}"'))
    server.dispose()


def migrate(url):
    config = Config()
    config.set_main_option("script_location", str(MIGRATIONS))
    config.set_main_option("sqlalchemy.url", url.replace("%", "%%"))
    command.upgrade(config, "head")


def connect(url):
    create_database(url)
    migrate(url)
    return create_engine(url, pool_pre_ping=True)
