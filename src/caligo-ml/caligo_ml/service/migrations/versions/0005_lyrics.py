import sqlalchemy as sa
from alembic import op

revision = "0005"
down_revision = "0004"
branch_labels = None
depends_on = None


def upgrade():
    op.create_table(
        "lyrics",
        sa.Column("content_id", sa.Integer, primary_key=True, autoincrement=False),
        sa.Column("path", sa.String(600), nullable=False),
        sa.Column("plain", sa.Text),
        sa.Column("synced", sa.Text),
        sa.Column("instrumental", sa.Boolean, nullable=False),
        sa.Column("found", sa.Boolean, nullable=False),
        sa.Column("checked_at", sa.DateTime(timezone=True), nullable=False),
    )


def downgrade():
    op.drop_table("lyrics")
