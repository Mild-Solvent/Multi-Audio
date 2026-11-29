#!/bin/bash
# Copies the built exe into the devbox app store (~/downloadables/dual-audio).
set -e
cd "$(dirname "$0")"
V=1.0.2
rm -f ~/downloadables/dual-audio/DualAudio-*-windows-x64.exe
F=DualAudio-$V-windows-x64.exe
D=~/downloadables/dual-audio
mkdir -p "$D"
cp out/DualAudio.exe "$D/$F"
cp icon.png "$D/"
H=$(sha256sum "$D/$F" | cut -d' ' -f1)
cat > "$D/meta.json" <<EOF
{
  "title": "Dual Audio",
  "tagline": "Game sound on wired AND Bluetooth headphones at the same time",
  "icon": "icon.png",
  "repo": "/home/remotemaster/github/devbox-orchestra/dual-audio",
  "version": "$V",
  "description": "Tray app for Windows. Plays whatever comes out of your default output (wired headphones) on a second output too (Bluetooth headphones). No admin, no drivers. Left-click the tray icon to turn it on or off, right-click to pick the second device or to start with Windows. If Windows says 'Windows protected your PC', click More info, then Run anyway. Bluetooth lags a little behind wired; that is Bluetooth itself.",
  "package": "sk.father.dualaudio",
  "whatsNew": "Smooth sound while a game runs: bigger buffer and high priority",
  "sha256": { "$F": "$H" }
}
EOF
echo "$H  $F"
