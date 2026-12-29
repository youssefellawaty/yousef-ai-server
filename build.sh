#!/bin/bash
export DOTNET_ROOT=/tmp/dotnet
export PATH=$DOTNET_ROOT:$PATH
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
mkdir -p /tmp/server
cp -ru /workspace/yoos/server/. /tmp/server/ 2>/dev/null
cd /tmp/server
exec dotnet "$@"
