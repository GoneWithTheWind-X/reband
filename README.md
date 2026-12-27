<p align="center"><img src="assets/frames/reband-256.png" width="96" alt="Reband icon"></p>

# Reband

On Windows 11, the ASUS Vivobook S M5606KA with the MediaTek Wi-Fi 6E MT7922 (MT7922A12L) (RZ616) 160MHz Wireless LAN Card has a handshake issue when connecting to 5 GHz access points. After it fails, Windows falls back to the 2.4 GHz band.

After trying every driver I could find for this laptop and card (3.4.2.1304, 3.6.0.1441 and 3.7.0.1476), I decided to develop a small app that detects exactly this failure and repairs it. Reband reconnects the laptop until it is back on 5 GHz and shows what it is doing in the system tray: amber while it reconnects, green on 5 GHz, grey on 2.4 GHz or without a connection.

Reband does not fix the driver; only MediaTek can do that. It turns a silent drop to 2.4 GHz into a few seconds of automatic reconnecting. The same check covers 6 GHz networks, which I could not test.

If your laptop has this Wi-Fi card and your network uses one name for 2.4 GHz and 5 GHz, you may know the symptom: the connection is fast one day and slow the next, and turning Wi-Fi off and on brings the speed back, sometimes only after a few tries.

![The tray icon in its states](assets/frames/states.png)

## Why this exists

On the MT7922, about half of all connects to a 5 GHz access point fail in the same way: the card joins the access point, the WPA key exchange starts, and then the driver stops hearing the access point. One second later the access point gives up, and Windows connects to the same network on 2.4 GHz instead. Nothing tells you. You just get a fraction of the speed until the next reconnect happens to succeed.

This is a bug in MediaTek's driver, not in your router. The same failure was found and fixed in the Linux driver for this chip in October 2026. The Windows driver still had it in versions 3.4.2.1304, 3.6.0.1441 and 3.7.0.1476. No router or adapter setting we tried changes it.

The full story, with the evidence and a way to check your own machine, is in **[docs/the-bug.md](docs/the-bug.md)**.

## What Reband does

- It watches for every Wi-Fi link that comes up: new connects, and also the reconnect after sleep, hibernate or a fast-startup boot. After each one it reads the driver's own entries in the Windows event log.
- It acts only when those entries show this exact sequence: join on 5 GHz (or 6 GHz), handshake dropped, connected on 2.4 GHz of the same network.
- It then waits two seconds, disconnects, waits three seconds and connects again; up to four times, until the connection is on 5 GHz.
- The tray icon blinks amber when a drop is detected, lights its arcs one after another while reconnecting, and turns green ("5 GHz") when you are back on 5 GHz. Grey means connected on 2.4 GHz or not connected.
- In every other situation it does nothing: networks that only have 2.4 GHz, connects where Windows itself chose 2.4 GHz, adapters from other vendors.

In a test of 12 reconnects on the test laptop, one landed on 5 GHz at the first try. Reband repaired the other 11: eight with a single reconnect (about 7.5 seconds) and three after two or three reconnects (15 to 23 seconds). All 12 ended on 5 GHz.

## Install

1. Download `Reband.exe` from the [latest release](../../releases/latest).
2. Run it and choose **Install**.

<img src="assets/setup.png" width="430" alt="The Reband setup window">

It installs for your user only, without administrator rights, into `%LOCALAPPDATA%\Programs\Reband`, adds a Start menu entry and (if you leave the box ticked) starts with Windows. It starts through a sign-in task, so it is running a second or two after you sign in; when it starts it also repairs a fallback that happened before it was running. The file is about 300 KB and needs nothing else: it uses the .NET Framework that is part of Windows 10 and 11.

Windows may show a SmartScreen warning ("Windows protected your PC") because the file is not code-signed. Choose *More info* and *Run anyway*, or build it yourself (below) if you prefer not to trust a download.

You can also choose **Run without installing** to try it first.

### Uninstall

*Settings > Apps > Installed apps > Reband > Uninstall*, or run `Reband.exe /uninstall`. This removes the program, its settings and its log.

## The menu

Click the icon:

| Item | What it does |
|---|---|
| Status lines | Network, band and current link speed, the result of the last repair, and how many drops were repaired so far |
| Retry 5 GHz now | One reconnect session on request, whatever the log says |
| Repair dropped connections automatically | The main switch. Off: Reband only watches and shows the band |
| Notifications | Off, only when a repair fails (default), or every repair |
| Always show this icon in the taskbar | Keeps the icon out of the Windows 11 overflow flyout |
| Start with Windows | Autostart for your user (a sign-in task; the Run key where a task cannot be created) |
| Open log | `%LOCALAPPDATA%\Reband\reband.log`, one line per action |

