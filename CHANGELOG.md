# Changelog

## 0.1.0

First release.

- Detects the dropped 5 GHz / 6 GHz handshake of the MediaTek MT7922 (RZ616) driver from the driver's entries in the Windows System log.
- Reconnects up to four times until the connection is on the high band again.
- Tray icon with states and animation: drop detected, reconnecting, back on 5 GHz, on 2.4 GHz, not connected, repair off.
- The setup window shows which Wi-Fi card the computer has and whether it is the tested one.
- Menu: retry now, automatic repair on/off, notifications, always show the icon, start with Windows, open log.
- Per-user install and uninstall without administrator rights; one file, no dependencies.
