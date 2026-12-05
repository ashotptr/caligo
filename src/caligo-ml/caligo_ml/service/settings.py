import os
from dataclasses import dataclass
from pathlib import Path


def optional_path(name):
    value = os.getenv(name)
    return Path(value) if value else None


@dataclass(frozen=True)
class Settings:
    root: Path
    database_url: str
    music_root: Path | None
    catalog_url: str | None
    schedule: bool
    encoder: Path = Path("/app/encoder")
    site_url: str | None = None
    api_url: str | None = None
    news_feeds: tuple[str, ...] = ()
    avatars: Path | None = None

    @classmethod
    def from_env(cls):
        return cls(
            root=Path(os.getenv("ML_ROOT", "data")),
            database_url=os.getenv("ML_DATABASE_URL", "sqlite:///caligoml.db"),
            music_root=optional_path("ML_MUSIC_ROOT"),
            catalog_url=os.getenv("ML_CATALOG_DATABASE_URL") or None,
            schedule=os.getenv("ML_SCHEDULE", "on") == "on",
            encoder=Path(os.getenv("ML_ENCODER_DIR", "/app/encoder")),
            site_url=(os.getenv("ML_SITE_URL") or "").rstrip("/") or None,
            api_url=(os.getenv("ML_API_URL") or "").rstrip("/") or None,
            news_feeds=tuple(url.strip() for url in os.getenv("ML_NEWS_FEEDS", "").split(",") if url.strip()),
            avatars=optional_path("ML_AVATARS"),
        )
