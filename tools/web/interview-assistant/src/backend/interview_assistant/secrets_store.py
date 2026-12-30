"""API keys. Stored in Windows Credential Manager through `keyring`; environment
variables are the fallback. Keys are never returned by the API or logged."""
from __future__ import annotations

import os

import keyring
from keyring.errors import KeyringError, PasswordDeleteError

SERVICE = "Interview Assistant"
ENV_VARS = {
    "openai": "OPENAI_API_KEY",
    "anthropic": "ANTHROPIC_API_KEY",
    "gemini": "GEMINI_API_KEY",
    "custom": "INTERVIEW_ASSISTANT_CUSTOM_API_KEY",
}


def get_key(provider: str) -> str | None:
    try:
        value = keyring.get_password(SERVICE, provider)
    except KeyringError:
        value = None
    return value or os.environ.get(ENV_VARS.get(provider, "")) or None


def key_source(provider: str) -> str | None:
    try:
        if keyring.get_password(SERVICE, provider):
            return "credential manager"
    except KeyringError:
        pass
    return "environment" if os.environ.get(ENV_VARS.get(provider, "")) else None


def set_key(provider: str, value: str) -> None:
    if provider not in ENV_VARS:
        raise ValueError(f"Unknown provider {provider}")
    keyring.set_password(SERVICE, provider, value.strip())


def delete_key(provider: str) -> None:
    try:
        keyring.delete_password(SERVICE, provider)
    except PasswordDeleteError:
        pass
