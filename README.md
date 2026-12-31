<p align="center"><img src="assets/frames/reband-256.png" width="96" alt="Reband icon"></p>

# Reband

On Windows 11, the ASUS Vivobook S M5606KA with the MediaTek Wi-Fi 6E MT7922 (MT7922A12L) (RZ616) 160MHz Wireless LAN Card has a handshake issue when connecting to 5 GHz access points. After it fails, Windows falls back to the 2.4 GHz band.

After trying every driver I could find for this laptop and card (3.4.2.1304, 3.6.0.1441 and 3.7.0.1476), I decided to develop a small app that detects exactly this failure and repairs it. Reband reconnects the laptop until it is back on 5 GHz and shows what it is doing in the system tray: amber while it reconnects, green on 5 GHz, grey on 2.4 GHz or without a connection.

Reband does not fix the driver; only MediaTek can do that. It turns a silent drop to 2.4 GHz into a few seconds of automatic reconnecting. The driver fails in the same way on 6 GHz; what that means is described under [6 GHz and networks with one band](#6-ghz-and-networks-with-one-band).

If your laptop has this Wi-Fi card and your network uses one name for 2.4 GHz and 5 GHz, you may know the symptom: the connection is fast one day and slow the next, and turning Wi-Fi off and on brings the speed back, sometimes only after a few tries.

![The tray icon in its states](assets/frames/states.png)

## Why this exists

On the MT7922, connects to a 5 GHz access point often fail in the same way (about half of them in the tests, with large swings from hour to hour): the card joins the access point, the WPA key exchange starts, and then the driver stops hearing the access point. One second later the access point gives up, and Windows connects to the same network on 2.4 GHz instead. Nothing tells you. You just get a fraction of the speed until the next reconnect happens to succeed.

This is a bug in MediaTek's driver, not in your router. The same failure was found and fixed in the Linux driver for this chip in October 2026. The Windows driver still had it in versions 3.4.2.1304, 3.6.0.1441 and 3.7.0.1476. No router or adapter setting I tried changes it.

The full story, with the evidence and a way to check your own machine, is in **[docs/the-bug.md](docs/the-bug.md)**.

## What Reband does

- It watches for every Wi-Fi link that comes up: new connects, and also the reconnect after sleep, hibernate or a fast-startup boot. After each one it reads the driver's own entries in the Windows event log.
- It acts only when those entries show this exact sequence: join on 5 GHz (or 6 GHz), handshake dropped, connected on 2.4 GHz of the same network.
- It then waits two seconds, disconnects, waits three seconds and connects again; up to four times, until the connection is on 5 GHz.
- It also brings the laptop back when it sits on 2.4 GHz for another reason: a roam at the edge of the 5 GHz range, or an access point that restarted. If the laptop has used 5 GHz of this network before, Reband reconnects once after 30 seconds on 2.4 GHz. If 5 GHz turns out to be out of reach, it tries again after 2, 5, 15 and then every 30 minutes. While a call, a stream or a download is running it waits for a quiet moment, at the first try for five minutes at most.
- The tray icon blinks amber when a drop is detected, lights its arcs one after another while reconnecting, and turns green ("5 GHz") when you are back on 5 GHz. Grey means connected on 2.4 GHz or not connected.
- In every other situation it does nothing: networks that only have 2.4 GHz, connects where Windows itself chose 2.4 GHz, adapters from other vendors.

Reband's own log on the test laptop, from 25 to 31 December 2026 (versions 0.1.1 to 0.1.3, mostly reconnects forced in tests, some normal use), holds 35 repairs. 32 ended on 5 GHz: 31 with a single reconnect, which took 4 to 7 seconds (median 5.7), and one after three reconnects (22 seconds). Of the other three, one happened while the access points were restarting, and two followed a dropped 6 GHz handshake, which a reconnect does not bring back (see [6 GHz and networks with one band](#6-ghz-and-networks-with-one-band)).

## Install

1. Download `Reband.exe` from the [latest release](../../releases/latest).
2. Run it and choose **Install**.

<img src="assets/setup.png" width="430" alt="The Reband setup window">

It installs for your user only, without administrator rights, into `%LOCALAPPDATA%\Programs\Reband`, adds a Start menu entry and (if you leave the box ticked) starts with Windows. It starts through a sign-in task, so it is running a second or two after you sign in; when it starts it also repairs a fallback that happened before it was running. The file is about 300 KB and needs nothing else: it uses the .NET Framework that is part of Windows 10 and 11.

Windows may show a SmartScreen warning ("Windows protected your PC") because the file is not code-signed. Choose *More info* and *Run anyway*, or build it yourself (below) if you prefer not to trust a download.

You can also choose **Run without installing** to try it first.

To update, download the new `Reband.exe`, run it and choose **Install** again. Your settings are kept.

### Uninstall

*Settings > Apps > Installed apps > Reband > Uninstall*, or run `Reband.exe /uninstall`. This removes the program, its settings and its log. If you used the *Band* menu, Windows asks for an administrator confirmation once more: the uninstall sets the Wi-Fi card back to all bands and removes the helper and the tasks of that menu.

## The menu

Click the icon:

| Item | What it does |
|---|---|
| Status lines | Network, band and current link speed, the result of the last repair, and how many drops were repaired so far |
| Retry 5 GHz now | One reconnect session on request, whatever the log says. Not available while the card is limited to one band |
| Repair dropped connections automatically | The main switch. Off: Reband only watches and shows the band |
| Also return to 5 GHz after a roam to 2.4 GHz | On (default): Reband also reconnects when the laptop sits on 2.4 GHz of a network where it has used 5 GHz before. Off: it acts only on dropped handshakes |
| Band | Automatic (all bands), or limit the Wi-Fi card to 2.4, 5 or 6 GHz only. See [Choosing the band](#choosing-the-band) |
| Notifications | Off, only when a repair fails (default), or every repair |
| Always show this icon in the taskbar | Keeps the icon out of the Windows 11 overflow flyout |
| Start with Windows | Autostart for your user (a sign-in task; the Run key where a task cannot be created) |
| Open log | `%LOCALAPPDATA%\Reband\reband.log`, one line per action |

## Choosing the band

*Band* in the menu limits the Wi-Fi card to one band: **2.4 GHz only**, **5 GHz only** or **6 GHz only**. **Automatic (all bands)** is the normal state, in which Reband works as described above.

Windows has no way to choose a band for one network. A program can ask Windows to connect to particular access points of a network, but Windows ignored that in the tests: asked for the 2.4 GHz access points only, it went to 5 GHz first in 15 of 15 connects. What does work is the driver's own *Band Selection* setting, the one in Device Manager. That has three consequences.

- **It needs administrator rights, once.** The first time you choose a band, Reband explains the setup and Windows asks for your confirmation. The setup copies Reband to `Program Files\Reband\RebandHelper.exe` and adds one scheduled task per band ("Reband band 0" and so on). From then on the menu changes the band without a prompt: it starts the task, the task runs the copy, and the copy writes the driver setting and restarts the card. Only administrators can change the copy and the tasks, and the copy accepts nothing but the values the driver itself lists. It needs a Windows account with administrator rights.
- **It applies to the Wi-Fi card, on every network.** With *6 GHz only*, a place without 6 GHz has no Wi-Fi until you choose *Automatic* again. The tooltip and the menu say when the card is limited.
- **With one band there is no fallback.** The driver's handshake bug then shows as a slow connect instead of a drop to 2.4 GHz. In one series of tests connecting took a median of 17 seconds on 5 GHz only and 19 seconds on 6 GHz only, with single connects of more than a minute. Half an hour later nine connects in a row came up within four seconds: how often the handshake fails changes over time.

While the card is limited to one band, Reband never moves the connection: no repair, no return to 5 GHz. It also does not try to speed up the connect, because that made things worse: restarting a failing connect on 6 GHz raised the median from 19 to 48 seconds. Windows repeats the handshake by itself until it gets through; when it gave up, it started again two or three seconds later every time. Reband shows the attempts ("connecting, 6 GHz only (3 dropped handshakes)") and asks Windows to connect again only if Windows has given up and stays idle, which never happened in the tests. A disconnect you asked for stays a disconnect.

For most uses *Automatic* is the better choice: a failed handshake then costs a few seconds, because Windows falls back to 2.4 GHz at once and Reband reconnects from there. A fixed band is for what Automatic cannot do: 6 GHz on a network that uses one name for all bands (in 20 test connects Windows did not choose 6 GHz there once), or staying on 2.4 GHz for its range.

The band can also be set from a command line or a shortcut: `Reband.exe /setband 6` (or `all`, `2.4`, `5`). The running tray app does the rest.

## Limits and safeguards

- **It is a workaround.** The real fix has to come from MediaTek. Reband makes the failure cost a few seconds instead of leaving you on 2.4 GHz.
- **Each reconnect interrupts Wi-Fi for about five seconds.** That happens right after a connect that already failed, typically after waking the laptop.
- **At most four reconnects per connect.** After a repair that did not work, Reband tries again later (after 2, 5, 15 and then every 30 minutes). If a network fails three repairs in a row, Reband leaves that network alone for twelve hours. It also stops after six sessions in ten minutes.
- **The return to 5 GHz costs one reconnect**, about five seconds without Wi-Fi, also when it shows that 5 GHz is out of reach. Reband cannot look first: listing the access points in range needs the Windows location permission, which it does not ask for. So a call that started on 2.4 GHz can be interrupted once, five minutes in. If that try shows that 5 GHz is out of reach, the later tries wait for a quiet moment, however long the call or download lasts.
- **Where the display comes from.** The band is what the driver logged when it joined the access point; Reband re-reads it every few seconds, so it also follows link changes that Windows does not announce. The link speed (also in the icon's tooltip) is read live from Windows. If the driver's entries cannot be read, the tooltip says "band unknown" instead of guessing.
- **It depends on the driver's log format.** The entries it reads are not documented by MediaTek. If a driver update changes them, Reband stays idle; it cannot misfire on entries it does not recognise.
- **Tested on one machine and one card** (see *Tested hardware* below). Other cards that use the same MediaTek driver (MT7921 / RZ608, MT7902, MT7920) may behave the same; that is untested. The setup window tells you which card your computer has. Reports are welcome.
- **The green icon says "5 GHz"** also when the connection is on 6 GHz. The tooltip and the menu name the real band.
- **Privacy.** Reband makes no network connections of its own and collects nothing. It reads two Windows event logs, calls the Windows Wi-Fi API to disconnect and connect, and writes its settings under `HKCU\Software\Reband` and a small log file. Only the optional Band menu goes further: see [Choosing the band](#choosing-the-band). Network names appear in that local log.

## 6 GHz and networks with one band

Reband repairs the case in which Windows falls back to 2.4 GHz of the same network. Three other cases were tested on the test laptop:

- **6 GHz under a name of its own.** The driver drops the handshake there too, and there is nothing to fall back to. Of 8 connects, 3 came up within 45 seconds; in the other 5, Windows repeated the attempt nine or ten times without success. The link speed was the same as on 5 GHz (2402 Mbit/s), because the card uses 160 MHz channels on both bands.
- **One name for 2.4, 5 and 6 GHz.** In 20 test connects Windows never tried 6 GHz, also with the adapter set to *Prefer 6GHz band*. It went to 5 GHz, and Reband worked as described above. Outside those tests Windows did try 6 GHz a few times, right after the access points had restarted. Twice that handshake was dropped and Windows fell back to 2.4 GHz; Reband reconnected, but Windows did not try 6 GHz again. So a repair does not bring 6 GHz back; the connection ends on 5 GHz at the next try.
- **5 GHz only** (the adapter limited to 5 GHz, which is like a network with a separate 5 GHz name). 7 of 8 connects came up, but only one at the first handshake. Connecting took up to 15 seconds, and once Windows gave up after 36 seconds. In a second series 6 of 8 came up within a minute (median 17 seconds).

Reband does not act in the first and the third case; it shows "not connected" until Windows gets through. With this card, a network name that includes 2.4 GHz is the better choice: the connection comes up at once and Reband moves it to 5 GHz. To use 6 GHz on a network with one name for all bands, limit the card to 6 GHz: see [Choosing the band](#choosing-the-band).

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
| Access points | Two TP-Link Archer BE550 (Wi-Fi 7) in a mesh, one network name for 2.4 and 5 GHz. For the 6 GHz tests: 6 GHz under a name of its own, and under the common name |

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
Reband.exe /setband B         ask the running tray app for a band: all, 2.4, 5 or 6
Reband.exe /bandremove        as administrator: all bands again, remove the Band menu's helper and tasks
```

Values under `HKCU\Software\Reband` for tuning and testing (DWORD; Reband reads them while it runs):

| Value | Meaning |
|---|---|
| `SettleMs`, `PauseMs` | Time on the 2.4 GHz link before the disconnect (default 2000), and between disconnect and connect (default 3000), in milliseconds |
| `ReturnDelayMs` | Time on 2.4 GHz before the first try to return to 5 GHz (default 30000) |
| `TestIgnoreEvents` = 1 | Test only: ignore Windows' link events, so that only the periodic check notices a change |
| `TestSkipDropRepair` = 1 | Test only: treat a dropped handshake like a roam, which exercises the return to 5 GHz |

## How the code is laid out

| File | Role |
|---|---|
| `src/Engine.cs` | Decides when to act and runs the reconnect session |
| `src/EventLogs.cs` | Reads the Windows WLAN log and the MediaTek driver's entries |
| `src/Wlan.cs` | Disconnect and connect through the Windows Wi-Fi API |
| `src/Band.cs` | The Band menu: reads the driver's band setting, the one-time setup, and the part that runs with administrator rights |
| `src/TrayApp.cs` | Tray icon, animation and menu |
| `src/IconPainter.cs` | Picks the embedded picture for a state and tray size, writes the `.ico` |
| `assets/source`, `tools/render-icons.py` | The icon artwork and the script that renders it |
| `src/Installer.cs` | Per-user install, uninstall and the setup window |

## Credits

The cause was understood thanks to the Linux fix for the same chip: [wifi: mt76: mt7921: keep the join ROC until the station is authorized](https://github.com/torvalds/linux/commit/6f591a4bb5d9).

Reband is not affiliated with MediaTek, AMD, ASUS, TP-Link or Microsoft.

## Licence

[MIT](LICENSE)
