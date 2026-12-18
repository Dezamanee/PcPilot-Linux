#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"

if ! command -v dotnet >/dev/null 2>&1; then
  echo "Не найден dotnet. Установите .NET 8 runtime или SDK: https://dotnet.microsoft.com/download/dotnet/8.0"
  exit 1
fi

if [ ! -x dist/linux/PcPilot.Server ]; then
  echo "Сборка под linux-x64..."
  bash build.sh
fi

DEST="$HOME/.local/share/pcpilot"
UNIT_DIR="$HOME/.config/systemd/user"
mkdir -p "$DEST" "$UNIT_DIR"
cp -r dist/linux/. "$DEST/"

cat > "$UNIT_DIR/pcpilot.service" <<EOF
[Unit]
Description=PcPilot Server (Linux, NVIDIA)
After=graphical-session.target network-online.target

[Service]
Type=simple
ExecStart=$DEST/PcPilot.Server
Restart=on-failure
RestartSec=3
Environment=DISPLAY=:0

[Install]
WantedBy=default.target
EOF

systemctl --user daemon-reload
systemctl --user enable pcpilot.service

echo
echo "Установлено в $DEST"
echo "Запуск:  systemctl --user start pcpilot"
echo "Лог:     journalctl --user -u pcpilot -f"
echo "Токен:   ~/.config/PcPilot/token.txt"
echo
echo "Если мышь/обои не работают из сервиса, проверьте переменную DISPLAY в"
echo "$UNIT_DIR/pcpilot.service (для Wayland может понадобиться WAYLAND_DISPLAY=wayland-0)."
echo "Откройте порты при необходимости: 8081/tcp (HTTP) и 8082/udp (поиск ПК)."
