#!/bin/sh
export DOTNET_EnableWriteXorExecute=0
exec wine /app/engine/rdlc-studio.exe "$@"
