from __future__ import annotations

from ..config import AppSettings
from ..db import tx
from ..models import ApplicationSetting

_cache: AppSettings | None = None


def get() -> AppSettings:
    global _cache
    if _cache is None:
        with tx() as s:
            data = {r.key: r.value for r in s.query(ApplicationSetting).all() if r.key in AppSettings.model_fields}
        _cache = AppSettings.model_validate(data)
    return _cache


def save(value: AppSettings) -> AppSettings:
    global _cache
    with tx() as s:
        for key, group in value.model_dump().items():
            s.merge(ApplicationSetting(key=key, value=group))
    _cache = value
    return value


def reset_cache() -> None:
    global _cache
    _cache = None
