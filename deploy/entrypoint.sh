#!/bin/sh
set -eu
mkdir -p -m 0700 "$XDG_RUNTIME_DIR"
if [ ! -f "$WINEPREFIX/system.reg" ] || [ "$(cat "$WINEPREFIX/.rdlc-wine" 2>/dev/null)" != "$(wine --version)" ]; then
  echo "rdlc-studio: preparing the Wine prefix (first start takes a minute)"
  WINEDLLOVERRIDES="mscoree,mshtml=;winemenubuilder.exe=d" wineboot --init
  wine regedit /opt/fonts.reg
  wineserver -w
  wine --version > "$WINEPREFIX/.rdlc-wine"
fi
mkdir -p "$RDLC_WORK_DIR" "$XDG_CACHE_HOME"
exec dotnet /app/server/RdlcStudio.Server.dll --no-browser
