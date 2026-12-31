# Installation

Needs Windows 10 or 11, [Python](https://www.python.org/downloads/) 3.11 or newer, and [Node.js](https://nodejs.org/) 20.19 or newer. The first setup downloads packages from PyPI and npm.

1. Double-click `start.bat`, or run `powershell -ExecutionPolicy Bypass -File scripts\setup.ps1` and then `start.bat`.
2. After an update of the code, run `scripts\setup.ps1` again. It updates packages, the frontend and the database.
3. Optional settings (port, data folder): copy `config.example.env` to `.env`.

## AI

Settings, AI provider:

- **OpenAI, Claude or Gemini:** store the key, test the connection, and allow sending. The test sends no interview content.
- **Local model:** choose "Local or custom" and enter the address, for example `http://127.0.0.1:11434/v1` for Ollama, and the model name. Nothing leaves the computer.
- **Offline rules:** no key. Questions come from the banks.

## Remove

Run `stop.bat`. Remove the keys in Settings first if you stored any. Then delete this folder and `%LOCALAPPDATA%\InterviewAssistant`, which holds all interviews.
