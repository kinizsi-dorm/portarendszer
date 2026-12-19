# Door control findings from the raw legacy log

Source: `JComV6_162941_1812.txt` (JANTAR Tiran Service v6.83, JCom level-10 log, 2026-12-18 16:29:41 to about 17:07, 3,256,627 lines). Line numbers below are line numbers in that file; times are the log's local times.

Status: findings, now applied. `02_Development_Spec.md` v1.2 (final), section 6 “Door and reader commands”, follows this file: gate commands write every door of the gate's controller in ascending order, permanent open is func 02 / 03, there is no emergency release and no status read after a command, and the door state is taken from the event-poll reply header (item 4 of section 7). The one command v1 uses that is not in this log, disabling a single reader, is marked “to verify on site”. For door and reader frames this file wins over the spec.

## 1. How the commands appear in the log

- Door and reader commands are not created by the Tiran service itself. They come from the legacy client program (`TIRAN SERVER Client Read IN 10.1.1.2`) as ready-built frames, and the service passes them through to COM1. The log therefore has **no button names**: the meaning of each batch is inferred from the frames and from the controller state that follows.
- Every command is the function register write from spec section 4: `05 02 80 40 00 02 [door] [func]`.
- 115 such frames were found. All 115 have a correct checksum, all were answered with ACK (`hdr addr FC`) within about 15-30 ms, and there were **no timeouts, NAKs or retries**.
- Between two function writes the client runs one event-poll round (`07 60` to controllers 1, 2, 3). So consecutive function frames are about 60-80 ms apart. This is a side effect of the legacy client, not something the controllers need.

Example frame (controller 1, door 1, func 08 = disable), line 1374071:

```text
TX  CC E1 01 BC 00 08 05 02 80 40 00 02 01 08
RX  E1 01 FC
```

Example of byte stuffing (checksum = `CC`), line 1482746, controller 2 door 4 func 07; 15 bytes written:

```text
TX  CC EE 02 CC CC 00 08 05 02 80 40 00 02 04 07
```

