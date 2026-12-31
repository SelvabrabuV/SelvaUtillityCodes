from __future__ import annotations

import base64

import pytest
from fastapi.testclient import TestClient

from peram.app import create_app
from peram.config import Settings
from peram.db import Database

SESSION = "session-0001"
JPEG = base64.b64encode(b"\xff\xd8\xff\xdb\x00\x04\x00\x00\xff\xda\x00\x02\x00\xff\xd9").decode()
JPEG_WITH_EXIF = base64.b64encode(b"\xff\xd8\xff\xe1\x00\x08Exif\x00\x00\xff\xda\x00\x02").decode()


@pytest.fixture
def make(tmp_path):
    """Starts the real app on a temporary database, with one paired phone."""
    opened = []

    def start(search=None, vision=None, **settings) -> TestClient:
        db = Database(tmp_path / "peram.db")
        token = db.add_device("test phone")
        db.close()
        client = TestClient(create_app(Settings(data_dir=tmp_path, **settings), search=search, vision=vision), headers={"Authorization": f"Bearer {token}"})
        client.__enter__()
        opened.append(client)
        return client

    yield start
    for client in opened:
        client.__exit__(None, None, None)


def search_body(**extra) -> dict:
    return {"schema_version": 1, "session_id": SESSION, "revision": 3, "queries": ["acme mixer"], **extra}


def photo_body(data: str = JPEG, **extra) -> dict:
    return {"schema_version": 1, "session_id": SESSION, "revision": 1, "consent": True, "images": [{"media_type": "image/jpeg", "data": data}], **extra}
