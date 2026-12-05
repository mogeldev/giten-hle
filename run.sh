#!/bin/sh
# Runs Giten Megami Tensei through the built-in PC-98 translation layer (pc98/) on Linux. Builds it on first run
# (needs the .NET 10 SDK). MIDI music uses the bundled SC-55 SoundFont (pc98/soundfonts); a .sf2 put into this
# folder replaces it.
cd "$(dirname "$0")" || exit 1
EXE=pc98/bin/Release/net10.0/linux-x64/publish/pc98
if [ ! -x "$EXE" ]; then
  dotnet publish pc98 -c Release -r linux-x64 --self-contained || exit 1
fi
exec "$EXE" "$PWD"
