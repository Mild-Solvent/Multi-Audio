# Dual Audio

Tiny Windows tray app: plays whatever comes out of the Windows default output
(wired headphones) on a second output too (Bluetooth headphones), at the same time.
No admin, no drivers. Uses WASAPI loopback (NAudio).

- Left-click the tray icon: on / off.
- Right-click: pick the second device, "Start with Windows", quit.
- The chosen device is remembered in `%APPDATA%\DualAudio\target.txt`.
- Bluetooth always lags a bit (~100-200 ms) behind wired; that's the BT codec, not the app.

Build (devbox, no .NET install needed):

    docker run --rm -v $PWD:/src -w /src mcr.microsoft.com/dotnet/sdk:8.0 dotnet publish -c Release -o out
