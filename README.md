# PcPilot Server для Linux (NVIDIA)

ПК-сервер для телефонного пульта **PcPilot** — та же идея, что и в [основном репозитории PcPilot](https://github.com/Dezamanee/PcPilot), но для Linux и с поддержкой **NVIDIA** вместо AMD.

Android-приложение то же самое: возьмите APK из основного репозитория PcPilot. Сервер отдаёт тот же HTTP API, поэтому приложение подключается к Linux-ПК так же, как к Windows-ПК (вкладка «Настройки» → IP-адрес Linux-ПК, порт 8081, токен для мобильной сети).

## Возможности

- **Звук и микрофон** — громкость и mute через `pactl` (PipeWire / PulseAudio).
- **NVIDIA GPU** (вкладка «AMD» в приложении) — температура, загрузка, частоты ГП и памяти, процент вентилятора через `nvidia-smi`; лимит мощности (`nvidia-smi -pl`), скорость вентилятора и авторежим через `nvidia-settings`; запуск `nvidia-settings`.
- **Система** — ЦП, ОЗУ, диск `/`, сеть и топ-70 процессов с возможностью завершить процесс (`/proc`).
- **Питание** — выключение, перезагрузка, сон, гибернация, блокировка и выход через `systemctl` / `loginctl`.
- **Обои** — список файлов `~/Pictures/Wallpapers`, установка статичных обоев (GNOME `gsettings`, `feh`, `xwallpaper`, `swaybg`), загрузка с телефона и удаление.
- **Мышь / тачпад** — через `xdotool` (X11; в Wayland работает через XWayland для X-приложений).
- **Экран телефона** — приём кадров и страница `/screen` (для OBS Browser Source или браузера) и MJPEG `/api/screen/stream`.
- **Экран ПК** — снимок экрана через `grim` (Wayland), ImageMagick `import` или `scrot`.
- **Автопоиск ПК** — UDP-порт 8082 (`PCPILOT_DISCOVER`) и HTTP-порт 8081.

Чего в Linux-версии нет (в отличие от Windows): управления OBS Virtual Camera, живых видео-обоев и отдельного окна просмотра экрана телефона (используйте страницу `/screen` в браузере или OBS).

## Требования

- .NET 8 Runtime (или SDK для сборки).
- Драйвер NVIDIA с `nvidia-smi` (в пути).
- `pactl` (пакет `pulseaudio-utils` или `pipewire-pulse`).
- `xdotool` — управление мышью (X11).
- `gsettings` (GNOME) или `feh` / `xwallpaper` / `swaybg` — установка обоев.
- `grim` (Wayland) или ImageMagick `import` / `scrot` — снимки экрана ПК.
- `nvidia-settings` — управление вентилятором NVIDIA (по желанию).
- `systemd` — питание и сервис.

Установка на Debian/Ubuntu:

```bash
sudo apt install dotnet-runtime-8.0 pactl xdotool feh imagemagick grim nvidia-settings
```

## Сборка

```bash
bash build.sh
```

Результат — `dist/linux/PcPilot.Server`. Требуется .NET 8 SDK.

## Установка как пользовательский сервис

```bash
bash install.sh
systemctl --user start pcpilot
journalctl --user -u pcpilot -f
```

Скрипт копирует сервер в `~/.local/share/pcpilot`, создаёт `~/.config/systemd/user/pcpilot.service` и включает автозапуск.

- Токен для доступа из мобильной сети: `~/.config/PcPilot/token.txt` (можно вписать вручную ≥ 8 символов или удалить — сервер создаст новый).
- Порты: **8081/tcp** (HTTP) и **8082/udp** (поиск ПК). При включённом брандмауэре откройте их:

```bash
sudo ufw allow 8081/tcp
sudo ufw allow 8082/udp
```

- Для сервиса, работающего с мышью и обоями, должен быть доступен дисплей: при необходимости поправьте `Environment=DISPLAY=:0` (и `WAYLAND_DISPLAY`) в `~/.config/systemd/user/pcpilot.service`.
- Для смены лимита мощности NVIDIA через `nvidia-smi -pl` недостаточно прав обычного пользователя — запустите сервис от root или настройте sudoers/udev.

## Запуск вручную

```bash
./dist/linux/PcPilot.Server
# или с другими портами:
./dist/linux/PcPilot.Server --port 8081 --udp 8082
```

## API

Основные эндпоинты (те же, что в Windows-версии):

| Путь | Назначение |
| --- | --- |
| `GET /api/info` | сведения о сервере, адреса, телефон online |
| `GET /api/state` | агрегированное состояние (звук, GPU, телефон) |
| `GET /api/audio`, `/api/volume?value=`, `/api/mute?value=`, `/api/mic?value=`, `/api/micmute?value=` | звук и микрофон |
| `GET /api/amd`, `/api/amd/settings`, `/api/amd/set?key=&value=`, `/api/amd/launch` | NVIDIA GPU (имя эндпоинта сохранено для совместимости с приложением) |
| `GET /api/system`, `/api/process/kill?pid=` | система и процессы |
| `GET /api/power?action=shutdown\|restart\|sleep\|hibernate\|lock\|logoff` | питание |
| `GET /api/mouse/move?dx=&dy=`, `/api/mouse/click?button=`, `/api/mouse/button?button=&down=`, `/api/mouse/scroll?delta=`, `/api/mouse/moveabs?nx=&ny=` | мышь |
| `GET /api/wallpaper/list\|status\|thumb?name=\|set?name=&fit=\|upload?name=\|delete?name=` | обои |
| `POST /api/screen/frame`, `GET /api/screen/frame?after=`, `GET /screen`, `GET /api/screen/stream` | экран телефона |
| `GET /api/pcscreen/frame?w=&q=` | экран ПК |
| `GET /api/vcam/status\|start\|stop` | заглушка (виртуальная камера в Linux не управляется) |

Для запросов не из локальной сети нужен параметр `token` (или `key`).
