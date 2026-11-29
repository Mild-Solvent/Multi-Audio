#!/bin/bash
# Builds DualAudio.exe (win-x64, single file) in the official .NET SDK container; no local .NET needed.
set -e
cd "$(dirname "$0")"
sed -i '1s/^\xEF\xBB\xBF//; s/\r$//' publish.sh DualAudio.csproj
docker run --rm -v "$PWD":/src -w /src mcr.microsoft.com/dotnet/sdk:8.0 \
  sh -c 'dotnet publish -c Release -o out && chown -R '"$(id -u):$(id -g)"' bin obj out'
