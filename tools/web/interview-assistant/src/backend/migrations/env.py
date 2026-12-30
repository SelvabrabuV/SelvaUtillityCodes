from alembic import context

from interview_assistant.config import db_path
from interview_assistant.db import make_engine
from interview_assistant.models import Base

target_metadata = Base.metadata


def run(connection):
    context.configure(connection=connection, target_metadata=target_metadata, render_as_batch=True)
    with context.begin_transaction():
        context.run_migrations()


conn = context.config.attributes.get("connection")
if conn is not None:
    run(conn)
else:
    with make_engine(db_path()).begin() as c:
        run(c)