(The log's "Mem dump" lines show one extra byte after the frame; "Bytes written" confirms it is not sent.)

## 2. The key discovery: the commands always address a whole controller

In the whole log there is **no command for a single reader**. Every batch writes the same func to **all doors of a controller**, in ascending door order:

| Target | Frames in one batch |
| --- | --- |
| F gate | controller 1, doors 1, 2 |
| L gate | controller 2, doors 1, 2, 3, 4 (3 and 4 are unused, but are always written) |
| Key pickup | controller 3, door 1 |
| All | controller 1 doors 1-2, then controller 2 doors 1-4, then controller 3 door 1 (7 frames) |

So "open F" means both F readers' relays (IN and OUT) are driven, and "open L" means all four door outputs of controller 2.

## 3. Timeline of every function batch

| Lines (first frame) | Time | Target | func | Meaning (inferred) |
| --- | --- | --- | --- | --- |
| 1374071 | 16:49:04.125 | F (c1 d1-2) | 08 | Disable F readers |
| 1378724 | 16:49:06.765 | L (c2 d1-4) | 08 | Disable L readers |
| 1448886 | 16:49:46.875 | F | 07 | Enable F readers |
| 1456960 | 16:49:51.468 | Key (c3 d1) | 08 | Disable key reader |
| 1470059 | 16:49:59.031 | Key | 07 | Enable key reader |
| 1482335 | 16:50:06.031 | L | 07 | Enable L readers |
| 1493274 | 16:50:12.250 | All | 08 | Disable all |
| 1505730 | 16:50:19.296 | All | 08 | Disable all (again, already disabled) |
| 1515664 | 16:50:24.875 | All | 08 | Disable all (third time) |
| 1521659 | 16:50:28.203 | All | 07 | Enable all |
| 1593227 | 16:51:09.046 | F | 02 | Permanent open F |
| 1634181 | 16:51:32.421 | F | 03 | Cancel permanent open F |
| 1655707 | 16:51:44.703 | L | 02 | Permanent open L |
| 1662605 | 16:51:48.593 | L | 03 | Cancel permanent open L |
| 1668734 | 16:51:52.046 | Key | 02 | Permanent open key pickup |
| 1673577 | 16:51:54.796 | Key | 03 | Cancel permanent open key pickup |
| 1681260 | 16:51:59.171 | All | 02 | Permanent open all |
| 1687470 | 16:52:02.609 | All | 03 | Cancel all |
| 1693244 | 16:52:05.796 | All | 02 | Permanent open all |
| 1698252 | 16:52:08.546 | All | 03 | Cancel all |
| 1711905 | 16:52:16.250 | F | 01 | One-time open F |
| 1716551 | 16:52:18.875 | L | 01 | One-time open L |
| 1721485 | 16:52:21.656 | Key | 01 | One-time open key pickup |
| 1726546 | 16:52:24.531 | All | 01 | One-time open all |
| 1735061 | 16:52:29.312 | All | 01 | One-time open all |
| 1740877 | 16:52:32.562 | All | 03 | "Normal" sent after the one-time opens had already ended; no visible effect |
| 1995845 | 16:55:14.734 | c1 d1 | 0F | End of full download, controller 1 |
| 2002759 | 16:55:34.640 | c2 d1 | 0F | End of full download, controller 2 |
| 2009685 | 16:55:54.546 | c3 d1 | 0F | End of full download, controller 3 |

## 4. One-time open (func 01)

Frames (F gate, lines 1711905, 1712042):

```text
CC EA 01 BE 00 08 05 02 80 40 00 02 01 01   -> EA 01 FC
CC EB 01 C0 00 08 05 02 80 40 00 02 02 01   -> EB 01 FC
```

L gate (lines 1716551-1716966): the same payload `05 02 80 40 00 02 0n 01` to controller 2 for n = 1, 2, 3, 4.

State afterwards (from the event-poll reply header, see section 7):

| Target | Relay bits after the frames | Relay off again | Pulse length |
| --- | --- | --- | --- |
| F (c1) | `01` then `03` (16:52:16.265 / .328) | door 1 at 16:52:17.265, door 2 at 17.328 | about 1.0 s per door |
| L (c2) | `01`, `03`, `07`, `0F` (16:52:18.921-19.125) | doors 1-4 off one by one 16:52:19.937-20.125 | about 1.0 s per door |
| Key (c3) | `01` (16:52:21.703) | 16:52:24.718 | about 3.0 s |

- The held-open bits (byte 5) stay `00`. The pulse ends by itself; no closing command is needed.
- A one-time open does **not** create an event record (all polls right after it returned no events).

## 5. Permanent open (func 02) and its cancellation (func 03)

Permanent open F (lines 1593227, 1593364):

```text
CC ED 01 C2 00 08 05 02 80 40 00 02 01 02   -> ED 01 FC
CC EE 01 C4 00 08 05 02 80 40 00 02 02 02   -> EE 01 FC
```

Cancellation F (lines 1634181, 1634318), 23 s later:

```text
CC E0 01 B6 00 08 05 02 80 40 00 02 01 03   -> E0 01 FC
CC E1 01 B8 00 08 05 02 80 40 00 02 02 03   -> E1 01 FC
```

L gate: lines 1655707-1656122 (func 02, doors 1-4) and 1662605-1663020 (func 03, doors 1-4).

State afterwards (event-poll header bytes 2 = relay, 5 = held open):

| Step | Controller 1 | Controller 2 |
| --- | --- | --- |
| after door 1 func 02 | relay `01`, held `01` | relay `01`, held `01` |
| after last door func 02 | relay `03`, held `03` | relay `0F`, held `0F` |
| while open | unchanged (F stayed `03`/`03` from 16:51:09 to 16:51:32) | unchanged |
| after door 1 func 03 | relay `02`, held `02` | relay `0E`, held `0E` |
| after last door func 03 | `00`, `00` | `00`, `00` |

- Permanent open is cancelled **only** by func 03 on the same doors, one frame per door. No other frame is sent before or after.
- Controller 3: func 02 gives relay `01` / held `01`; func 03 clears both (lines 1668734, 1673577).
- Permanent open creates no event record.

## 6. Reader disable (func 08) and enable (func 07)

Disable F (lines 1374071, 1374212) and enable F (lines 1448886, 1449023):

```text
CC E1 01 BC 00 08 05 02 80 40 00 02 01 08   -> E1 01 FC
CC E2 01 BE 00 08 05 02 80 40 00 02 02 08   -> E2 01 FC
...
CC E7 01 C1 00 08 05 02 80 40 00 02 01 07   -> E7 01 FC
CC E8 01 C3 00 08 05 02 80 40 00 02 02 07   -> E8 01 FC
```

Disabled bits (event-poll header byte 3): F `01` then `03`; L `01`, `03`, `07`, `0F`; key `01`. Enable clears them door by door back to `00`.

Which of the 5 readers appear:

| Reader | Disabled in the log | Proof that cards were refused |
| --- | --- | --- |
| F IN (c1/1) | yes, always together with F OUT | event 37 at 16:49:26.468 (line 1413287) |
| F OUT (c1/2) | yes, always together with F IN | no card was tried while disabled |
| L IN (c2/2) | yes, always with all c2 doors | event 37 at 16:49:36.062 (line 1429987) |
| L OUT (c2/1) | yes, always with all c2 doors | no card was tried while disabled |
| Key (c3/1) | yes | event 37 at 16:49:53.843 (line 1461042) |

**A single reader was never disabled on its own.** The log only shows disable/enable per gate (F, L, key) and for all controllers together. The frame format addresses one door, so a single-reader disable is technically possible, but the legacy program did not do it in this log.

Repeated disables (16:50:12, 16:50:19, 16:50:24) on already disabled readers were all ACKed and changed nothing.

## 7. Surprises and corrections to the spec

1. **No per-reader open.** The spec's "Open (one reader) = Pulse on one reader" does not appear. One-time open and permanent open always act on the whole gate controller (F = c1 doors 1-2, L = c2 doors 1-4, key = c3 door 1). "All" variants exist for one-time open, permanent open, disable and enable.
2. **There is no separate "emergency release".** func 02 is the permanent open. It exists per gate (F, L, key) and for all; cancellation is func 03 on the same doors.
3. **Controller 2 doors 3-4 are always included**, although they have no reader. The legacy program writes them in every L batch.
4. **The 7 header bytes of an event-poll reply are not always zero.** The spec says they are always `FC 00 00 00 00 00 00` and are ignored. In this log they mirror status block bytes 0-6: byte 2 = relay bits, byte 3 = disabled bits, byte 5 = held-open bits (they change exactly as the status block would). Every poll therefore gives the live door state without a separate status read.
5. **The legacy client does not read the status block after a command.** It sees the result only through the next event-poll replies. The spec's "ReadStatus after each command" adds frames that the legacy program does not send (harmless for the controllers, but not identical traffic).
6. **The `hdr` sequence differs from the spec.** The function frames carry the client's own counter (E1, E2, E3 ... one step per client frame), while the service's own event polls step by 2 (EC, EE, E1, E3 ...). The controller just echoes `hdr`, so the value does not matter for the controller, but legacy `hdr` values cannot be reproduced byte for byte from one shared counter; the rest of the frame (address, checksum rule, payload, stuffing) matches the spec exactly.
7. **Pulse lengths** confirmed: about 1.0 s on controllers 1 and 2, about 3.0 s on controller 3.
8. **Commanded opens produce no event records.** Only card reads do (codes 1, 2, 3, 13, 14, 37 in this log).
9. A func 03 batch on all controllers was sent at 16:52:32, after the one-time opens had already ended. Whether that came from a "Normal" button or was part of the test is not visible in the log.

Not shown in the log: per-reader disable, per-reader open, any failure or retry of a function write, and the names of the legacy buttons.

## 8. Other client traffic seen (for completeness)

- 16:53:55 (line 1886061): `05 02 80 26 00 05 00 00 00 00 00` to controller 3 (clear "last card read"), then status block reads about every 0.4 s: card enrollment at the key pickup reader, as in the spec.
- 16:55:14-16:55:54: full download to each controller, ending with `05 02 80 40 00 02 01 0F` per controller, as in the spec.
