import sqlalchemy as sa
from alembic import op

revision = "0007"
down_revision = "0006"
branch_labels = None
depends_on = None


def upgrade():
    op.create_table(
        "music_suggestion",
        sa.Column("id", sa.Integer, primary_key=True, autoincrement=True),
        sa.Column("deezer_id", sa.BigInteger, nullable=False),
        sa.Column("match_key", sa.String(520), nullable=False),
        sa.Column("title", sa.String(500), nullable=False),
        sa.Column("artist", sa.String(255), nullable=False),
        sa.Column("cover", sa.String(500)),
        sa.Column("release_date", sa.String(10)),
        sa.Column("score", sa.Float, nullable=False),
        sa.Column("reason", sa.String(200), nullable=False),
        sa.Column("status", sa.String(10), nullable=False),
        sa.Column("suggested_at", sa.DateTime(timezone=True), nullable=False),
        sa.Column("decided_at", sa.DateTime(timezone=True)),
        sa.UniqueConstraint("deezer_id", name="music_suggestion_deezer_id"),
    )
    op.create_index("ix_music_suggestion_match_key", "music_suggestion", ["match_key"])
    op.create_index("ix_music_suggestion_status", "music_suggestion", ["status"])


def downgrade():
    op.drop_index("ix_music_suggestion_status", table_name="music_suggestion")
    op.drop_index("ix_music_suggestion_match_key", table_name="music_suggestion")
    op.drop_table("music_suggestion")