## Limits and safeguards

- **It is a workaround.** The real fix has to come from MediaTek. Reband makes the failure cost a few seconds instead of leaving you on 2.4 GHz.
- **Each reconnect interrupts Wi-Fi for about five seconds.** That happens right after a connect that already failed, typically after waking the laptop.
- **At most four reconnects per connect.** If a network fails three sessions in a row, Reband leaves that network alone for twelve hours. It also stops after six sessions in ten minutes.
- **Where the display comes from.** The band is what the driver logged when it joined the access point; Reband re-reads it every few seconds, so it also follows link changes that Windows does not announce. The link speed (also in the icon's tooltip) is read live from Windows. If the driver's entries cannot be read, the tooltip says "band unknown" instead of guessing.
- **It depends on the driver's log format.** The entries it reads are not documented by MediaTek. If a driver update changes them, Reband stays idle; it cannot misfire on entries it does not recognise.
- **Tested on one machine and one card** (see *Tested hardware* below). Other cards that use the same MediaTek driver (MT7921 / RZ608, MT7902, MT7920) may behave the same; that is untested. The setup window tells you which card your computer has. Reports are welcome.
- **The green icon says "5 GHz"** also when the connection is on 6 GHz.
- **Privacy.** Reband makes no network connections of its own and collects nothing. It reads two Windows event logs, calls the Windows Wi-Fi API to disconnect and connect, and writes its settings under `HKCU\Software\Reband` and a small log file. Network names appear in that local log.

## Tested hardware

Reband was written and tested on this combination:

| | |
|---|---|
| Laptop | ASUS Vivobook S 16, model M5606KA (printed on the label as M5606K) |
| Wi-Fi card | MediaTek **MT7922A12L**, Wi-Fi 6E, FCC ID MSQ-MT7922A12L. AMD sells this chip as **RZ616** |
| Name in Windows | MediaTek Wi-Fi 6E MT7922 (RZ616) 160MHz Wireless LAN Card |
| PCI ID | 14C3:0616 |
| Drivers | 3.4.2.1304, 3.6.0.1441 and 3.7.0.1476 all show the bug. Reband was tested with 3.6.0.1441 |
| System | Windows 11 |
| Access points | Two TP-Link Archer BE550 (Wi-Fi 7) in a mesh, one network name for 2.4 and 5 GHz |

<img src="docs/laptop-label.jpg" width="720" alt="Label on the underside of the test laptop: ASUS M5606K, contains MT7922A12L">

*The label on the underside of the test laptop. Serial number and codes are removed.*

The MT7922A12L is the solder-down form of the card (M.2 1216). The plug-in form (M.2 2230) is called MT7922A22M. Both use the same chip and the same Windows driver.

## Build it yourself

You need nothing but Windows. The build uses the C# compiler that ships with the .NET Framework:

```powershell
git clone https://github.com/GoneWithTheWind-X/reband.git
cd reband
powershell -ExecutionPolicy Bypass -File build.ps1
```

The result is `dist\Reband.exe`. `build.ps1 -Icon` also rebuilds `assets\reband.ico` and the pictures in this README.

The icons are three vector drawings in `assets\source`. `tools/render-icons.py` renders them to the PNG files in `assets\icons` that the build embeds (it needs `rsvg-convert`; you only run it after changing the artwork).

Command line:

```
Reband.exe                    setup window (from a download) or tray app (when installed)
Reband.exe /tray              run the tray app from where the file is
Reband.exe /install           install without asking   [/noautostart] [/nolaunch]
Reband.exe /uninstall         remove everything        [/quiet]
```

## How the code is laid out

| File | Role |
|---|---|
| `src/Engine.cs` | Decides when to act and runs the reconnect session |
| `src/EventLogs.cs` | Reads the Windows WLAN log and the MediaTek driver's entries |
| `src/Wlan.cs` | Disconnect and connect through the Windows Wi-Fi API |
| `src/TrayApp.cs` | Tray icon, animation and menu |
| `src/IconPainter.cs` | Picks the embedded picture for a state and tray size, writes the `.ico` |
| `assets/source`, `tools/render-icons.py` | The icon artwork and the script that renders it |
| `src/Installer.cs` | Per-user install, uninstall and the setup window |

## Credits

The cause was understood thanks to the Linux fix for the same chip: [wifi: mt76: mt7921: keep the join ROC until the station is authorized](https://github.com/torvalds/linux/commit/6f591a4bb5d9).

Reband is not affiliated with MediaTek, AMD, ASUS, TP-Link or Microsoft.

## Licence

[MIT](LICENSE)
