# Changelog

## 0.1.3

- New: *Band* in the menu limits the Wi-Fi card to 2.4, 5 or 6 GHz only, through the driver's own band setting. A one-time setup (one administrator confirmation) makes later changes work without a prompt. The setting applies to the card on every network.
- While the card is limited to one band, Reband does not move the connection. It shows Windows' connect attempts and asks Windows to connect again only if Windows has given up.
- `Reband.exe /setband all|2.4|5|6` asks the running tray app for a band.
- Uninstalling sets the card back to all bands and removes the helper and the tasks of the Band menu (administrator confirmation).

## 0.1.2

- The tooltip and the menu show the current link speed.
- Band and speed are re-checked every few seconds, so the display follows link changes that Windows does not announce. A fallback noticed this way is repaired too.
- Fixed: a second link change within three seconds of the first was ignored.
- New: Reband also returns to 5 GHz when the laptop sits on 2.4 GHz without a dropped handshake (after a roam, or when an access point restarted). It reconnects once after 30 seconds; if 5 GHz is out of reach it tries again after 2, 5, 15 and then every 30 minutes, and it waits for a quiet moment while a call, stream or download is running (at the first try for five minutes at most). Menu: *Also return to 5 GHz after a roam to 2.4 GHz*.
- After a repair that did not work, Reband tries again later instead of staying on 2.4 GHz until the next connect.
- The second and later reconnects of a repair now wait the same two seconds on the 2.4 GHz link as the first one; they waited about half a second longer.
- 6 GHz tested: the driver reports it as band 3 and drops its handshakes in the same way. The tooltip and the menu show "6 GHz". See the README for what was measured.

## 0.1.1

- Fixed: a fallback to 2.4 GHz after sleep, hibernate or a fast-startup boot was not repaired. Windows logs no "connected" event for a resumed connection; Reband now reacts to "security succeeded" (event 11005), which is logged for every link.
- Fixed: a fallback that happened before Reband was started is now repaired when it starts, however long ago it happened.
- "Start with Windows" uses a sign-in task, which starts the app right at sign-in instead of after Windows' delay for start-up programs.
- Faster repair: about 5.5 seconds instead of 7.5.
- The pauses can be tuned in the registry (`HKCU\Software\Reband`, `SettleMs` and `PauseMs`, in milliseconds).

## 0.1.0

First release.

- Detects the dropped 5 GHz / 6 GHz handshake of the MediaTek MT7922 (RZ616) driver from the driver's entries in the Windows System log.
- Reconnects up to four times until the connection is on the high band again.
- Tray icon with states and animation: drop detected, reconnecting, back on 5 GHz, on 2.4 GHz, not connected, repair off.
- The setup window shows which Wi-Fi card the computer has and whether it is the tested one.
- Menu: retry now, automatic repair on/off, notifications, always show the icon, start with Windows, open log.
- Per-user install and uninstall without administrator rights; one file, no dependencies.
