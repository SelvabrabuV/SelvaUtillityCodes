"""Paths, defaults and user-editable application settings.

Settings live in the `application_settings` table as one JSON document per group.
Secrets never go there; see secrets_store.py.
"""
from __future__ import annotations

import os
from functools import lru_cache
from pathlib import Path

import yaml
from pydantic import BaseModel, Field

TOOL_ROOT = Path(__file__).resolve().parents[3]
CONTENT_DIR = Path(os.environ.get("INTERVIEW_ASSISTANT_CONTENT_DIR", TOOL_ROOT / "content"))
FRONTEND_DIST = TOOL_ROOT / "src" / "frontend" / "dist"
HOST = "127.0.0.1"
PORT = int(os.environ.get("INTERVIEW_ASSISTANT_PORT", "4140"))
APP_VERSION = "0.1.0"


def data_dir() -> Path:
    base = os.environ.get("INTERVIEW_ASSISTANT_DATA_DIR")
    path = Path(base) if base else Path(os.environ.get("LOCALAPPDATA", Path.home())) / "InterviewAssistant"
    path.mkdir(parents=True, exist_ok=True)
    return path


def sub_dir(name: str) -> Path:
    path = data_dir() / name
    path.mkdir(parents=True, exist_ok=True)
    return path


def db_path() -> Path:
    return data_dir() / "interview-assistant.db"


class AISettings(BaseModel):
    # "rules" works offline with no key; the others need a key or a local server.
    provider: str = "openai"
    fast_model: str = ""      # empty = default for the provider in content/models.yaml
    deep_model: str = ""
    custom_base_url: str = "http://127.0.0.1:11434/v1"
    timeout_seconds: float = Field(30, ge=3, le=300)
    deep_timeout_seconds: float = Field(120, ge=10, le=600)
    max_attempts: int = Field(3, ge=1, le=6)
    session_token_limit: int = Field(1_500_000, ge=0)
    session_cost_limit_usd: float = Field(5.0, ge=0)


class AnalysisSettings(BaseModel):
    auto: bool = True
    debounce_seconds: float = Field(2.5, ge=0.2, le=30)
    max_wait_seconds: float = Field(40, ge=5, le=300)
    min_answer_chars: int = Field(60, ge=1, le=2000)
    summary_every_chars: int = Field(6000, ge=1000, le=50000)
    recent_context_chars: int = Field(6000, ge=1000, le=60000)
    evidence_tracking: bool = True


class PrivacySettings(BaseModel):
    local_only: bool = False
    # Nothing is sent to an external provider until this is switched on.
    external_ai_acknowledged: bool = False
    redact_pii: bool = True
    redact_terms: list[str] = []
    retention_days: int = Field(0, ge=0, le=3650)  # 0 = keep until deleted
    keep_raw_audio: bool = False  # Interview Assistant never records audio; kept explicit for clarity


class TranscriptionSettings(BaseModel):
    smeargle_db_path: str = r"D:\SmeargleData\smeargle.db"
    smeargle_url: str = "http://127.0.0.1:4130"
    poll_seconds: float = Field(1.0, ge=0.3, le=30)
    # Speaker names in the source that always mean the primary interviewer.
    interviewer_labels: list[str] = ["Me"]


class AppSettings(BaseModel):
    ai: AISettings = AISettings()
    analysis: AnalysisSettings = AnalysisSettings()
    privacy: PrivacySettings = PrivacySettings()
    transcription: TranscriptionSettings = TranscriptionSettings()


@lru_cache(maxsize=None)
def _yaml(name: str, _mtime: float):
    return yaml.safe_load((CONTENT_DIR / name).read_text(encoding="utf-8"))


def content_yaml(name: str):
    """Read a content file, reloading it when it is edited."""
    return _yaml(name, (CONTENT_DIR / name).stat().st_mtime)
