"""Backup and restore of all local data. API keys are not included."""
from __future__ import annotations

import json
import shutil
import sqlite3
import tempfile
import zipfile
from datetime import datetime
from pathlib import Path

from ..config import APP_VERSION, data_dir, db_path, sub_dir

FOLDERS = ("attachments", "templates", "exports")


def create(target: Path | None = None) -> Path:
    stamp = datetime.now().strftime("%Y%m%d-%H%M%S-%f")[:-3]
    target = target or sub_dir("backups") / f"interview-assistant-{stamp}.zip"
    with tempfile.TemporaryDirectory() as tmp:
        copy = Path(tmp) / "interview-assistant.db"
        src, dst = sqlite3.connect(db_path()), sqlite3.connect(copy)
        try:
            src.backup(dst)  # consistent even while the app is running
        finally:
            src.close()
            dst.close()
        part = target.with_suffix(".part")
        with zipfile.ZipFile(part, "w", zipfile.ZIP_DEFLATED) as z:
            z.writestr("manifest.json", json.dumps({"app": "interview-assistant", "version": APP_VERSION, "created_at": stamp}))
            z.write(copy, "interview-assistant.db")
            for name in FOLDERS:
                root = data_dir() / name
                for f in root.rglob("*") if root.exists() else ():
                    if f.is_file():
                        z.write(f, f.relative_to(data_dir()).as_posix())
        part.replace(target)
    return target


def restore(source: Path) -> Path:
    """Replace the data with a backup. The app must be stopped. Returns a safety backup."""
    with tempfile.TemporaryDirectory(dir=data_dir()) as tmp:
        root = Path(tmp).resolve()
        with zipfile.ZipFile(source) as z:
            if "interview-assistant.db" not in z.namelist() or json.loads(z.read("manifest.json")).get("app") != "interview-assistant":
                raise ValueError("This is not an Interview Assistant backup.")
            for n in z.namelist():
                if not (root / n).resolve().is_relative_to(root):
                    raise ValueError("The backup contains an unsafe path.")
            z.extractall(root)
        con = sqlite3.connect(root / "interview-assistant.db")
        try:
            if con.execute("PRAGMA integrity_check").fetchone()[0] != "ok":
                raise ValueError("The database in this backup is damaged.")
        finally:
            con.close()
        safety = create(sub_dir("backups") / f"before-restore-{datetime.now():%Y%m%d-%H%M%S}.zip") if db_path().exists() else source
        for suffix in ("-wal", "-shm"):
            Path(str(db_path()) + suffix).unlink(missing_ok=True)
        shutil.move(root / "interview-assistant.db", db_path())
        for name in FOLDERS:
            shutil.rmtree(data_dir() / name, ignore_errors=True)
            if (root / name).exists():
                shutil.move(root / name, data_dir() / name)
    return safety
