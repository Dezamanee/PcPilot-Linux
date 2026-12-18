#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"

if ! command -v dotnet >/dev/null 2>&1; then
  echo "Не найден dotnet. Установите .NET 8 SDK: https://dotnet.microsoft.com/download/dotnet/8.0"
  exit 1
fi

dotnet publish server/PcPilot.Server.csproj -c Release -r linux-x64 --self-contained false -o dist/linux
echo "Готово: dist/linux/PcPilot.Server"
