# The bug: MT7922 loses the WPA handshake on 5 GHz

This page explains what goes wrong, how it was found, what was ruled out, and how you can check whether your own machine is affected.

## What you notice

- The laptop is connected, but on 2.4 GHz, although a strong 5 GHz signal of the same network is available.
- Turning Wi-Fi off and on sometimes brings 5 GHz back and sometimes does not.
- Once the laptop is on 5 GHz, the connection is fast and stable. The trouble is only at the moment of connecting.

## What happens

Connecting to a protected Wi-Fi network takes two steps. First the laptop *associates* with the access point. Then both sides run the WPA *4-way handshake*, four short messages (M1 to M4) that set up the encryption keys.

On an affected connect the sequence is:

| Time | Event |
|---|---|
| 0 ms | Association with the 5 GHz access point succeeds |
| +75 ms | M1 arrives from the access point |
| +75 ms | Windows sends M2 |
| | The access point sends M3 and repeats it. **Nothing reaches Windows.** |
| +1130 ms | The access point gives up and ends the link |
| +1500 ms | Windows connects to the same network on 2.4 GHz, where the handshake completes in about 15 ms |

On a good 5 GHz connect M3 arrives 3 to 18 ms after M2 and the handshake is complete within 20 ms.

After a failure Windows also avoids that 5 GHz access point for a while when you reconnect without disconnecting first. That is why a simple retry often goes straight back to 2.4 GHz, and why Reband disconnects explicitly before it reconnects.

## Why it is the driver

The same failure pattern was analysed in the Linux driver for this chip and fixed in October 2026:
[wifi: mt76: mt7921: keep the join ROC until the station is authorized](https://github.com/torvalds/linux/commit/6f591a4bb5d9).

The commit describes the identical sequence on an MT7922: M2 is sent and acknowledged, M3 is never received, and the access point ends the link. The cause there is a timing problem inside the client. While it joins, the driver holds the radio on the access point's channel. It released that hold at the moment the association completed, which is exactly when M3 arrives, and the chip's firmware then discarded the incoming frames. Before the fix 34 of 73 connects failed; after it, 0 of 40.

Windows uses a different driver for the same chip and firmware family, so the Linux patch cannot be applied. Whether MediaTek's Windows driver has the same internal mistake is not documented. What can be measured is that it shows the same behaviour.

## What was measured on Windows

Test machine: ASUS Vivobook S 16 M5606KA with the MediaTek MT7922A12L Wi-Fi 6E module (shown by Windows as *MediaTek Wi-Fi 6E MT7922 (RZ616) 160MHz Wireless LAN Card*, PCI ID 14C3:0616), Windows 11. Access points: two TP-Link Archer BE550 in a mesh, one network name for 2.4 and 5 GHz, WPA3/WPA2 mixed mode, 5 GHz at 160 MHz.

Reconnects that landed on 5 GHz at the first try:

| Setup | Result |
|---|---|
| Driver 3.6.0.1441 | 20 of 42 |
| Driver 3.7.0.1476 (October 2026) | 5 of 16 |
| 3.7.0.1476, adapter limited to 20 MHz on 5 GHz | 7 of 12 |
| 3.7.0.1476, adapter in 802.11ac mode | 5 of 12 |

Also tried without effect: driver 3.4.2.1304, WPA2-only on both bands, the router's band steering (Smart Connect) off, binding the laptop to one mesh node, roaming aggressiveness off on the adapter, a fixed 80 MHz channel.

So the failure does not depend on the channel width, on Wi-Fi 6 features, on WPA3, on the router's steering or on the driver version. The access point issues a fresh key identifier in every attempt, so it is not reusing stale keys either.

The handshake messages were read with a Windows trace (`netsh trace start scenario=wlan_dbg capture=yes`); the `Microsoft-Windows-NWiFi` provider logs each of M1 to M4.

One caveat: these tests reconnect every few seconds. How often the failure occurs after a real sleep or boot was not measured separately.

The driver's own log gives the larger picture. Over three days of tests and normal use it holds 413 handshake attempts on 5 GHz; 226 of them (55 %) were dropped. After a link on 2.4 GHz the next 5 GHz handshake was dropped in 95 of 210 cases, after a link on 5 GHz in 131 of 203.

### 6 GHz, and networks without a 2.4 GHz band

The same access points also offer 6 GHz. Driver 3.6.0.1441:

| Setup | Result |
|---|---|
| 6 GHz under a name of its own (WPA3) | 3 of 8 connects came up within 45 seconds, 2 of them at the first handshake; 48 dropped handshakes in all |
| One name for 2.4, 5 and 6 GHz, adapter prefers 5 GHz | Windows tried 5 GHz in 10 of 10 connects, never 6 GHz |
| The same, adapter set to *Prefer 6GHz band* | Again 5 GHz in 10 of 10, never 6 GHz |
| Adapter limited to 5 GHz (no fallback possible) | 7 of 8 connects came up, 1 at the first handshake; 36 dropped handshakes; 0.2 to 15.5 seconds to connect; once Windows gave up after 36 seconds |

Outside these test connects Windows did try 6 GHz under the common name a few times, right after the access points had restarted. Two of those handshakes were dropped in the usual way and Windows fell back to 2.4 GHz. After Reband's reconnect Windows did not try 6 GHz again.

The adapter limited to one band by the driver's *Band Selection* setting, 60 seconds allowed per connect:

| Setup | Result |
|---|---|
| 6 GHz only, Windows left alone | Link in 7 of 7 connects; 0.2 to 47 seconds, median 19 |
| 6 GHz only, the connect restarted (disconnect, pause, connect) after 6 seconds without a link | Link in 5 of 7; median 48 seconds |
| 5 GHz only, Windows left alone | Link in 6 of 8; 0.2 to 44 seconds, median 17 |
| The same settings half an hour later | 9 of 9 connects came up within 4 seconds |

Two things follow. Restarting a failing connect does not help when there is no 2.4 GHz link in between; each handshake has about the same chance, and the pauses only cost time. And the failure rate is not constant: it changed from most handshakes failing to almost none within half an hour, on the same access points.

When Windows gave up on a connect in these tests ("The specific network is not available", reason code 163851), it started an automatic connect two to three seconds later, 4 times out of 4.

A program cannot choose the band per network: `WlanConnect` with a list of desired access points (`pDesiredBssidList`) was ignored. Asked for the 2.4 GHz access points only, Windows went to 5 GHz first in 15 of 15 connects; a list with one or two entries, the network name given as well, any BSS type, and a temporary profile all behaved the same.

So the fallback to 2.4 GHz is the mild form of the bug. Where a network name has only one band, Windows repeats the failing attempt every few seconds, and the same fault shows as a slow or failed connect. On 6 GHz the link speed was 2402 Mbit/s, the same as on 5 GHz at 160 MHz.

## What the driver writes to the event log

The MediaTek driver logs to the Windows **System** log under the source `mtkwlex`. Two entries matter. Their binary layout is not documented; this is what was observed in drivers 3.4.2 to 3.7.0:

- **Event 1030**, a join attempt. It contains the access point's address (6 bytes), a band byte (1 = 2.4 GHz, 2 = 5 GHz, 3 = 6 GHz), a channel byte, and the network name.
- **Event 1033**, a link that ended. It contains the access point's address followed by two 32-bit numbers. `7 / 111` is an ordinary disconnect. **`13 / 104` is the dropped handshake** (13 is Windows' code for "the access point deauthenticated us").

