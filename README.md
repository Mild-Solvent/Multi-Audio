# Dual Audio

Small Windows app: plays whatever comes out of the Windows default output
(e.g. Bluetooth headphones) on a second output too (e.g. wired headphones), at the same time.
No admin, no drivers. Uses WASAPI loopback (NAudio).

- The window shows ON/OFF (big button), live meters for both outputs, both volumes,
  the copy level, the buffer, and start options.
- Closing the window keeps it running in the tray. Tray icon: left-click on/off,
  double-click opens the window, right-click to quit.
- Settings live in `%APPDATA%\DualAudio\settings.json`, a log in `log.txt` next to it.
- Buffer: lower = the copy is less behind, but it may crackle while a game runs.
  100 ms is smooth on Father's PC; 20 ms crackled constantly.
- Bluetooth always lags a bit (~100-200 ms) behind wired; that's the BT codec.

## Build (devbox, no .NET install needed)

    bash build.sh      # builds out/DualAudio.exe in the mcr.microsoft.com/dotnet/sdk:8.0 container
    bash publish.sh    # copies it to the devbox app store (~/downloadables/dual-audio)

Bump the version in `DualAudio.csproj` and `publish.sh` together.
