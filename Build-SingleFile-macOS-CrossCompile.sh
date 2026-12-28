#!/bin/bash
# Cross-compile single-file self-contained builds from macOS.
# Produces:
#   ./bin/win-x64/       (Windows x64)
#   ./bin/linux-x64/     (Linux x64)
#   ./bin/osx-arm64/     (macOS Apple Silicon / native aarm64)

set -e

echo "Building win-x64..."
dotnet publish AniDownloaderTerminal.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o ./bin/win-x64/

echo "Building linux-x64..."
dotnet publish AniDownloaderTerminal.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -o ./bin/linux-x64/

echo "Building osx-arm64 (native)..."
dotnet publish AniDownloaderTerminal.csproj -c Release -r osx-arm64 --self-contained true -p:PublishSingleFile=true -o ./bin/osx-arm64/

echo "Done. Binaries are under ./bin/"
