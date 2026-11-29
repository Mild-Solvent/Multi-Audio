<p align="center">
  <img src="docs/banner.svg" alt="Dual Audio: one game, two headphones" width="100%">
</p>

<p align="center">
  <a href="https://devbox.tail20cc8f.ts.net/apps/#app=dual-audio"><img alt="Download for Windows" src="https://img.shields.io/badge/Download-Windows%20x64-3ddc84?style=for-the-badge&logo=windows&logoColor=white"></a>
  <img alt="Version" src="https://img.shields.io/badge/version-1.1.3-2b8aff?style=for-the-badge">
  <img alt="No admin" src="https://img.shields.io/badge/admin-not%20needed-8c93a3?style=for-the-badge">
  <img alt=".NET 8" src="https://img.shields.io/badge/.NET-8-512bd4?style=for-the-badge&logo=dotnet&logoColor=white">
</p>

<h3 align="center">Play your game on Bluetooth <b>and</b> wired headphones at the same time.</h3>
<p align="center">Windows only lets one output play at a time. Dual Audio copies the sound live to a second one,<br>so two people can listen to the same game, film or call, each on their own headphones.</p>

<br>

## âœ¨ Features

<table>
  <tr>
    <td width="33%" valign="top">
      <h3>ðŸŽ§ Two at once</h3>
      Whatever plays on your Windows default output also plays on the device you pick. Bluetooth, wired, USB, speakers: any mix.
    </td>
    <td width="33%" valign="top">
      <h3>ðŸŸ¢ One big button</h3>
      A power button that glows when it's on. Or right-click the tray icon and pick <b>Turn on / off</b> mid-game.
    </td>
    <td width="33%" valign="top">
      <h3>ðŸ“Š Live meters</h3>
      LED level meters for both outputs, so you can <i>see</i> both are playing before anyone puts headphones on.
    </td>
  </tr>
  <tr>
    <td valign="top">
      <h3>ðŸŽšï¸ Knobs</h3>
      Volume for each device, a separate copy level, and a buffer slider to trade delay against smoothness.
    </td>
    <td valign="top">
      <h3>ðŸ›Ÿ Crackle-proof</h3>
      Keeps a 100 ms cushion and runs at high priority, so a heavy game can't starve the copy.
    </td>
    <td valign="top">
      <h3>ðŸ” Self-healing</h3>
      Follows you when you change the default device and picks the headphones back up after a Bluetooth reconnect.
    </td>
  </tr>
</table>

<br>

## ðŸ–¥ï¸ The app

<p align="center">
  <img src="docs/screenshot.png" alt="Dual Audio window: power button, live meters, volumes, buffer and start options" width="460">
</p>

<p align="center"><sub>Close the window and it keeps running in the tray. Click the tray icon to bring it back.</sub></p>

<br>

## âš™ï¸ How it works

<p align="center">
  <img src="docs/how-it-works.svg" alt="Game â†’ Windows default output â†’ Dual Audio â†’ second output" width="100%">
</p>

Dual Audio listens to the default output with **WASAPI loopback** (the same thing screen recorders use), converts it to the second device's format and plays it there. Nothing gets installed into Windows: no driver, no virtual audio cable, no Stereo Mix, no admin prompt.

<br>

## ðŸš€ Get started

| | |
|:-:|:--|
| **1** | [Download `DualAudio-1.1.3-windows-x64.exe`](https://devbox.tail20cc8f.ts.net/apps/#app=dual-audio). It's one file, nothing to install. |
| **2** | Run it. If Windows says *"Windows protected your PC"*, click **More info â†’ Run anyway** (the app isn't code-signed). |
| **3** | Set your main headphones as the Windows default output, then pick the second pair under **COPY**. |
| **4** | Press the big button. Both meters move, and you're done. ðŸŽ® |

<br>

## ðŸŽ›ï¸ Settings

| Setting | What it does | Default |
|---|---|:-:|
| **Volume** (main / copy) | Windows volume of each device, kept in step with your keyboard keys and the mixer | yours |
| **Copy level** | Extra level for the copy only, to balance the two headphones | 100 % |
| **Buffer** | Lower means less delay but may crackle while a game runs. Raise it if you hear crackle | 100 ms |
| **Turn on by itself** | Switches on as soon as the app opens | âœ… |
| **Start with Windows** | Opens with Windows | â¬œ |
| **Start hidden in the tray** | Opens without the window | â¬œ |

Settings live in `%APPDATA%\DualAudio\settings.json`, with a log next to it in `log.txt`.

<br>

## â“ FAQ

<details>
<summary><b>The two headphones aren't perfectly in sync</b></summary>
<br>
Bluetooth itself always lags about 100â€“200 ms behind wired, and the copy adds its buffer. For games and films the difference is small; lower the buffer if it bothers you.
</details>

<details>
<summary><b>The copy crackles or cuts out</b></summary>
<br>
Raise the <b>Buffer</b> slider. 100 ms is smooth on a gaming laptop; 20 ms crackled constantly in testing.
</details>

<details>
<summary><b>The status says WAITING</b></summary>
<br>
The second device is off or disconnected. Turn the headphones on and Dual Audio picks them up within a few seconds.
</details>

<details>
<summary><b>The game sound goes to the wrong place</b></summary>
<br>
Games play on the Windows <b>default</b> output, shown as MAIN. Click <b>Changeâ€¦</b> next to it to open Windows sound settings.
</details>

<br>

## ðŸ› ï¸ Build

No .NET install needed, just Docker:

```bash
bash build.sh      # builds out/DualAudio.exe in the mcr.microsoft.com/dotnet/sdk:8.0 container
bash publish.sh    # copies it to the devbox app store (~/downloadables/dual-audio)
```

Bump the version in `DualAudio.csproj` and `publish.sh` together. Built with C#, WinForms and [NAudio](https://github.com/naudio/NAudio).

<br>

<p align="center"><sub>Made for playing <i>Reanimal</i> on two pairs of headphones ðŸŽ§ðŸŽ§</sub></p>
