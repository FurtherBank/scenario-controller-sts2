#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
: "${STS2_DATA_DIR:?Set STS2_DATA_DIR to the local STS2 data directory}"
"${DOTNET_BIN:-dotnet}" build ScenarioController.csproj -c Release --nologo -p:RestoreLockedMode=false -p:Sts2DataDir="$STS2_DATA_DIR"
mkdir -p dist/ScenarioController
cp .godot/mono/temp/bin/Release/ScenarioController.dll ScenarioController.json dist/ScenarioController/
printf 'Built %s\n' "$PWD/dist/ScenarioController"
