import sqlalchemy as sa
from alembic import op

revision = "0006"
down_revision = "0005"
branch_labels = None
depends_on = None


def upgrade():
    op.create_table(
        "outside_artist",
        sa.Column("artist_id", sa.Integer, primary_key=True, autoincrement=False),
        sa.Column("name", sa.String(255), nullable=False),
        sa.Column("deezer_id", sa.BigInteger),
        sa.Column("fans", sa.Integer),
        sa.Column("related", sa.JSON, nullable=False),
        sa.Column("tags", sa.JSON, nullable=False),
        sa.Column("checked_at", sa.DateTime(timezone=True), nullable=False),
    )
    op.create_table(
        "outside_track",
        sa.Column("content_id", sa.Integer, primary_key=True, autoincrement=False),
        sa.Column("deezer_id", sa.BigInteger),
        sa.Column("bpm", sa.Float),
        sa.Column("rank", sa.Integer),
        sa.Column("checked_at", sa.DateTime(timezone=True), nullable=False),
    )
    op.create_table(
        "love_prediction",
        sa.Column("user_id", sa.Integer, primary_key=True, autoincrement=False),
        sa.Column("position", sa.Integer, primary_key=True, autoincrement=False),
        sa.Column("content_id", sa.Integer, nullable=False),
        sa.Column("score", sa.Float, nullable=False),
        sa.Column("reason", sa.String(200), nullable=False),
        sa.Column("created_at", sa.DateTime(timezone=True), nullable=False),
    )


def downgrade():
    op.drop_table("love_prediction")
    op.drop_table("outside_track")
    op.drop_table("outside_artist")
