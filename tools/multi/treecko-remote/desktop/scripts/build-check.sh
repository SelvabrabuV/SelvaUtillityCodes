#!/usr/bin/env bash
# Developer helper: build one project (or the solution) quietly and print only errors and warnings.
# Usage: scripts/build-check.sh [project-or-solution]
set -u
cd "$(dirname "$0")/.."
export PATH="$(cygpath -u "$LOCALAPPDATA")/Microsoft/dotnet:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
target="${1:-TreeckoRemote.slnx}"
dotnet build "$target" -v q -nologo 2>&1 | grep -E "error|warning CS|Build succeeded" | sort -u | head -60