A failed connect therefore looks like this in the log:

```
1030  join   <5 GHz access point>
1033  ended  <same access point>   13 / 104
1030  join   <2.4 GHz access point of the same network>
```

Reband looks for exactly this sequence each time a link comes up. Windows reports that in *Applications and Services Logs > Microsoft > Windows > WLAN-AutoConfig > Operational*: event 8001 (connected) for a new connection, and event 11005 (security succeeded) for every link, including the reconnect after sleep, hibernate or a fast-startup boot and a roam between access points. Those resumed connections log no 8001, so Reband watches 11005.

## Check your own machine

Open PowerShell (no administrator rights needed) and count the dropped handshakes the driver has logged:

```powershell
Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'mtkwlex'; Id = 1033 } -MaxEvents 2000 |
  Where-Object {
    ($_.Properties | ForEach-Object { if ($_.Value -is [byte[]]) { [BitConverter]::ToString($_.Value) } }) -match '0D-00-00-00-68-00-00-00'
  } |
  Group-Object { $_.TimeCreated.ToString('yyyy-MM-dd') } |
  Select-Object Name, Count
```

It prints the number of dropped handshakes per day. If the command reports that no events were found, your adapter does not use this driver or has never logged such an entry. A handful per day on a laptop that connects a few times a day means you are affected.

## What Reband does about it

It cannot fix the handshake. It makes the failure cheap:

1. Each time a Wi-Fi link comes up, and once when it starts, it reads the entries above.
2. If the sequence *5 GHz join, 13 / 104, 2.4 GHz join* is there, it stays on the 2.4 GHz link for two seconds, then disconnects, waits three seconds and connects again.
3. It checks the driver's next join entry. On 5 GHz it stops; otherwise it repeats, up to four times.
4. A link on 2.4 GHz without a dropped handshake (a roam, or an access point that restarted) gets one reconnect after 30 seconds, if the driver log or Reband's own record shows that this card has used 5 GHz of that network before. When the driver logs no 5 GHz attempt during that reconnect, 5 GHz is out of reach: Reband stops and tries again after 2, 5, 15 and then every 30 minutes.

The two seconds matter. When the disconnect followed the fallback connect within half a second, the next 5 GHz attempt failed 13 times out of 13. With two seconds on the 2.4 GHz link first, 8 of 11 repairs succeeded with the first reconnect. Why the chip needs that pause is not known; it fits the picture of a timing fault inside the driver. The driver log agrees: when the 2.4 GHz link was ended less than 1.5 seconds after it came up, the next 5 GHz handshake was dropped in 18 of 20 cases.

## If you want a real fix

- Report the problem to your laptop maker and to MediaTek, and refer to the Linux commit above. The more reports, the sooner the Windows driver is corrected.
- If the card in your laptop is the plug-in form (MT7922A22M, an M.2 2230 card in a socket), replacing it with a card from another vendor avoids the bug entirely. The MT7922A12L in the test laptop is the solder-down form and cannot be swapped.
