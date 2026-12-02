import sqlalchemy as sa
from alembic import op

revision = "0004"
down_revision = "0003"
branch_labels = None
depends_on = None


def upgrade():
    op.create_table(
        "artist_info",
        sa.Column("artist_id", sa.Integer, primary_key=True, autoincrement=False),
        sa.Column("name", sa.String(255), nullable=False),
        sa.Column("mbid", sa.String(36)),
        sa.Column("summary", sa.Text),
        sa.Column("source_name", sa.String(64)),
        sa.Column("source_url", sa.String(512)),
        sa.Column("checked_at", sa.DateTime(timezone=True), nullable=False),
    )
    op.create_table(
        "release_info",
        sa.Column("release_key", sa.String(32), primary_key=True),
        sa.Column("title", sa.String(255), nullable=False),
        sa.Column("mbid", sa.String(36)),
        sa.Column("summary", sa.Text),
        sa.Column("source_name", sa.String(64)),
        sa.Column("source_url", sa.String(512)),
        sa.Column("checked_at", sa.DateTime(timezone=True), nullable=False),
    )
    op.create_table(
        "artist_news",
        sa.Column("id", sa.Integer, primary_key=True, autoincrement=True),
        sa.Column("artist_id", sa.Integer, nullable=False),
        sa.Column("title", sa.String(300), nullable=False),
        sa.Column("link", sa.String(1000), nullable=False),
        sa.Column("published_at", sa.DateTime(timezone=True)),
        sa.Column("source", sa.String(200), nullable=False),
        sa.Column("found_at", sa.DateTime(timezone=True), nullable=False),
        sa.UniqueConstraint("artist_id", "link", name="artist_news_artist_link"),
    )
    op.create_index("ix_artist_news_artist_id", "artist_news", ["artist_id"])
    op.create_table(
        "news_check",
        sa.Column("artist_id", sa.Integer, primary_key=True, autoincrement=False),
        sa.Column("checked_at", sa.DateTime(timezone=True), nullable=False),
    )


def downgrade():
    op.drop_table("news_check")
    op.drop_table("artist_news")
    op.drop_table("release_info")
    op.drop_table("artist_info")
