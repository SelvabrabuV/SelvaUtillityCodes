from __future__ import annotations

import os
from dataclasses import dataclass, field
from pathlib import Path

BACKEND = Path(__file__).resolve().parent.parent


@dataclass(frozen=True)
class Settings:
    data_dir: Path = BACKEND / "data"
    port: int = 8750
    search_provider: str = "none"
    serpapi_key: str = field(default="", repr=False)
    vision_provider: str = "none"
    anthropic_key: str = field(default="", repr=False)
    vision_model: str = "claude-opus-5-6"
    search_per_session: int = 6
    search_per_month: int = 200
    vision_per_session: int = 4
    vision_per_day: int = 30
    requests_per_minute: int = 30
    timeout_seconds: float = 12.0
    cache_hours: int = 12


def read_env_file(path: Path) -> dict[str, str]:
    values: dict[str, str] = {}
    if path.exists():
        for line in path.read_text(encoding="utf-8").splitlines():
            line = line.strip()
            if line and not line.startswith("#") and "=" in line:
                key, _, value = line.partition("=")
                values[key.strip()] = value.strip().strip('"')
    return values


def load(env_file: Path = BACKEND / ".env") -> Settings:
    """Real environment variables win over the .env file."""
    env = {**read_env_file(env_file), **os.environ}

    def number(key: str, default: int) -> int:
        value = int(env.get(key) or default)
        if value < 0:
            raise ValueError(f"{key} must not be negative")
        return value

    return Settings(
        data_dir=Path(env.get("PERAM_DATA_DIR") or BACKEND / "data"),
        port=number("PERAM_PORT", 8750),
        search_provider=env.get("PERAM_SEARCH_PROVIDER") or "none",
        serpapi_key=env.get("SERPAPI_API_KEY", ""),
        vision_provider=env.get("PERAM_VISION_PROVIDER") or "none",
        anthropic_key=env.get("ANTHROPIC_API_KEY", ""),
        vision_model=env.get("PERAM_VISION_MODEL") or "claude-opus-5-6",
        search_per_session=number("PERAM_SEARCH_PER_SESSION", 6),
        search_per_month=number("PERAM_SEARCH_PER_MONTH", 200),
        vision_per_session=number("PERAM_VISION_PER_SESSION", 4),
        vision_per_day=number("PERAM_VISION_PER_DAY", 30),
        requests_per_minute=number("PERAM_REQUESTS_PER_MINUTE", 30),
        timeout_seconds=float(env.get("PERAM_PROVIDER_TIMEOUT_SECONDS") or 12),
        cache_hours=number("PERAM_CACHE_HOURS", 12),
    )
