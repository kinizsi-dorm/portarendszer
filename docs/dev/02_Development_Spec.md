# Jantar access control v1 – development specification

Version 1.2 (final) · 19 Dec 2026 · Companion files: `01_System_Setup.md`, `03_User_Guide.md`, `04_Door_Control_Findings.md`, `assets/ui_mockup.html`; data files: section 17

## 1. Scope, decisions, terms

v1 replaces the legacy programs TiranService, Tiran1 and FrontDesk and their Firebird database with one Windows service, one SQLite database and one browser UI. It drives the existing Jantar controllers on COM1 with exactly the frames the legacy system sends. Every hardware detail in this document was taken from level-10 logs of the legacy system (14 and 18 Dec 2026) and re-verified against them; nothing on the wire is guessed.

**Rules for the whole build:** keep what worked in the legacy system byte for byte (frames, order, timing, offline behaviour); build only the features listed here; prefer the simplest working solution; no feature, setting or table beyond this document. There is one configuration, the production one: no development, test or demo mode in the service (section 2).

### Features in v1

| Area | Feature |
| --- | --- |
| Controllers | Event polling, global anti-passback between the two gates, clock sync every 300 s, full download (configuration and card table) |
| Cards | Add (RFID number read at a reader or typed), delete, set access level, Excel import (also used once at cutover, section 15) |
| Residents | Create, edit, delete, room chosen from the fixed room list, photo, link to a card, Excel import, visitor ban with reason, the two counters “F side inside” and “L side inside” (totals only) |
| Visits | Check-in form (VISITOR or WORKER), host picker with 30-day visit count, open guest cards and the ban and limit warnings, active list, check-out |
| Doors | Control menu: one-time open and permanent open (on / off) per gate (F, L), disable and enable each of the 5 readers (section 6, “Door and reader commands”) |
| Events | Live feed; searchable history on the Log page |
| Platform | Two roles (ADMIN, PORTA), user management (only ADMIN sets passwords), business log of actions and passages (Log page), technical log files with levels 0, 1, 3 and 10, English UI with a Hungarian language file, daily backup, settings page |

### Not in v1

Temporary-card workflow of the legacy program (only visitor cards are used), macros, alarms, time and attendance, reports and printing (a later version), parking, CNS, special visitors, the legacy TCP port 6006, the card swallower function, controller 2 readers 3-4, controller 3 reader 9 (keyboard), names in the controller card records, data retention rules (all data is kept), an automatic migration tool for legacy data (cards are exported by hand and loaded with the Excel import, section 15), migration of legacy residents, open visits, events and visit history, a planned daily service restart, an emergency release (the permanent open of each gate is used instead), commands for all gates at once, a one-time or permanent open of the key pickup, a password change by the user (ADMIN sets passwords), statistics other than the two “inside” counters, controller status shown to PORTA (PORTA sees only the “COM1 unavailable” banner).

### Fixed decisions

| Topic | Decision |
| --- | --- |
| Platform | Windows 11 Pro 64-bit, one PC, the UI runs in a browser on the same PC (`127.0.0.1`), one reception workstation |
| Configuration | One production configuration only. No Development / test mode, no environment-specific settings files, no simulator wired into the service |
| Database | SQLite in WAL mode, used only by the service, data kept forever |
| Hardware access | Only the `Jantar.Driver` module inside the service talks to COM1 |
| Controller offline during a write | Log it and continue with the other controllers; no retry, no message to PORTA (legacy behaviour). Only gate and reader commands are sent again, at most 3 attempts per door, as in the legacy program |
| Card add, delete, change | Card add, delete or access change marks all controllers “download pending”; ADMIN then sends the whole card table (legacy behaviour). Resident data is never written to the controllers; the card record holds no name (13 zero bytes) |
| Check-in, check-out | Written at once into the one card record on each controller (legacy behaviour) |
| Access level of new cards | ALL; F\_ONLY and L\_ONLY exist but are rarely used |
| Broken or lost card | Deleted (hard delete); there is no card status |
| Visitor ban | Only a warning to PORTA; never blocks a check-in |
| Open guest card limit | 3 DAY and 1 NIGHT open visits per host; only a warning to PORTA; never blocks a check-in |
| Business rules | Enforced by the API and UI, not by database triggers |
| Names in code | Short English identifiers everywhere; every UI text comes from an i18n key |
| UI | Plain and utilitarian, as `assets/ui_mockup.html`, with the palette of section 9; app name “KDNP Porta modul”, version “v1.0”; PORTA works only in the FrontDESK screen, ADMIN only in the Admin UI |
| Door commands | Per gate and per reader, with exactly the frames and order of the legacy program (`04_Door_Control_Findings.md`); no emergency release, no status read after a command |

### Terms

| Term | Meaning |
| --- | --- |
| Controller | One Jantar unit on the RS-485 bus behind COM1, addressed 1, 2 or 3 |
| Reader | A card reader attached to a controller, numbered 1-4; reader n opens door n |
| RFID number | The 24-bit number the reader sends and the controller stores (`cards.number`), for example `F21080` = 15863936 |
| Card code | The 4-digit number printed on the card (`cards.code`, unique); the only number operators see and type |
| Group | The access structure id stored in each card record; 1 = allowed, 2 = no access |
| Access level | ALL, F\_ONLY, L\_ONLY or NONE: which group a card gets on each controller |
| Full download | Rewriting all tables of a controller, including the whole card table |
| PORTA | Reception role; ADMIN = administrator role |
| Gate | F (controller 1) or L (controller 2); a gate command always writes every door of its controller |
| One-time open | func `01`: the gate's relays switch on for about 1 s and off by themselves |
| Permanent open | func `02` holds the gate's doors open until func `03` (switch off) |
| VISITOR, WORKER | The two visit categories: a guest of a resident (with host and DAY / NIGHT), or a worker without a host (formerly “service”) |
| Inside counters | “F side inside” and “L side inside”: how many residents' cards had an entry at that gate as their latest entry or exit (section 7, `v_inside_counts`). Totals only; no location is stored or shown per resident |

## 2. Architecture, tech stack, solution layout

One Windows service, `JantarAC`, contains everything: the web server and UI files, the SQLite database access, the background jobs, and the `Jantar.Driver` module that alone owns COM1. The browser talks only to the web layer; all hardware work goes through one hardware worker thread that calls the driver.

```text
 Browser (Edge app window)                 JantarAC Windows service                     RS-485 bus on COM1
 FrontDESK view (PORTA)   <--HTTP/WS-->  [ Web: REST API, WebSocket, UI files ]
 Admin view (ADMIN)                                   |
                                          [ Services: events, anti-passback, visits,
 SQLite (WAL) jantar.db   <---------->      enrollment, download, doors, clock, audit ]
 daily backup 02:30                                   |
                                          [ HardwareWorker: one thread, priority queue ]
                                                      |
                                          [ Jantar.Driver: frames, checksums, COM1 ] ----> Controller 1 (F gate IN/OUT)
                                                                                     ----> Controller 2 (L gate IN/OUT)
                                                                                     ----> Controller 3 (key pickup)
```

Arrows show who calls whom: the browser calls the web layer, the services use SQLite and queue hardware jobs, and only the driver module sends frames on the bus.

### Components

| Component | Project | Responsibility |
| --- | --- | --- |
| `Jantar.Driver` | class library | COM1, frame encoding and decoding, checksums, sequence numbers, timeouts, typed controller commands, card record / date / event codecs, level-tagged technical log callback. No database, no web, no threads of its own. Section 5. |
| `HardwareWorker` | service | The only caller of the driver. One background thread and one priority queue of hardware jobs; runs event polling when the queue is empty. |
| `EventService` | service | Stores polled events, resolves card to person, triggers anti-passback, pushes events to the browser, takes the door state from the poll reply header. |
| `CardService` | service | Check-in and check-out writes, enrollment, full download. |
| `DoorService` | service | Door and reader commands, status reads. |
| `ClockSync` | service | Queues a clock job every 300 s and a status read every 60 s. |
| `DailyJobs` | service | Checks once a minute: daily SQLite backup at `backup_time` (section 13). |
| `Web` | service | REST API, one WebSocket, cookie login, static UI files. |
| `Import` | service | Excel import of cards and residents. |

### Hardware job priorities

The worker always takes the highest-priority job waiting; one job runs to its end before the next starts.

1. Door and reader commands
2. Check-in and check-out writes
3. Card enrollment (read loop)
4. Anti-passback propagation
5. Clock sync
6. Full download
7. Event polling (runs only when nothing else waits)

### Tech stack

| Layer | Choice |
| --- | --- |
| Runtime | .NET 10 LTS, C#, published self-contained for win-x64 (no .NET install on the PC), hosted with `UseWindowsService()` |
| Serial port | `System.IO.Ports.SerialPort` (NuGet `System.IO.Ports`) |
| Database | SQLite through `Microsoft.Data.Sqlite` and `Dapper`; schema changes as numbered SQL files applied by `PRAGMA user_version` |
| Web | ASP.NET Core minimal API on Kestrel, listening only on `http://127.0.0.1:8080`, built-in WebSockets |
| Login | ASP.NET Core cookie authentication; passwords hashed with `PasswordHasher<T>` from ASP.NET Core Identity (PBKDF2) |
| Excel | `MiniExcel` (reads the first sheet of an `.xlsx`) |
| Images | No library. The browser scales a resident photo to max 400 x 400 px and encodes it as JPEG (quality 0.85) with a canvas before upload; the server only checks that it is a JPEG (starts with FF D8) of at most 150 KB. |
| Logging | `Serilog` with a rolling daily file sink; the service's own technical log levels 0, 1, 3 and 10 (section 13) decide what is written. Business actions go to the \`audit\` table, not to files |
| UI | Static HTML, plain JavaScript ES modules and one CSS file in `wwwroot`; no framework, no build step |
| Tests | xUnit |

### Solution layout

```text
JantarAC.sln
  src/Jantar.Driver/            JantarClient, SerialLink, FrameCodec, CardRecord, ExpiryCodec,
                                PackedTime, EventRecord, StatusBlock, exceptions
  src/JantarAC.Service/
    Program.cs                  host, DI, Kestrel, Windows service, Serilog
    Data/                       Db (connection factory, migrations), one repository per table
    Hardware/                   HardwareWorker, EventService, CardService, DoorService, ClockSync
    Web/                        endpoint groups, WsHub, auth
    Jobs/                       DailyJobs
    Import/                     ExcelImport
    sql/001_init.sql            database schema and seed data (section 7)
    rooms.txt                   the 196 room names, copied to the publish output (program folder)
    hw/ctrl1.json ctrl2.json ctrl3.json   legacy download blocks (section 6)
    wwwroot/                    login.html, index.html (FrontDESK), admin.html (Admin UI), favicon.svg,
                                img/logo-white.svg, css/app.css, js/*.js, i18n/en.json, i18n/hu.json
  tests/Jantar.Driver.Tests/    test vectors from jantar_test_vectors.json
  tests/JantarAC.Service.Tests/ fake controller (in-memory ISerialLink), database tests
  install/install.ps1, uninstall.ps1
```

The service always uses the real port (`SerialLink`). The fake controller used by the tests is an in-memory `ISerialLink` (section 5) that lives only in the test projects; it is never referenced by `JantarAC.Service`, and no separate simulator program is built. There is one `appsettings.json` (section 13) and no `appsettings.Development.json` or other environment-specific file.

## 3. Site hardware, access levels, card states, event codes

Three controllers on one RS-485 bus behind COM1 serve five readers in use: two gates (F and L) with one entry and one exit reader each, and the key pickup reader. The two gate controllers are different models of the same Jantar family (2 and 4 reader inputs); they speak the same protocol and are handled identically.

### Controllers

| Address | Model (from status block) | Name in v1 | Global anti-passback | Doors written by a gate command |
| --- | --- | --- | --- | --- |
| 1 | Populus 2, `POP7`, firmware 6.12 | F gate | yes | 1, 2 |
| 2 | Populus 4, `POP7` | L gate | yes | 1, 2, 3, 4 |
| 3 | Regis NT, `REG7` | Key pickup | no | 1 (reader disable / enable only) |

### Readers in use

| Name in v1 | Controller / reader (= door) | Gate | Direction | Event code on success |
| --- | --- | --- | --- | --- |
| F gate - IN | 1 / 1 | F | ENTRY | 1 |
| F gate - OUT | 1 / 2 | F | EXIT | 2 |
| L gate - IN | 2 / 2 | L | ENTRY | 1 |
| L gate - OUT | 2 / 1 | L | EXIT | 2 |
| Key pickup | 3 / 1 | - | PASS | 3 |

Controller 2 readers 3-4 and controller 3 reader 9 are not used. They stay inside the controller configuration (downloaded unchanged), but they are not in the database or the UI. An event from them is still stored with its raw controller and reader number.

### Access levels

Each controller already holds two access structures: group 1 = allowed at all its doors, group 2 = no access (controller 1 and 2 also hold an unused group 3 or 4 from a retired card; it is downloaded unchanged and never assigned). An access level only says which group a card gets on each controller.

| Access level | Ctrl 1 (F) | Ctrl 2 (L) | Ctrl 3 (key) | Used for |
| --- | --- | --- | --- | --- |
| ALL | 1 | 1 | 1 | Default for every new card |
| F\_ONLY | 1 | 2 | 1 | Set by ADMIN, rare |
| L\_ONLY | 2 | 1 | 1 | Set by ADMIN, rare |
| NONE | 2 | 2 | 2 | Blocked cards; free visitor cards |

### Card states on the controllers

Bytes 3-8 of the 24-byte card record (section 4) for each state:

| State | Bytes 3-8 written | Name field | Written by |
| --- | --- | --- | --- |
| PERMANENT card | `[group of card access] 00 00 00 00 00` | 13 zero bytes | full download |
| TEMPORARY card, no open visit | `[group of NONE] 00 00 00 00 00` | `13 zero bytes` | full download |
| TEMPORARY card, open visit | `[group of card access] 80 00 00 [departure date]` | `13 zero bytes` | check-in; full download |
| TEMPORARY card, open visit without a validity end (departure empty) | `[group of card access] 80 00 00 C7 9E` (date 2099-12-30) | `13 zero bytes` | check-in; full download |
| TEMPORARY card after check-out | `[group of NONE] 80 00 00 C7 9E` (date 2099-12-30) | unchanged | check-out |

Flag `80` switches on the expiry check: the controller admits the card until the end of the stored date. The controller checks only the date, not the time.

A visit without a validity end (section 9, check-in dialog, **Validity** unticked) is written with the far date 2099-12-30, so the card works until check-out. The legacy logs contain no check-in without an end date (all 18 captured check-in writes carry `80` and a date), so v1 does not invent a new flag combination: it reuses the captured check-in frame with the captured date `C7 9E` that the check-out already writes. Only the group differs from the check-out (the card's group instead of NONE).

### Event codes

| Code | Meaning | i18n key | English text | Hungarian text |
| --- | --- | --- | --- | --- |
| 1 | Entry granted | `event.1` | Entry | Bejárat |
| 2 | Exit granted | `event.2` | Exit | Kijárat |
| 3 | Pass granted (key pickup) | `event.3` | Pass | Áthaladás |
| 13 | Denied: no access | `event.13` | Denied | Elutasítva |
| 14 | Denied: anti-passback (path error) | `event.14` | Path error | Útvonal hiba |
| 16 | Denied: CardX (legacy name; wrong or unknown card) | `event.16` | CardX | CardX |
| 20 | Controller reset | `event.20` | Reset | Újraindulás |
| 22 | Controller power on | `event.22` | DC on | Táp be |
| 23 | Controller power off | `event.23` | DC off | Táp ki |
| 24 | Controller battery off | `event.24` | Battery off | Akkumulátor ki |
| 37 | Denied: reader disabled | `event.37` | Reader disabled | Olvasó tiltva |
| 41 | Denied: card expired | `event.41` | Expired | Lejárt kártya |
| any other | Stored as decoded | `event.other` | Event {code} | Esemény {code} |

Codes 1, 2, 3, 13, 14 and 37 are the only codes in the captured raw logs. Codes 16, 20, 22, 23, 24 and 41 come from the event table of the legacy program's default database, which gives codes 1, 2, 3, 13 and 14 the same meaning and calls 37 “Felh.8” (user-defined 8); the legacy event list of 8 July to 14 December 2026 shows all of them by name. Codes 13, 14, 16, 37 and 41 are shown in red in the live events.

## 4. Jantar serial protocol

The controllers answer one request at a time over a half-duplex bus. All 104,622 captured request frames re-encode byte for byte with the rules below, all 1,650 captured replies match the reply rules, and all 49 events shown by the legacy program decode to the same time, reader, code and card. The file `jantar_test_vectors.json` holds captured frames for the unit tests.

### Port

COM1, 19200 baud, 8 data bits, no parity, 1 stop bit, no handshake, `DtrEnable = true`, `RtsEnable = true`. Before each request, discard the input buffer.

### Request frame

```text
CC  hdr  addr  chk  Lhi  Llo  payload[L]
```

| Field | Rule |
| --- | --- |
| `CC` | Start byte, sent once |
| `hdr` | `0xE0 OR seq`. One `seq` counter for the port, shared by all controllers: starts at 0, `seq = (seq + 1) mod 15` before every request, so `hdr` runs E1, E2 ... EE, E0, E1 |
| `addr` | Controller address 1-3 |
| `Lhi Llo` | Payload length, big-endian |
| `chk` | `(hdr + addr + Lhi + Llo + sum(payload)) AND 0xFF`, then XOR crypt byte; the crypt byte is 0 at this site |
| Stuffing | Every byte after the start byte that equals `CC` is sent twice (`CC CC`) |

Example (read the status block of controller 1): `CC E1 01 A0 00 06 06 02 80 10 00 20`.

The legacy system used two `hdr` counters (the service's polls stepped by 2, the client program's door commands by 1; `04_Door_Control_Findings.md`, section 7 item 6), so the `hdr` values of the legacy logs do not form one sequence. The controller only echoes `hdr`. v1 uses the one counter above for every frame; all other bytes (address, checksum, payload, stuffing) are as captured. The test vectors give the `hdr` of each request, so tests compare frames with the same `hdr`.

### Reply frame

| Kind | Bytes |
| --- | --- |
| ACK (no data) | `hdr addr FC` |
| Data | `hdr addr chk len data[len]` |

- `hdr` and `addr` echo the request; otherwise the reply is invalid.
- The third byte `FC` always means ACK, because a data checksum of `FC` is sent as `FD`.
- `chk` = `(len + sum(data)) AND 0xFF` XOR crypt byte; accept `FD` when the computed value is `FC`.
- Replies are not byte-stuffed.
- v1 never asks for more than 71 data bytes, so `len` is always one byte below `0xC0`; a `len` of `0xC0` or more is treated as a protocol error.
- Reading: collect 3 bytes; if the third is `FC` the reply is complete; otherwise read 1 more byte (`len`) and then `len` data bytes. The whole reply must arrive within 300 ms of the end of the request, otherwise it is a timeout. Captured replies arrived after 16-80 ms.

Example (find card `000005` on controller 3): request payload `08 00 00 05`, reply `E1 03 3B 03 08 00 30` = address `080030`.

### Commands used

| Payload | Purpose | Reply |
| --- | --- | --- |
| `03 t` | Clear table t: 01 cards, 02 time intervals, 03 programs, 04 holidays, 06 event macros, 07 group calendars, 08 calendars, 09 key types | ACK |
| `04 33 YY MM DD hh mm ss DW` | Set clock; binary values; YY = year - 2000; DW 0 = Sunday ... 6 = Saturday. Example `04 33 1A 0C 12 10 2A 11 05` = Friday 2026-12-18 16:42:17 | ACK |
| `05 A2 A1 A0 L1 L0 data` | Write L bytes at address A2A1A0 | ACK |
| `06 A2 A1 A0 L1 L0` | Read L bytes at address A2A1A0 | L data bytes |
| `07 flags` | Get events | ACK, or 7 + 8n data bytes |
| `08 C2 C1 C0` | Find card C2C1C0 in the card table | 3 data bytes: record address |

Find card: the address is valid only if it lies in `080000`-`091A00` and `(address - 0x080000)` is a multiple of 24; any other reply (the controller sends `FF FF FF`) means “not found”.

### Memory addresses used

| Address | Length | Content | Used by |
| --- | --- | --- | --- |
| `020001` | 159 | Controller configuration | full download (replayed) |
| `014000` | 7 per structure | Access structures (byte 0 = group) | full download (replayed) |
| `010008`, `010068` | 96, 24 | Time intervals | full download (replayed) |
| `038001` | 16 | Key types | full download (replayed) |
| `024000` | 512 | Macros | full download (replayed) |
| `018000` | 63 | Event macros | full download (replayed) |
| `02C000` | 196 | LCD texts | full download (replayed) |
| `0200A2` | 30 | Limits | read during full download, value not used |
| `028010` | 32 | Status block | door state, enrollment |
| `028026` | 5 | Last card read (inside the status block) | enrollment |
| `028040` | 2 | Function register | door commands, end of full download |
| `080000` | 24 per card | Card table, sorted ascending by RFID number | full download, check-in, check-out, anti-passback |

### Card record (24 bytes)

| Bytes | Field |
| --- | --- |
| 0-2 | RFID number, big-endian |
| 3 | Group |
| 4 | Flags: bit 7 = expiry check on; bits 1-0 = anti-passback state (0 none, 1 inside, 2 outside); other bits 0 |
| 5-6 | `00 00` |
| 7-8 | Expiry date, big-endian 16 bit: `((year - 2000) << 9) OR (month << 5) OR day`; `00 00` when the flag is off. Examples: `35 93` = 2026-12-19, `C7 9E` = 2099-12-30 |
| 9-10 | `00 00` |
| 11-23 | Name field, 13 bytes. v1 always writes 13 zero bytes. The legacy program wrote a packed name here; it is only shown on a controller display and plays no part in the access decision. |

The legacy name packing (5-bit symbols) is therefore not needed and not implemented.

### Packed time (4 bytes, used in event records and status bytes 10-13)

| Byte | Bits 7 ... 0 |
| --- | --- |
| b0 | bit 7 year parity (ignored), bits 6-3 month, bits 2-0 day bits 4-2 |
| b1 | bits 7-6 day bits 1-0, bits 5-1 hour, bit 0 minute bit 5 |
| b2 | bits 7-3 minute bits 4-0, bits 2-0 second bits 5-3 |
| b3 | bits 7-5 second bits 2-0, bit 4 always 0, bits 3-0 reader number (0 in the status block) |

Year: the server’s current year; if the decoded month is greater than the server’s current month, the previous year.

Impossible date or time (month 0, 30 February, hour 24 ...): in an event record the event is kept with the zero time `1899-12-30 00:00:00`, as in the legacy program, and the driver logs the 8 bytes at level 1. In the status block it is a protocol error.

### Event polling

- Each controller has a `flags` byte, starting at `0x20`.
- Request payload: `07 ((flags AND 0x30) OR 0x40)`.
- Reply: ACK, or data of 7 + 8n bytes (n = 0-8).
- The 7 header bytes mirror status block bytes 0-6 (`04_Door_Control_Findings.md`, section 7 item 4): byte 0 = `FC`, byte 2 = relay bits, byte 3 = disabled bits, byte 5 = held-open bits (bit n - 1 = door n). They are all zero while no door is open or disabled (all replies of the 14 Dec log); for example `FC 00 01 00 00 01 00` (n = 0) followed the permanent open of controller 1 door 1 on 18 Dec at 16:51:09.078. The service takes the live door state from them (section 6, “Door and reader commands”); an ACK leaves the last known state.
- After a data reply with n ≥ 1 has been stored: `flags = (flags AND 0xDF) XOR 0x10`. This tells the controller the batch arrived; without it the next poll returns the same events.
- After an ACK or n = 0: `flags = 0x20`.
- Captured flag sequence: `60, 50, 40, 60`.

Event record (8 bytes): bytes 0-3 packed time with reader, byte 4 event code, bytes 5-7 RFID number big-endian.

Byte 4 is split as in the legacy program:

| Bit 7 | Code | Button |
| --- | --- | --- |
| 0 | bits 6-0 | none |
| 1 | bits 2-0; 5 means 13; 0 with a button and a card (RFID not 0) means 16 (CardX) | bits 6-3 |

Only the code is stored; the button number is not used.

### Function register

Write `05 02 80 40 00 02 [door] [func]`; door = reader number.

| func | Action | Effect seen in the status block |
| --- | --- | --- |
| `01` | One-time open | relay bit on about 1 s (about 3 s on controller 3), then off by itself; no event record |
| `02` | Permanent open | relay and held-open bits on until func `03`; no event record |
| `03` | End permanent open (back to normal) | relay and held-open bits off |
| `07` | Enable reader | disabled bit off |
| `08` | Disable reader | disabled bit on; a card at that reader gives event 37 |
| `0F` (door 1) | Activate after a full download | - |

Each frame addresses one door. Which doors a command writes, and in which order, is in section 6 (“Door and reader commands”).

### Status block (`028010`, 32 bytes, read with `06 02 80 10 00 20`)

| Byte | Content |
| --- | --- |
| 2 | bit (n - 1) = relay of door n on |
| 3 | bit (n - 1) = reader n disabled |
| 5 | bit (n - 1) = door n held open |
| 10-13 | Controller clock, packed time |
| 16-19 | Model, ASCII (`POP7`, `REG7`) |
| 22-26 | Last card read: byte 22 = `00`, bytes 23-25 = RFID number, byte 26 = reader number; all zero after clearing |

## 5. Jantar.Driver module

`Jantar.Driver` is a separate class library inside the solution, used only by the `HardwareWorker`. It turns typed calls into the frames of section 4 and replies into typed results, so no other code sees bytes, checksums or COM1. It has no dependency on the database, the web layer or logging libraries, and starts no threads.

### Public API

```csharp
namespace Jantar.Driver;

public interface ISerialLink : IDisposable
{
    bool IsOpen { get; }
    void Open();                          // throws JantarPortException
    void Close();
    void DiscardInput();
    void Write(ReadOnlySpan<byte> data);  // throws JantarPortException
    int ReadByte(TimeSpan timeout);       // next byte, or -1 on timeout
}

// Real port: SerialPort(portName, 19200, Parity.None, 8, StopBits.One),
// Handshake.None, DtrEnable = true, RtsEnable = true.
public sealed class SerialLink : ISerialLink { public SerialLink(string portName); /* ... */ }

public enum DoorFunction : byte
{
    Pulse = 0x01, HoldOpen = 0x02, Normal = 0x03,
    EnableReader = 0x07, DisableReader = 0x08, Activate = 0x0F
}

public sealed record EventRecord(DateTime Time, int Reader, int Code, int Rfid); // Time = EventRecord.ZeroTime (1899-12-30) when impossible
public sealed record DoorState(byte RelayMask, byte DisabledMask, byte HeldOpenMask); // bit n-1 = door n
// State = header bytes 2, 3 and 5 of a data reply (section 4); null when the controller answered ACK
public sealed record EventBatch(IReadOnlyList<EventRecord> Events, DoorState? State);

public sealed record StatusBlock(
    byte[] Raw,                 // 32 bytes
    byte RelayMask,             // byte 2
    byte DisabledMask,          // byte 3
    byte HeldOpenMask,          // byte 5
    DateTime ControllerClock,   // bytes 10-13
    string Model,               // bytes 16-19
    int LastCardRfid,           // bytes 23-25, 0 = none
    int LastCardReader);        // byte 26

public sealed record CardRecord(int Rfid, byte Group, bool ExpiryCheck, DateOnly? Expiry)
{
    // 24 bytes: RFID, group, flags (0x80 when ExpiryCheck, else 0x00), 00 00,
    // expiry (00 00 when none), 00 00, 13 zero bytes (name field)
    public byte[] ToBytes();
}

public static class ExpiryCodec  { public static ushort Encode(DateOnly d); public static DateOnly Decode(ushort v); }
public static class PackedTime   { public static (DateTime Time, int Reader) Decode(ReadOnlySpan<byte> b4, DateTime now); }

// level 1 = errors, 3 = commands and writes, 10 = raw wire bytes of every frame
public delegate void DriverLog(int level, string message);

public sealed class JantarClient
{
    public JantarClient(ISerialLink link, byte cryptByte = 0, int replyTimeoutMs = 300, DriverLog? log = null);

    // Generic request: returns the reply data, empty for ACK.
    public byte[] Execute(byte controller, ReadOnlySpan<byte> payload);

    public void ClearTable(byte controller, byte table);                          // 03 t
    public void SetClock(byte controller, DateTime localTime);                    // 04 33 ...
    public void WriteMemory(byte controller, int address, ReadOnlySpan<byte> data); // 05
    public byte[] ReadMemory(byte controller, int address, int length);           // 06, length 1-71
    public int? FindCard(byte controller, int rfid);                              // 08, null = not found
    public EventBatch GetEvents(byte controller);                                 // 07
    public void ConfirmEvents(byte controller);                                   // flag rule, after storing
    public void ExecuteFunction(byte controller, byte door, DoorFunction f);      // 05 02 80 40 00 02
    public StatusBlock ReadStatus(byte controller);                               // 06 02 80 10 00 20
    public void ClearLastCard(byte controller);                                   // 05 02 80 26 00 05 00x5
}

public class JantarException : Exception { }
public sealed class JantarPortException : JantarException { }      // COM1 cannot be opened or written
public sealed class JantarTimeoutException : JantarException { }   // no complete reply in 300 ms
public sealed class JantarProtocolException : JantarException { }  // wrong hdr, addr, chk or len
```

### Behaviour

| Topic | Rule |
| --- | --- |
| One request at a time | `Execute` holds a lock for the whole send-and-receive; the class is used only by the hardware worker thread |
| Sequence | One `seq` counter per `JantarClient`, as section 4 |
| Event flags | One `flags` byte per controller inside `JantarClient`, starting at `0x20`. `GetEvents` sends the current flags; when the reply has no events it sets `flags = 0x20` itself. `ConfirmEvents` applies `flags = (flags AND 0xDF) XOR 0x10` and is called only after the events are stored. If it is not called, the next `GetEvents` gets the same events again. |
| Retries | None. Every failure throws; the caller decides. |
| Write size | `WriteMemory` sends what it is given; callers keep to the frame sizes of section 6 (96 bytes for the card table) |
| Trace | When `log` is set, the driver reports each request and reply with a level (section 13): errors at 1, writes and commands at 3 (controller, command, address, data hex, ACK or error, duration), the raw bytes of every frame as sent and received (with stuffing, polls included) and timing at 10. The service passes on only messages at or below the setting `log_level`. |
| Time | `SetClock` uses `DayOfWeek` (Sunday = 0); `PackedTime.Decode` applies the year rule of section 4 with `now` and throws for an impossible time; an event record gets the zero time instead |

### Unit tests (tests/Jantar.Driver.Tests)

- Every request in `jantar_test_vectors.json` encodes to its `wire` bytes, including the 7 frames that need `CC` stuffing.
- Every reply in the file parses to its `data` bytes.
- Every event record decodes to its listed month, day, hour, minute, second, reader, code and card.
- An event record with an impossible time gets the zero time, keeps its other fields and is logged with its bytes; the event code byte is split as in section 4 (`88` with a card gives 16, `99` gives 1, `85` gives 13, `29` gives 41).
- `ExpiryCodec`: `35 93` ↔ 2026-12-19 and `C7 9E` ↔ 2099-12-30.
- `CardRecord: RFID F21080, group 1, expiry 2026-12-19 gives F2 10 80 01 80 00 00 35 93 00 00 and 13 zero bytes`.
- A fake `ISerialLink` covers: ACK, data reply, timeout, wrong checksum, wrong `hdr`, and the event flag sequence `60, 50, 40, 60`.
- `GetEvents`: a data reply `FC 00 01 00 00 01 00` gives no events and `State` = relay `01`, disabled `00`, held open `01`; an ACK gives `State` = null.
- `ExecuteFunction(1, 1, Pulse)` with `hdr` `EA` encodes to `CC EA 01 BE 00 08 05 02 80 40 00 02 01 01` (`04_Door_Control_Findings.md`, section 4).

## 6. Backend behaviour

Every hardware action is a job for the `HardwareWorker`; this section gives each job’s exact steps, order and failure handling. Two separate logs exist: “audit” means a row in the audit table (business actions, shown on the Admin Log page, list below); “log” means a line in the technical log file (section 13).

### Hardware worker

- One dedicated thread, one `PriorityQueue` of jobs (priorities in section 2). A job is a delegate that receives the `JantarClient`; a caller that needs the result awaits a `TaskCompletionSource`.
- When the queue is empty, the worker polls the next enabled controller round-robin (1, 2, 3, 1 ...). An OFFLINE controller is polled at most every 5 s.
- Controller state: ONLINE after any good reply; OFFLINE after 3 failed requests in a row (`JantarTimeoutException` or `JantarProtocolException`). Each change is logged and pushed to the browser (`controllers` message).
- `JantarPortException`: close the port, mark all controllers OFFLINE, show “COM1 unavailable”, try to reopen every 10 s.
- A job that throws anything else is logged; the worker continues with the next job.

### Startup

1. Open the database, apply pending SQL migrations, set `journal_mode=WAL`, `foreign_keys=ON`, `busy_timeout=5000` on every connection.
   Rooms: if the `rooms` table is empty, read `rooms.txt` from the program folder (`AppContext.BaseDirectory`): UTF-8, one room name per line; trim spaces and a trailing CR, skip empty lines, keep everything else exactly as written (no change of case or spelling, file order = `id` order); insert all names in one transaction. The same step runs in `init-admin` (section 14), so the installation fills the table. When the table already has rows the file is not read again: rooms cannot be changed in v1. If the table is empty and the file is missing or empty, log an error (level 0); the service still starts, but no resident can be saved.
2. Start the web server (the UI works even when COM1 does not).
3. Open COM1.
4. Queue: clock sync of all controllers, then a status read of each.
5. Polling starts when the queue is empty.

### Event processing

1. `GetEvents(c)`. No events: next controller.
2. For each event: look up the card by RFID number; the resident holding it; the open visit on it (`out_at IS NULL`). Snapshot the card code and the person’s name (resident name or visitor name).
3. Insert all events of the reply in one transaction with `INSERT OR IGNORE` (the unique key drops repeats). An event with an impossible time is stored with the zero time (section 4), so it never blocks the events behind it.
4. After the commit: `ConfirmEvents(c)`. If the insert failed, do not confirm: the controller sends the same events again on the next poll, so no event is lost.
5. Push each newly inserted event to the browser (`event` message).
   Door state: when the reply was data (7 + 8n bytes, n ≥ 0), compare its header bytes 2, 3 and 5 (`EventBatch.State`) with the last known state of that controller; if any bit changed, store the new state and send a `doors` message. This happens for every data reply, with or without events.
6. Anti-passback: for each new event with code 1 or 2 from a controller with `apb = 1`, whose time is at most 60 s before the server time, queue an anti-passback job. Older events (a backlog after downtime) and events with the zero time are stored but not propagated.

### Anti-passback job

State = 1 after an entry (code 1), 2 after an exit (code 2). For every other enabled controller with `apb = 1` (controller 1 ↔ controller 2):

1. `FindCard(c, rfid)`; not found: skip.
2. `ReadMemory(c, addr, 5)`; bytes 0-2 must equal the RFID number, otherwise log and skip.
3. `WriteMemory(c, addr + 4, [(byte4 AND 0xFC) OR state])`.

Any failure is logged and written to audit as HW\_WRITE\_FAILED; no retry.

### Clock sync

Every 300 s and at startup: `SetClock(c, DateTime.Now)` for each enabled controller. A failure is logged only. A status read of all controllers is queued every 60 s at the same priority; it also updates the door state (bytes 2, 3, 5) and sends `doors` if something changed.

### Check-in

1. API (one transaction): the card must be TEMPORARY with no open visit, otherwise `409 error.card_taken`; insert the visit; commit.
2. Queue the check-in job and answer `201` to the browser (the visit appears at once).
3. Job, for controllers 3, 2, 1 (the legacy order), each enabled:
   1. `FindCard(c, rfid)`; not found: log `card not on controller`, continue with the next controller.
   2. `ReadMemory(c, addr, 5)`; bytes 0-2 must equal the RFID number; otherwise log `record mismatch`, audit HW\_WRITE\_FAILED and continue with the next controller.
   3. `WriteMemory(c, addr + 3, [group, 0x80, 0x00, 0x00, exp_hi, exp_lo])`: group = the card’s access level on this controller (ALL = 1 for every new card); expiry = date part of `departure`, or 2099-12-30 (`C7 9E`) when `departure` is empty.
   4. `ReadMemory(c, addr + 3, 6)` must equal the 6 bytes written; otherwise log `verify failed` and audit HW\_WRITE\_FAILED (no retry).
   5. Any exception: log, audit HW\_WRITE\_FAILED (card, controller, error), continue with the next controller. PORTA gets no message (legacy behaviour).

### Check-out

API: the visit must be open, otherwise `409 error.visit_closed`; it sets `out_at` and `out_by` and commits, then queues a job with the same steps (controllers 3, 2, 1), writing `[group of NONE, 0x80, 0x00, 0x00, 0xC7, 0x9E]`.

### Card add, delete and change

Adding a card, deleting a card and changing a card’s RFID number, type or access level only change the database and set `download_pending = 1` on all enabled controllers. Nothing is written to the controllers until ADMIN starts the full download (legacy behaviour: the whole table is rewritten, with one row more, one row less or one row changed). A change of the card code alone changes nothing on the controllers and sets nothing pending.

### Card enrollment (reading a new card’s RFID number at a reader)

This is how Tiran1 read a card on 18 Dec 2026 at 16:53:55 (controller 3, reader 1, card `0A3EC8`), and the service went on polling events meanwhile.

1. In the card dialog (section 10) ADMIN picks a reader in **Read at** (preselected: the key pickup reader, controller 3 reader 1) and clicks it.
2. Job: `ClearLastCard(c)`.
3. Every 400 ms, for at most 30 s, a short job: `ReadStatus(c)`. When `LastCardRfid` is not 0 and `LastCardReader` equals the chosen reader: `ClearLastCard(c)`, stop, send the RFID number to the browser (`enroll` message with `card_number`, and `existing_code` = the code of the card with that RFID number, or null).
4. After 30 s without a card, or on **Cancel**: `ClearLastCard(c)`, send `enroll` with `error` = `error.enroll_timeout` or `enroll.cancelled`.
5. If `existing_code` is not null, the browser shows `error.card_exists` (“Card already registered, code {code}”) and does not fill the field.

Only one enrollment runs at a time; a second request gets `409 error.enroll_running`. The status reads are priority 3 jobs; a failed read is logged and the loop goes on until the 30 s are over. Holding the card to the reader also produces a normal access event, which is stored as usual.

### Full download

Started by ADMIN in the **Send to controllers** dialog (section 10) for the enabled controllers ticked there (by default those with `download_pending = 1`). While a download is queued or running, another request gets `409 error.download_running`. Controllers are handled one after the other; each controller is one job, so other jobs run between controllers.

Steps for controller c come from `hw/ctrl{c}.json`, a list of 28 steps captured from the legacy download of 18 Dec 2026 (identical to the one of 14 Dec):

| Step type | What the service does |
| --- | --- |
| `clear` | `Execute(c, payload)` - eight steps: tables 03, 01, 02, 04, 06, 07, 08, 09 |
| `write` | `Execute(c, payload)` - the payload is sent exactly as stored (configuration, structures, time intervals, key types, macros, event macros, LCD texts, and finally `05 02 80 40 00 02 01 0F`) |
| `read` | `Execute(c, payload)` - status and limits; the reply is not used |
| `card_table` | Write the card table (below) |
| `set_clock` | `SetClock(c, DateTime.Now)` |

Card table: take the rows of `v_card_records` for this controller, ordered by RFID number ascending; build each 24-byte record with `CardRecord` (group, flag `80` and expiry only for an open visit, name field 13 zero bytes); concatenate; send with `WriteMemory(c, 0x080000 + offset, chunk)` in chunks of 96 bytes (4 records), the last chunk shorter. No end marker. About 18 s for 782 cards. The controller holds at most 3008 cards, so ADMIN cannot add card number 3009.

Progress (`download` message: controller, step number of 28, percent of the card table) is sent after each step. Any exception: stop this controller, keep `download_pending = 1`, log, send `download` with the error; continue with the next controller. Success: `download_pending = 0`. While a controller’s card table is being rewritten, that controller refuses cards (about 20 s).

### Door and reader commands

PORTA gives these commands in the **Control** menu (section 9). The frames and their order are exactly those of the legacy program, taken from the raw log of 18 Dec 2026 (`04_Door_Control_Findings.md`, sections 2-6): one function-register write per door, in ascending door order, with no other frame before or after. A gate command always writes every door of the gate's controller, including controller 2 doors 3 and 4, which have no reader (the legacy program always writes them).

| Control menu row | API | Driver calls, in this order | Audit |
| --- | --- | --- | --- |
| Gate F: One-time open | `POST /api/gates/1/open` | `ExecuteFunction(1, 1, Pulse)`, `ExecuteFunction(1, 2, Pulse)` | `GATE_OPEN` |
| Gate L: One-time open | `POST /api/gates/2/open` | `ExecuteFunction(2, d, Pulse)` for d = 1, 2, 3, 4 | `GATE_OPEN` |
| Gate F: Permanent open on / off | `PUT /api/gates/1/hold` | `HoldOpen` / `Normal` on controller 1 doors 1, 2 | `GATE_HOLD_ON` / `GATE_HOLD_OFF` |
| Gate L: Permanent open on / off | `PUT /api/gates/2/hold` | `HoldOpen` / `Normal` on controller 2 doors 1, 2, 3, 4 | `GATE_HOLD_ON` / `GATE_HOLD_OFF` |
| Gate F: In reader disabled on / off | `PUT /api/readers/{id}/disabled` | `DisableReader` / `EnableReader` on controller 1 door 1 only | `READER_DISABLE` / `READER_ENABLE` |
| Gate F: Out reader disabled on / off | same | controller 1 door 2 only | same |
| Gate L: In reader disabled on / off | same | controller 2 door 2 only | same |
| Gate L: Out reader disabled on / off | same | controller 2 door 1 only | same |
| Key pickup: Reader disabled on / off | same | controller 3 door 1 only | same |

Examples on the wire (controller 1, as captured): one-time open F = `05 02 80 40 00 02 01 01`, then `05 02 80 40 00 02 02 01`; permanent open F on = func `02` on doors 1, 2; off = func `03` on doors 1, 2.

- **Single-reader disable and enable: to verify on site.** The legacy log contains reader disable and enable only for whole gates (F: doors 1-2, L: doors 1-4, key pickup: door 1). v1 disables one reader with the same frame for that one door (`05 02 80 40 00 02 [door] 08`, enable `07`). The format addresses one door, so this is expected to work, but it was never captured; it is checked at the real readers (section 16, on-site test). The code of the legacy program also has a single-reader disable that builds the same frame. The key pickup frame is exactly the captured one (controller 3 has only door 1).
- There is no emergency release, no command for all gates at once, and no open command for the key pickup.
- No status read follows a command (the legacy program did not read one either). The new state arrives in the header of the next event-poll reply of that controller (section 4, “Event polling”; event processing above) and from the status read every 60 s; a change is pushed as a `doors` message.
- The **Permanent open** switch of a gate shows on while any door of that gate has its held-open bit set; a reader switch shows on while that reader's disabled bit is set. A one-time open changes no switch.
- A command for a controller that is switched off (Enabled = off, section 10) is refused by the API with `409 error.controller_disabled`; nothing is sent.
- A door write that fails (no reply, bad reply) is sent again, at most 3 attempts per door, as in the legacy program; the payload is the same each time. When COM1 is lost there is no second attempt.
- A door that fails every time is logged (level 1); the remaining doors are still written. Each command writes one audit row when its job ends: place = gate or reader name, ok = 0 and details = the error when any door failed.
- A one-time or permanent open creates no event record on the controller; the audit row is the only trace.

### Failure summary

| Failure | Result |
| --- | --- |
| No reply, bad reply | Exception from the driver; 3 in a row make the controller OFFLINE; polled every 5 s until it answers |
| Write job hits an OFFLINE controller | The job still tries once; the failure is logged; no retry, no PORTA message |
| Gate or reader command fails on a door | At most 3 attempts per door, then logged and audited with ok = 0 |
| Event with an impossible time | Stored with the zero time, logged at level 1, confirmed; polling goes on |
| COM1 lost | All OFFLINE, reopen every 10 s, red “COM1 unavailable” banner under the header on every page |
| Database error in an API call | Transaction rolled back, HTTP 500 with `error.database`, logged |
| Database error while storing events | Events not confirmed, read again on the next poll |
| Service process ends | Windows restarts it after 1 minute (service recovery, section 14) |

### Audit actions

Every user action and every business-relevant service action writes one `audit` row: time, user (id and name; empty for the service), action code, card code and RFID number when a card is involved, person name, place (reader, gate or controller name), details, ok. Passages are not copied into `audit`: they are the `events` rows, and the Log page shows both through the view `v_log`.

| Action code | Written when | Card / person / place / details |
| --- | --- | --- |
| `LOGIN`, `LOGIN_FAILED` | login attempt | details = username |
| `VISIT_CHECKIN`, `VISIT_CHECKOUT` | check-in, check-out | card, visitor name, details = category, host, departure (or “no end”) |
| `HW_WRITE_FAILED` | a check-in, check-out or anti-passback write failed on a controller | card, place = controller, details = error |
| `GATE_OPEN` | One-time open of a gate | place = gate |
| `GATE_HOLD_ON`, `GATE_HOLD_OFF` | Permanent open of a gate switched on / off | place = gate |
| `READER_DISABLE`, `READER_ENABLE` | A reader switched to disabled / enabled | place = reader |
| `CARD_READ` | enrollment returned a card or timed out | card, place = reader, ok = 0 on timeout |
| `CARD_ADD`, `CARD_EDIT`, `CARD_DELETE` | card changes (the edit dialog changes code, RFID number, type and access in one save) | card, details = changed fields old -> new |
| `RESIDENT_ADD`, `RESIDENT_EDIT`, `RESIDENT_DELETE`, `RESIDENT_PHOTO` | resident changes | person, card, details = changed fields |
| `BAN_SET` | visitor ban set | person, details = end date and reason |
| `IMPORT_CARDS`, `IMPORT_RESIDENTS` | Excel import | details = file name, rows |
| `DOWNLOAD_START`, `DOWNLOAD_DONE`, `DOWNLOAD_FAILED` | full download (Send to controllers) | place = controller, details = cards written or error |
| `CLOCK_SYNC` | manual Sync clocks now | - |
| `CONTROLLER_OFFLINE`, `CONTROLLER_ONLINE`, `COM_LOST`, `COM_OPEN` | hardware state changes | place = controller or COM port |
| `CONTROLLER_ENABLE`, `CONTROLLER_DISABLE` | Enabled switch on the Controllers page | place = controller |
| `USER_ADD`, `USER_EDIT`, `PASSWORD_SET`, `SETTINGS_CHANGE` | administration (`PASSWORD_SET` = ADMIN set a user's password) | details = username and changed fields (never passwords) |
| `BACKUP_DONE`, `BACKUP_FAILED` | backup | details = file or error |

## 7. Database

The SQLite file `C:\ProgramData\JantarAC\jantar.db` has 12 tables and 4 views. Cards hold only card data; residents and visits point at cards; events keep raw hardware values and a snapshot of code and name, so history stays readable after deletes. The database enforces types, unique RFID numbers and foreign keys; all other rules are in the API.

### Tables

| Table | Holds | Relations |
| --- | --- | --- |
| `cards` | RFID number (unique), 4-digit code (unique), type PERMANENT or TEMPORARY, access level | - |
| `rooms` | the fixed list of room names, filled from `rooms.txt` (section 6, “Startup”), never edited in v1 | - |
| `residents` | name, room (one name of `rooms`, for example `L601`), photo, note, visitor ban end date and reason | `card_id` → cards, at most one resident per card; set to NULL when the card is deleted |
| `visits` | category VISITOR or WORKER, visitor or worker name, DAY or NIGHT, arrival, departure (empty = no validity end), note, who checked in and out, check-out time | `card_id` → cards, `host_id` → residents, `in_by` and `out_by` → users; all set to NULL when the target is deleted |
| `access_levels`, `access_groups` | the 4 access levels and their group per controller | seed data |
| `controllers`, `readers` | 3 controllers, 5 readers | seed data |
| `events` | controller time, controller, reader, code, RFID number, card code and name snapshot | → cards, residents, visits, set to NULL on delete |
| `users` | username, name, password hash, role, language, active | - |
| `settings` | key and value | seed data |

Also: `audit` holds the business log of user and service actions (section 6, Audit actions) with user, card, person and place as snapshots; the view `v_log` lists `events` (passages) and `audit` (actions) together for the Admin Log page; the view `v_inside_counts` gives the two inside counters of the FrontDESK Residents tab (residents have only a room, no location field); `v_free_cards` and `v_card_records` serve the check-in dropdown and the full download. Residents are linked to cards only through `residents.card_id`; no resident data is ever written to a controller.

### Rules enforced by the API

| Rule | How |
| --- | --- |
| A resident gets a PERMANENT card, a visit a TEMPORARY card | The pickers only list that type |
| One open visit per card | The dropdown lists `v_free_cards`; check-in re-checks inside its transaction and returns `409 error.card_taken` |
| VISITOR needs a host and DAY or NIGHT; WORKER has neither (both stored as NULL) | Form and API validation, `400` |
| Departure, when given, after arrival; empty departure = no validity end | Form and API validation, `400` |
| A card held by a resident or an open visit cannot be deleted, and its type cannot be changed | `409 error.card_in_use`, `detail` = the holder’s name |
| A resident's room is one of the names in `rooms` | Dropdown in the dialog; API `400 error.invalid` (`detail` = `room`); Excel import `400 error.import_room` with the row number; the foreign key `residents.room → rooms.name` is the last guard |
| A visitor ban ends today or later | API validation, `400 error.invalid` (`detail` = `until`) |
| RFID number and card code are unique | `409 error.card_exists` / `409 error.code_exists` |
| At most 3008 cards | `409 error.card_limit` |
| Visitor ban | Only shown as a warning; never blocks |
| Open guest card limit (3 DAY, 1 NIGHT per host) | Only shown as a warning; never blocks |

### Values used in the code

| Item | Rule |
| --- | --- |
| Times | Server local time as text `YYYY-MM-DD HH:MM:SS`; dates as `YYYY-MM-DD` |
| Hardware expiry date | `date(departure)`, or 2099-12-30 when `departure` is NULL |
| Card code | Text of exactly 4 digits with leading zeros (`0123`); typed and imported codes of 1-3 digits are padded |
| Ban active | `ban_until IS NOT NULL AND ban_until >= date('now','localtime')` |
| Visits in the last 30 days | `COUNT(*) FROM visits WHERE host_id = ? AND category = 'VISITOR' AND arrival >= datetime('now','localtime','-30 days')` |
| Open guest cards | `open_day` / `open_night`: `COUNT(*) FROM visits WHERE host_id = ? AND category = 'VISITOR' AND out_at IS NULL`, split by `visit_type` |
| Limit reached | For the chosen DAY / NIGHT: `open_day >= 3` or `open_night >= 1` |
| Inside counters | `v_inside_counts`: for each resident with a card, the card's latest event with code 1 or 2 at a reader with a gate (F or L; key pickup ignored), latest by controller time then id. An entry (code 1) counts the resident inside on that gate's side; an exit (code 2) or no event counts nowhere. Because anti-passback is global, a card that entered at F and left at L is outside. The view returns one row per gate with residents inside; a missing gate means 0. |

### DDL (`sql/001_init.sql`)

```sql
-- =====================================================================
-- Jantar access control v1 - SQLite schema (migration 1)
-- SQLite >= 3.38, WAL mode, owned only by the backend service.
-- The service sets journal_mode = WAL, foreign_keys = ON and busy_timeout = 5000
-- on every connection (development spec section 6, Startup); this file holds
-- no connection PRAGMAs, so it can run inside one migration transaction.
-- Timestamps: TEXT 'YYYY-MM-DD HH:MM:SS' server local time. Dates: 'YYYY-MM-DD'.
-- Business rules (card type per use, one open visit per card, VISITOR needs
-- a host) are enforced by the API and the UI, not by the database.
-- =====================================================================

-- ---------------------------------------------------------------------
-- Hardware
-- ---------------------------------------------------------------------
CREATE TABLE controllers (
    id                INTEGER PRIMARY KEY,
    address           INTEGER NOT NULL UNIQUE,
    name              TEXT    NOT NULL,
    apb               INTEGER NOT NULL DEFAULT 0 CHECK (apb IN (0,1)),      -- global anti-passback
    enabled           INTEGER NOT NULL DEFAULT 1 CHECK (enabled IN (0,1)),
    download_pending  INTEGER NOT NULL DEFAULT 0 CHECK (download_pending IN (0,1))
);

CREATE TABLE readers (
    id             INTEGER PRIMARY KEY,
    controller_id  INTEGER NOT NULL REFERENCES controllers(id) ON DELETE CASCADE,
    number         INTEGER NOT NULL,                  -- reader = door number on the controller
    name           TEXT    NOT NULL,
    gate           TEXT    CHECK (gate IN ('F','L')),
    direction      TEXT    NOT NULL CHECK (direction IN ('ENTRY','EXIT','PASS')),
    UNIQUE (controller_id, number)
);

-- ---------------------------------------------------------------------
-- Access levels: group byte per controller
-- ---------------------------------------------------------------------
CREATE TABLE access_levels (
    code   TEXT    PRIMARY KEY,                       -- ALL, F_ONLY, L_ONLY, NONE
    sort   INTEGER NOT NULL
);

CREATE TABLE access_groups (
    access         TEXT    NOT NULL REFERENCES access_levels(code) ON DELETE CASCADE,
    controller_id  INTEGER NOT NULL REFERENCES controllers(id)     ON DELETE CASCADE,
    group_no       INTEGER NOT NULL,
    PRIMARY KEY (access, controller_id)
);

-- ---------------------------------------------------------------------
-- Rooms: the fixed list of room names of the site (196 names, F101 ... LMozgássérült).
-- Filled once from rooms.txt when the table is empty (development spec section 6,
-- "Startup"); not editable in v1. A resident's room must be one of these names.
-- id keeps the order of the file, which is the order of the room dropdown.
-- ---------------------------------------------------------------------
CREATE TABLE rooms (
    id    INTEGER PRIMARY KEY,
    name  TEXT    NOT NULL UNIQUE                     -- exactly as in rooms.txt
);

-- ---------------------------------------------------------------------
-- Cards (ADMIN). No personal data. Deleted when broken or lost.
-- ---------------------------------------------------------------------
CREATE TABLE cards (
    id          INTEGER PRIMARY KEY,
    number      INTEGER NOT NULL UNIQUE CHECK (number BETWEEN 1 AND 16777215),  -- RFID code, written to the controllers
    code        TEXT    NOT NULL UNIQUE,              -- 4-digit code printed on the card (with leading zeros), shown in the UI
    type        TEXT    NOT NULL CHECK (type IN ('PERMANENT','TEMPORARY')),
    access      TEXT    NOT NULL DEFAULT 'ALL' REFERENCES access_levels(code),
    created_at  TEXT    NOT NULL DEFAULT (datetime('now','localtime'))
);

-- ---------------------------------------------------------------------
-- Residents (ADMIN edits; PORTA reads and sets the visitor ban, which expires by itself).
-- Linked to a card by card_id; nothing of the resident is written to the controllers.
-- ---------------------------------------------------------------------
CREATE TABLE residents (
    id          INTEGER PRIMARY KEY,
    name        TEXT    NOT NULL,
    room        TEXT    NOT NULL REFERENCES rooms(name),  -- one of the fixed room names, e.g. L601
    card_id     INTEGER UNIQUE REFERENCES cards(id) ON DELETE SET NULL,
    photo       BLOB,                                 -- JPEG, max 400 x 400 px, <= 150 KB (scaled in the browser)
    note        TEXT,
    ban_until   TEXT,                                 -- date; may not receive visitors until then (warning only)
    ban_note    TEXT,
    created_at  TEXT    NOT NULL DEFAULT (datetime('now','localtime'))
);
CREATE INDEX ix_residents_room ON residents(room);
CREATE INDEX ix_residents_name ON residents(name);

-- ---------------------------------------------------------------------
-- Visits (FrontDESK form). One row per check-in.
-- ---------------------------------------------------------------------
CREATE TABLE visits (
    id           INTEGER PRIMARY KEY,
    category     TEXT    NOT NULL CHECK (category IN ('VISITOR','WORKER')),
    card_id      INTEGER REFERENCES cards(id) ON DELETE SET NULL,
    name         TEXT    NOT NULL,                    -- visitor or worker name
    host_id      INTEGER REFERENCES residents(id) ON DELETE SET NULL,   -- VISITOR only
    visit_type   TEXT    CHECK (visit_type IN ('DAY','NIGHT')),         -- VISITOR only
    arrival      TEXT    NOT NULL,
    departure    TEXT,                                -- validity end, its date goes to the controllers;
                                                      -- NULL = no end (card works until check-out; 2099-12-30 is written)
    note         TEXT,
    in_by        INTEGER REFERENCES users(id) ON DELETE SET NULL,
    out_at       TEXT,                                -- NULL = card still out
    out_by       INTEGER REFERENCES users(id) ON DELETE SET NULL
);
CREATE INDEX ix_visits_open    ON visits(card_id) WHERE out_at IS NULL;
CREATE INDEX ix_visits_arrival ON visits(arrival);
CREATE INDEX ix_visits_host    ON visits(host_id, arrival);

-- ---------------------------------------------------------------------
-- Users
-- ---------------------------------------------------------------------
CREATE TABLE users (
    id             INTEGER PRIMARY KEY,
    username       TEXT    NOT NULL UNIQUE COLLATE NOCASE,
    name           TEXT    NOT NULL,
    password_hash  TEXT    NOT NULL,
    role           TEXT    NOT NULL CHECK (role IN ('ADMIN','PORTA')),
    lang           TEXT    NOT NULL DEFAULT 'en' CHECK (lang IN ('en','hu')),
    active         INTEGER NOT NULL DEFAULT 1 CHECK (active IN (0,1)),
    created_at     TEXT    NOT NULL DEFAULT (datetime('now','localtime'))
);

-- ---------------------------------------------------------------------
-- Access events. Raw values always kept; links and name resolved at ingest.
-- ---------------------------------------------------------------------
CREATE TABLE events (
    id           INTEGER PRIMARY KEY,
    time         TEXT    NOT NULL,                    -- controller time
    received     TEXT    NOT NULL DEFAULT (datetime('now','localtime')),
    ctrl         INTEGER NOT NULL,                    -- controller address
    reader       INTEGER NOT NULL,
    code         INTEGER NOT NULL,
    card_number  INTEGER NOT NULL,
    card_id      INTEGER REFERENCES cards(id)     ON DELETE SET NULL,
    resident_id  INTEGER REFERENCES residents(id) ON DELETE SET NULL,
    visit_id     INTEGER REFERENCES visits(id)    ON DELETE SET NULL,
    card_code    TEXT,                                -- snapshot at ingest (4-digit code)
    name         TEXT,                                -- snapshot at ingest (resident or visitor name)
    UNIQUE (ctrl, time, reader, code, card_number)
);
CREATE INDEX ix_events_time     ON events(time);
CREATE INDEX ix_events_card     ON events(card_number, time);
CREATE INDEX ix_events_resident ON events(resident_id, time);
CREATE INDEX ix_events_visit    ON events(visit_id);

-- ---------------------------------------------------------------------
-- Audit: business log of user and system actions (passages are in events)
-- ---------------------------------------------------------------------
CREATE TABLE audit (
    id           INTEGER PRIMARY KEY,
    time         TEXT    NOT NULL DEFAULT (datetime('now','localtime')),
    user_id      INTEGER REFERENCES users(id) ON DELETE SET NULL,   -- NULL = the service itself
    user_name    TEXT,                                -- snapshot
    action       TEXT    NOT NULL,                    -- action code, section 6 of the development spec
    card_code    TEXT,                                -- snapshot, when a card is involved
    card_number  INTEGER,                             -- RFID number, when a card is involved
    person       TEXT,                                -- resident or visitor name snapshot
    place        TEXT,                                -- reader, gate or controller name
    details      TEXT,                                -- short free text (old -> new values, error text)
    ok           INTEGER NOT NULL DEFAULT 1 CHECK (ok IN (0,1))
);
CREATE INDEX ix_audit_time ON audit(time);

-- ---------------------------------------------------------------------
-- Settings
-- ---------------------------------------------------------------------
CREATE TABLE settings (
    key    TEXT PRIMARY KEY,
    value  TEXT NOT NULL
);

-- ---------------------------------------------------------------------
-- Views
-- ---------------------------------------------------------------------
-- FrontDESK card dropdown
CREATE VIEW v_free_cards AS
SELECT c.id, c.code, c.number FROM cards c
WHERE c.type = 'TEMPORARY'
  AND NOT EXISTS (SELECT 1 FROM visits v WHERE v.card_id = c.id AND v.out_at IS NULL)
ORDER BY c.code, c.number;

-- One row per card and controller: the values for the card table of a full download
-- (the 13-byte name field of the controller record is always written as zeros)
CREATE VIEW v_card_records AS
SELECT c.number, ctl.address AS ctrl,
       CASE WHEN c.type = 'PERMANENT' OR v.id IS NOT NULL THEN g.group_no ELSE n.group_no END AS group_no,
       CASE WHEN v.id IS NOT NULL THEN 128 ELSE 0 END AS flags,
       CASE WHEN v.id IS NOT NULL THEN COALESCE(date(v.departure), '2099-12-30') END AS expiry
FROM cards c
CROSS JOIN controllers ctl
JOIN access_groups g ON g.access = c.access AND g.controller_id = ctl.id
JOIN access_groups n ON n.access = 'NONE'   AND n.controller_id = ctl.id
LEFT JOIN visits v    ON v.card_id = c.id AND v.out_at IS NULL
WHERE ctl.enabled = 1;

-- FrontDESK Residents tab: the two counters "F side inside" and "L side inside".
-- For each resident with a card, take the card's latest entry or exit event at the
-- F or L gate (key pickup ignored), latest by controller time, then id. An entry
-- (code 1) counts the resident as inside on the side of that gate; an exit (code 2)
-- or no event counts nowhere. Totals only: no location is stored or shown per resident.
-- One row per gate with at least one resident inside: gate ('F' or 'L'), inside (count).
CREATE VIEW v_inside_counts AS
SELECT last_gate AS gate, COUNT(*) AS inside
FROM (
    SELECT (SELECT CASE WHEN e.code = 1 THEN rd.gate END
            FROM events e
            JOIN controllers ct ON ct.address = e.ctrl
            JOIN readers rd     ON rd.controller_id = ct.id AND rd.number = e.reader
            WHERE e.card_number = c.number AND e.code IN (1,2) AND rd.gate IS NOT NULL
            ORDER BY e.time DESC, e.id DESC
            LIMIT 1) AS last_gate
    FROM residents r
    JOIN cards c ON c.id = r.card_id
)
WHERE last_gate IS NOT NULL
GROUP BY last_gate;

-- Admin Log page: passages (events) and actions (audit) in one list
CREATE VIEW v_log AS
SELECT 'event' AS source, e.time, NULL AS user_name, 'EVENT_' || e.code AS action,
       e.card_code, e.card_number, e.name AS person,
       COALESCE(rd.name, 'Controller ' || e.ctrl || ' reader ' || e.reader) AS place,
       NULL AS details, CASE WHEN e.code IN (1,2,3) THEN 1 ELSE 0 END AS ok
FROM events e
LEFT JOIN controllers ct ON ct.address = e.ctrl
LEFT JOIN readers rd     ON rd.controller_id = ct.id AND rd.number = e.reader
UNION ALL
SELECT 'audit', a.time, a.user_name, a.action, a.card_code, a.card_number, a.person, a.place, a.details, a.ok
FROM audit a;

-- ---------------------------------------------------------------------
-- Seed data
-- ---------------------------------------------------------------------
INSERT INTO controllers (id, address, name, apb) VALUES
 (1, 1, 'F gate', 1),
 (2, 2, 'L gate', 1),
 (3, 3, 'Key pickup', 0);

INSERT INTO readers (controller_id, number, name, gate, direction) VALUES
 (1, 1, 'F gate - IN',  'F', 'ENTRY'),
 (1, 2, 'F gate - OUT', 'F', 'EXIT'),
 (2, 2, 'L gate - IN',  'L', 'ENTRY'),
 (2, 1, 'L gate - OUT', 'L', 'EXIT'),
 (3, 1, 'Key pickup',   NULL, 'PASS');

INSERT INTO access_levels (code, sort) VALUES ('ALL',1), ('F_ONLY',2), ('L_ONLY',3), ('NONE',4);

INSERT INTO access_groups (access, controller_id, group_no) VALUES
 ('ALL',1,1),    ('ALL',2,1),    ('ALL',3,1),
 ('F_ONLY',1,1), ('F_ONLY',2,2), ('F_ONLY',3,1),
 ('L_ONLY',1,2), ('L_ONLY',2,1), ('L_ONLY',3,1),
 ('NONE',1,2),   ('NONE',2,2),   ('NONE',3,2);

INSERT INTO settings (key, value) VALUES
 ('backup_time',   '02:30'),
 ('log_level',     '3'),
 ('log_keep_days', '30');

PRAGMA user_version = 1;
```

## 8. Roles and permissions

There are two roles, each with its own screen. PORTA works only in the FrontDESK screen (section 9); ADMIN works only in the Admin UI (section 10), which replaces all former Tiran1 functions. The server checks the role on every API call: ADMIN endpoints return `403` to PORTA; hiding buttons in the UI is not enough. PORTA endpoints also accept ADMIN (the Admin UI uses some of them, for example the resident list and check-out), but the Admin UI has no FrontDESK functions: “-” in the table means that ADMIN has no screen for it.

| Function | PORTA | ADMIN |
| --- | --- | --- |
| Check in a visitor or worker; see active visits; live event feed (last 50) | yes | - |
| Check out a visit | yes | yes (Visits page) |
| Residents tab: list, photo, inside counters | yes, read only | - |
| Set a resident’s visitor ban (end date and reason required; it expires by itself) | yes | - |
| Control menu: one-time open, permanent open, reader disable and enable | yes | - |
| Create, edit, delete residents; photo; link a card; Excel import | no | yes |
| Add (with card reading), edit, delete cards; Excel import | no | yes |
| Visit history and Log page (passages and actions) | no | yes |
| Send to controllers (full download), sync clocks, Controllers page with the controller state | no | yes |
| Users (including setting any user's password), settings, backup | no | yes |
| Change own language | yes | yes |
| Change own password | no | no (ADMIN sets passwords on the Users page) |

PORTA cannot change a visit after check-in; a wrong entry is corrected by checking the visit out and in again. Every change and every door command in this table writes an audit row with the username (section 6).

## 9. FrontDESK UI (PORTA)

After login, PORTA sees the FrontDESK screen (`index.html`) and nothing else: the header, two tabs **Visitors** and **Residents**, and the footer. All lists update live over the WebSocket; there is no refresh button. Times are shown as `YYYY-MM-DD HH:mm`.

### Visual design (FrontDESK and Admin)

`assets/ui_mockup.html` shows all 16 views (1 login, 2-5 PORTA, 6-16 ADMIN) and is the approved layout and look; open it in a browser and follow it. It is a static picture with Hungarian sample texts and sample data. Where its texts, columns or sample values differ from sections 9 and 10 or from the user guide appendix, those win; for example the mockup leaves some labels in English and shows shortened dates, and it shows the Log page in Hungarian although the Log page is always English; view 9 shows the room as a text field, but it is a searchable dropdown of the room list; view 3 has no **Validity** tick box, but the dialog has one in front of the departure field.

The look is plain and utilitarian: flat panels, 1 px borders, no gradients, no animations, a shadow only under dialogs and drop-down menus, system font (`Segoe UI`, 13 px). The colours are CSS variables at the top of `css/app.css`:

| Use | Colour |
| --- | --- |
| Header bar, dialog title bar | `#26384D` |
| Primary: buttons, selected toggle, switch on, links, progress bar | `#1F5FA8` |
| Page background | `#F4F5F7` |
| Panels, tables, dialogs | `#FFFFFF` |
| Borders | `#CBD2D9` |
| Text | `#1F2933` |
| Online | `#2E7D32` |
| Download pending | `#B7791F` |
| Error: offline, denied events, delete button, error texts | `#C62828` |
| Red row background (overdue visit, denied event, failed log row, ban bar) | `#FDECEA` |
| Disabled: grey buttons, switched-off controller, hints | `#7B8794` |

Two neutral shades of the mockup are used as well: `#E4E7EB` (table header, empty progress bar, photo placeholder) and `#D6E4F5` (selected row).

### Header, user menu and footer (every page)

- Header bar: on the left only the logo, `img/logo-white.svg` (the KDNP logo of `favicon.svg` drawn in white), with no text. PORTA also has the **Control** button (below); ADMIN has no other header item.
- On the right a round icon with the letter **P** (PORTA) or **A** (ADMIN). A click opens the user menu with exactly two rows: **Language: EN / HU** and **Log out**. There is no password change, no Admin link and no link back to the FrontDESK.
- Footer bar on every page, the login page included: on the left the app name **KDNP Porta modul** and the version **v1.0**; on the right the live date and time `YYYY-MM-DD HH:mm:ss` of the PC, updated every second.
- Browser tab title “KDNP Porta modul”; tab icon `favicon.svg`.
- While COM1 is down, a red banner “COM1 unavailable” is shown under the header on every page, FrontDESK and Admin (from `com_ok` of the `controllers` message), because door commands cannot reach the gates then. There are no controller indicators in the header: the state of each controller is shown only on the Admin Controllers page (section 10).

### Login

Logo, username, password, **Log in**, and the footer. Wrong data: “Wrong username or password”. After login the user’s language is used; PORTA goes to the FrontDESK screen (Visitors tab), ADMIN to the Admin UI (Cards page). Opening the other role's page redirects to the user's own page.

### Control menu

The **Control** button in the header opens a drop-down with three groups. A click on a row acts at once (section 6, “Door and reader commands”, gives the frames); there is no confirmation dialog. The switches show the live door state from the `doors` message, not the last click.

| Group | Row | Kind | On click |
| --- | --- | --- | --- |
| Gate F | One-time open | Menu row with ▶ (not a button) | Opens both F doors once (about 1 s) |
| Gate F | Permanent open | Switch | On: holds both F doors open; off: back to normal. There is no separate close button. |
| Gate F | In reader disabled | Switch | Disables / enables the F gate IN reader |
| Gate F | Out reader disabled | Switch | Disables / enables the F gate OUT reader |
| Gate L | One-time open | Menu row with ▶ | Opens all L doors once |
| Gate L | Permanent open | Switch | On / off for all L doors |
| Gate L | In reader disabled | Switch | L gate IN reader |
| Gate L | Out reader disabled | Switch | L gate OUT reader |
| Key pickup | Reader disabled | Switch | Key pickup reader (no open rows for the key pickup) |

The rows of a controller that is switched off on the Admin Controllers page are grey and do nothing. The menu closes on a click outside it.

### Visitors tab

| Area | Content |
| --- | --- |
| Visitors (main area) | Button **New check-in** and a filter box (card code or name) above a table: card code, name, category, host (name and room), DAY or NIGHT, arrival, departure, note, and the row action **Check out**. A row whose departure has passed is red; a visit without an end shows “no end” in the departure column and never turns red. |
| Live events (bottom) | Last 50 events, newest first: time, reader, event text, card code, name. Codes 13, 14, 16, 37 and 41 in red. Unknown card: “Unknown card” and the RFID number. |

There is no doors panel on this screen; door commands are in the Control menu.

### Check-in dialog

**New check-in** opens one dialog. At the top, a two-state segmented toggle **VISITOR / WORKER** (VISITOR preselected); further down, clearly separated in its own labelled row, a second two-state segmented toggle **DAY / NIGHT** (DAY preselected). A segmented toggle is two adjacent buttons; the selected one is filled `#1F5FA8`. With WORKER the host field and the DAY / NIGHT toggle are hidden.

| Field | VISITOR | WORKER | Default and rules |
| --- | --- | --- | --- |
| Card | required | required | Dropdown of free TEMPORARY cards by card code (`v_free_cards`) |
| Name | required | required | Visitor or worker name, max 60 characters |
| Host | required | - | Host picker, below |
| Visit type | required | - | DAY / NIGHT toggle, DAY preselected |
| Arrival | required | required | Date and time when the dialog opened, editable |
| Validity | optional | optional | Tick box **Validity**, ticked by default, with the departure field next to it: arrival + 1 day, same time, editable, must be after arrival; its date is the last day the card works. Unticked: the departure field is disabled and the visit has no end (`departure` = null): the card works until **Check out**, for example a card given out for several occasions. |
| Note | optional | optional | Max 200 characters |

**Save** sends the check-in; the dialog closes and the visit appears in the list. If the card was taken meanwhile: message “Card no longer free” and the dropdown reloads. **Cancel** closes the dialog.

### Host picker

- One dropdown that opens the full resident list (sorted by name) and filters as PORTA types part of a name or room.
- Each entry: name · room · “n visits / 30 days” (VISITOR check-ins with this host in the last 30 days) · “Now: d day, n night” (open visits with this host).
- A resident with an active visitor ban shows a red badge “No visitors until YYYY-MM-DD”. After choosing such a resident, a red bar under the field shows “No visitors until {date}: {reason}”.
- When the chosen resident already has 3 open DAY visits and DAY is chosen, or 1 open NIGHT visit and NIGHT is chosen, a red bar under the field shows “Limit reached: max 3 day and 1 night guest cards”. It is re-checked when DAY / NIGHT changes.
- The warnings never block; **Save** works as usual.

### Check-out

**Check out** asks “Check out {name}, card {code}?”. On **Yes** the visit gets `out_at` and `out_by`; the card is free in the dropdown at once.

### Residents tab

- Two counters above the list: **F side inside: n** and **L side inside: m** (section 7, “Inside counters”; totals only). They change with every entry and exit event. There are no other statistics in v1.
- Search box (name, room or card code) and a table: photo thumbnail, name, room, card code, ban badge with end date. There is no location column. Sorted by name, 50 rows per page in the browser.
- A click on a row selects it and shows a panel below the list: large photo, name, room, card code, “Now: d day, n night”, and the button **Ban visitors**. Nothing else can be edited here.
- **Ban visitors** dialog, title “Ban visitors – {name} ({room})”: end date (default today + 1 month, editable, today or later), reason (required, max 200 characters), the hint “The ban cannot be lifted; it ends by itself on the end date. A new ban overwrites the previous one.”, **Cancel**, **Save**. A ban is never lifted: it ends by itself after its end date.

## 10. Admin UI (ADMIN)

The Admin UI (`admin.html`) replaces Tiran1. ADMIN lands here after login. Layout as `assets/ui_mockup.html` views 6-16: the header of section 9 (logo and the **A** icon only), a left menu with seven pages (**Cards**, **Residents**, **Visits**, **Log**, **Controllers**, **Users**, **Settings**) and the footer. While any controller has `download_pending = 1`, every Admin page shows the banner “Changes not yet sent to the controllers” with the button **Send to controllers**, which opens the dialog of the Controllers page.

### Lists and dialogs (all pages)

- Lists show 50 rows per page, can be searched and sorted by column (the Residents list, about 800 rows, is loaded whole and paged in the browser).
- A click selects one row. The Cards, Residents and Users lists have a toolbar: **New**, **Edit**, **Delete** (Users: **New**, **Edit**, **Set password**; users are never deleted). **Edit**, **Delete**, **Set password** and **Go to holder** are grey and do nothing while no suitable row is selected. A double click on a row opens the same dialog as **Edit**.
- Creating and editing always happen in a separate modal dialog (title bar `#26384D`, **Cancel** and **Save** bottom right). **New** and **Edit** open the same dialog, empty or filled. A server error is shown inside the dialog, which stays open.
- Every delete asks for confirmation.

### Cards

- Toolbar: **New**, **Edit**, **Delete**, **Go to holder**, search box; **Import from Excel** under the list.
- Table: card code, RFID number (decimal / hex), type, access. There is no holder column.
- **Go to holder** is active only when the selected card belongs to a resident; it switches to the Residents page and selects that resident's row (on the page that contains it).
- Card dialog (“New card” / “Edit card”):

| Field | Rule |
| --- | --- |
| Card code | Required, 1-4 digits, stored with leading zeros; must not exist yet (`409 error.code_exists`) |
| RFID number | Required, decimal 1-16777215, must not exist yet (`409 error.card_exists`). Next to it the button **Read at: {reader} ▾**: the dropdown lists the 5 readers in use, Key pickup preselected; a click starts the card read at that reader (section 6, “Card enrollment”), ADMIN holds the card to that reader and the field fills itself. While the read runs, the button reads **Cancel**. |
| Type | PERMANENT or TEMPORARY. Cannot change while a resident or an open visit holds the card (`409 error.card_in_use`) |
| Access | ALL (default), F\_ONLY, L\_ONLY, NONE |

- Saving a new card, or a change of RFID number, type or access, sets “download pending” on all enabled controllers; a change of the code alone needs no download.
- **Delete**: blocked while a resident or an open visit holds the card (`409 error.card_in_use`, the message names the holder).

### Residents

- Toolbar: **New**, **Edit**, **Delete**, search box; **Import from Excel** under the list.
- Table: photo thumbnail, name, room, card code, visits in the last 30 days, guest cards now (“d day, n night”).
- Resident dialog (“New resident” / “Edit resident”): photo on the left (click to choose a JPEG or other image, scaled in the browser; **Remove photo** under it), then name (required, max 60), room (required; a searchable dropdown of the names in `rooms`, in file order, that filters as ADMIN types; no free text; there is no separate floor or place field), card code (picker of free PERMANENT cards, i.e. PERMANENT cards without a resident, plus the resident's own card and “none”), note (optional, max 200). The dialog has no ban fields: a visitor ban is set only by PORTA on the FrontDESK Residents tab. Resident changes are never written to the controllers and need no download.
- **Delete**: the card becomes free; events keep the name snapshot; visits keep the visitor name, and their host becomes empty.

### Visits

All visits with filters: date range of arrival, category (VISITOR, WORKER), open only, text (visitor name, host name, card code). Columns as on the Visitors tab plus check-in user, check-out time and user. Open visits have **Check out**.

### Log

The Log page is always in English, whatever the user's language: its title, column headers, filters, buttons, event texts and action names (section 13, “Languages”). One list of `v_log`, newest first, default range today: time, type (passage or action), action or event text, user, card code, RFID number, person, place (gate and reader, or controller), details; failed rows (denied passages, failed actions) in red. Filters: date range, type, action (including each event code), text (person, card code, RFID number, user, place). This is the only history of passages; there is no separate Events page. Answers questions like “who opened the F gate yesterday” or “when did card 0123 go in and out”.

### Controllers

- The only place where the state of each controller is shown (the “COM1 unavailable” banner of section 9 is shown on every page).
- Table per controller: name, address, state, time of the last good reply, controller clock and model from the last status read, download pending, **Enabled** switch. State, first that applies: grey “switched off” (`#7B8794`), red “offline”, amber “download pending”, green “online”.
- **Enabled** switch per controller (default on; asks for confirmation when switched off). Off sets `controllers.enabled = 0`: the controller is not polled, gets no check-in, check-out, anti-passback, clock or door writes, is not offered by **Send to controllers**, has no rows in `v_card_records`, and its Control menu rows are grey. The controller itself keeps working with the card table stored in it. On: it is polled again and marked download pending. Audit `CONTROLLER_ENABLE` / `CONTROLLER_DISABLE`.
- **Sync clocks now** (all enabled controllers).
- **Send to controllers** opens a dialog: the warning “Cards are refused at that controller for about 20 seconds while its card table is rewritten.”, one row per enabled controller with a tick box (ticked when download pending) and a progress bar, **Cancel** and **Start**. After **Start** the dialog stays open and shows per controller the progress (step n of 28, then card table percent) and the result (done, or the error text); **Cancel** then reads **Close** and only closes the dialog, the download goes on.

### Users

Table: username, name, role, language, active. **New**: username, name, role (PORTA preselected), initial password (min 8 characters). **Edit**: name, role, active (the username is shown, not editable). **Set password**: new password (min 8 characters); this is the only way to change a password, also for ADMIN's own. The last active ADMIN cannot be deactivated or changed to PORTA. Users are never deleted (the log keeps their name); they are deactivated.

### Settings

One form with every setting of section 13, "Settings list", each with its label, current value and valid range. **Save** sends the changed values; the server validates each one and refuses the whole save with `400 error.setting_invalid` (the key in `detail`) if any value is out of range. Each saved change writes `SETTINGS_CHANGE` with old and new value. The page also has **Backup now** and the list of backup files (name, size, date).

## 11. API and WebSocket

The UI uses a JSON REST API under `/api` and one WebSocket at `/ws`, both on `http://127.0.0.1:8080`, both requiring the login cookie (except `POST /api/login`). JSON field names are `snake_case`. Errors: `{"error": "<i18n key>", "detail": "<text>"}` with status 400 (validation), 401 (not logged in), 403 (role), 404, 409 (conflict) or 500. Lists with paging take `page` (from 1) and return `{"rows": [...], "total": n}` with 50 rows per page. Hardware actions return `202` as soon as they are queued; the result comes over the WebSocket. Date-times in JSON are local time `YYYY-MM-DD HH:MM` (stored with `:00` seconds), dates `YYYY-MM-DD`. Lists without paging are sorted as stated; open visits are sorted by arrival, newest first.

### Endpoints

Role PORTA means PORTA and ADMIN.

| Method and path | Role | Body / query | Result |
| --- | --- | --- | --- |
| `POST /api/login` | - | `username, password` | `id, name, role, lang`, sets the cookie (section 13, "Login session") |
| `POST /api/logout` | PORTA | - | 204 |
| `GET /api/me` | PORTA | - | `id, name, role, lang` |
| `PUT /api/me/lang` | PORTA | `lang` (`en`/`hu`) | 204 |
| `GET /api/visits/open` | PORTA | - | open visits: `id, category, card_id, card_code, name, host_id, host_name, host_room, visit_type, arrival, departure, note` |
| `POST /api/visits` | PORTA | `category, card_id, name, host_id, visit_type, arrival, departure, note` (`departure` null = no validity end) | 201 `id` |
| `POST /api/visits/{id}/checkout` | PORTA | - | 204 |
| `GET /api/visits` | ADMIN | `from, to, category, open, q, page` | paged visits incl. `in_by_name, out_at, out_by_name` |
| `GET /api/cards/free` | PORTA | - | `id, code` of `v_free_cards` |
| `GET /api/residents` | PORTA | - | `id, name, room, card_id, card_code, visits_30d, open_day, open_night, ban_until, ban_note, has_photo`, sorted by name, not paged; the browser filters and pages it; used by the host picker and both resident lists |
| `GET /api/residents/inside` | PORTA | - | `f, l`: the two inside counters from `v_inside_counts` (0 when the view has no row for that gate) |
| `GET /api/residents/{id}/photo` | PORTA | - | `image/jpeg` or 404 |
| `PUT /api/residents/{id}/ban` | PORTA | `until` (date), `note` (required) | 204; the only way to set `ban_until` and `ban_note` |
| `GET /api/rooms` | ADMIN | - | room names in `rooms.id` order |
| `POST /api/residents` | ADMIN | `name, room, card_id, note` (no ban fields) | 201 `id` |
| `PUT /api/residents/{id}` | ADMIN | `name, room, card_id, note` (no ban fields; the ban is kept) | 204 |
| `PUT /api/residents/{id}/photo` | ADMIN | raw JPEG body | 204 |
| `DELETE /api/residents/{id}/photo` | ADMIN | - | 204 |
| `DELETE /api/residents/{id}` | ADMIN | - | 204 |
| `GET /api/cards` | ADMIN | `q, page` | `id, code, number, type, access, resident_id` (the resident holding the card, or null; used by **Go to holder**) |
| `POST /api/cards` | ADMIN | `code, number, type, access` | 201 `id` |
| `PUT /api/cards/{id}` | ADMIN | `code, number, type, access` | 204; a change of `number`, `type` or `access` sets download pending; a type change of a held card gives 409 `error.card_in_use` |
| `DELETE /api/cards/{id}` | ADMIN | - | 204, or 409 `error.card_in_use` |
| `POST /api/enroll` | ADMIN | `reader_id` | 202, or 409 when one is running |
| `DELETE /api/enroll` | ADMIN | - | 202 (cancel) |
| `GET /api/doors` | PORTA | - | `gates`: per gate `controller_id` (1 = F, 2 = L), `enabled`, `held_open`; `readers`: per reader in use `reader_id`, `controller_id`, `enabled`, `disabled` |
| `POST /api/gates/{controller_id}/open` | PORTA | - | 202 (one-time open; `controller_id` 1 or 2, otherwise 404) |
| `PUT /api/gates/{controller_id}/hold` | PORTA | `on` (true/false) | 202 (permanent open on = func 02, off = func 03; 1 or 2, otherwise 404) |
| `PUT /api/readers/{reader_id}/disabled` | PORTA | `disabled` (true/false) | 202 (func 08 / 07 on that reader only) |
| `GET /api/events/recent` | PORTA | - | last 50 events |
| `GET /api/controllers` | ADMIN | - | `id, name, address, enabled, online, last_reply, clock, model, download_pending` |
| `PUT /api/controllers/{id}/enabled` | ADMIN | `enabled` (true/false) | 204 |
| `POST /api/controllers/sync-clock` | ADMIN | - | 202 |
| `POST /api/controllers/download` | ADMIN | `controller_ids` (list of enabled controllers; empty = all with download pending) | 202 |
| `POST /api/import/cards`, `/api/import/residents` | ADMIN | multipart `file` (.xlsx) | `inserted`, or 400/409 with the error key and `detail` = the Excel row number |
| `GET /api/users`, `POST /api/users`, `PUT /api/users/{id}` | ADMIN | `username, name, role, password` / `name, role, active` | list / 201 / 204 |
| `PUT /api/users/{id}/password` | ADMIN | `password` | 204 |
| `GET /api/settings`, `PUT /api/settings` | ADMIN | `{key: value, ...}` | all settings / 204, or 400 `error.setting_invalid` (section 13) |
| `POST /api/backup` | ADMIN | - | `file` |
| `GET /api/backups` | ADMIN | - | `name, size, time`, newest first |
| `GET /api/log` | ADMIN | `from, to` (dates, default today), `source` (`event` or `audit`, empty = both), `action`, `q`, `page` | paged `v_log` rows, newest first; `q` matches person, card code, RFID number, user and place |

Event rows (`GET /api/events/recent` and the WebSocket) have: `id, time, reader_id, reader_name, ctrl, reader, code, card_number, card_code, name`. The live list shows the reader as the i18n text `reader.{reader_id}`; `reader_name` (the database name) is used only when `reader_id` is null (unused reader).

### Error keys

Every error response uses one of these keys (each is also a key in `en.json` and `hu.json`); `detail` is plain data (a field name, a row number, a name), never a sentence.

| Status | Key | When |
| --- | --- | --- |
| 400 | `error.invalid` | A field is missing, too long or has a wrong format; `detail` = field name |
| 400 | `error.setting_invalid` | A setting value is out of range; `detail` = key |
| 400 | `error.import_room` | Excel resident row: `room` is not in the room list; `detail` = row |
| 400 | `error.import_card_code` | Excel resident row: `card_code` matches no PERMANENT card without a resident; `detail` = row |
| 400 | `error.photo_invalid` | Not a JPEG or larger than 150 KB |
| 400 | `error.password_short` | Initial or newly set password shorter than 8 characters |
| 401 | `error.login_failed` | Wrong username or password, or inactive user |
| 401 | `error.unauthorized` | No valid login cookie |
| 403 | `error.forbidden` | Role not allowed |
| 404 | `error.not_found` | Unknown id |
| 409 | `error.card_taken` | Check-in: card no longer free |
| 409 | `error.visit_closed` | Check-out of a visit that is already checked out |
| 409 | `error.card_in_use` | Card delete, or card type change, while held; `detail` = holder name |
| 409 | `error.controller_disabled` | Door or reader command for a controller that is switched off |
| 409 | `error.card_exists` / `error.code_exists` | RFID number or card code already exists (also in imports, `detail` = row) |
| 409 | `error.card_limit` | More than 3008 cards (also in imports) |
| 409 | `error.username_exists` | User create with an existing username |
| 409 | `error.last_admin` | Deactivating the last active ADMIN or changing it to PORTA |
| 409 | `error.enroll_running` | A card read is already running |
| 409 | `error.download_running` | A download is already queued or running |
| 500 | `error.database` | Database error; transaction rolled back |

WebSocket-only texts: `error.enroll_timeout`, `enroll.cancelled`, and the download error, which is the exception type (`timeout`, `protocol`, `port`) as key `error.hw_timeout`, `error.hw_protocol` or `error.hw_port`.

### WebSocket `/ws` (server to browser only)

On connect the server sends one `controllers` and one `doors` message with the current state. Every message is `{"type": "...", ...}`. If the connection closes, the browser reconnects every 5 s and then reloads the lists it shows.

| `type` | Content | Browser reaction |
| --- | --- | --- |
| `event` | one event row | prepend to the live list (keep 50); for code 1 or 2 reload the inside counters (`GET /api/residents/inside`) |
| `visits` | `changed` | reload open visits and free cards |
| `residents` | `changed` | reload resident lists |
| `cards` | `changed` | reload the Cards page |
| `doors` | same content as `GET /api/doors`; sent when a door state bit or a controller's Enabled switch changes | set the switches and grey rows of the Control menu |
| `controllers` | per controller `id, enabled, online, download_pending, last_reply`; `com_ok` | COM1 banner on every page; Admin: Controllers page state and the “not yet sent” banner |
| `download` | `controller_id, step, steps (28), percent (card table), done, error` (error key or null) | progress on the Controllers page |
| `enroll` | `card_number, existing_code`, or `error` | fill the RFID field, or show the message |

## 12. Excel import

The Cards and Residents pages each have **Import from Excel**: the server reads the first sheet of the `.xlsx` file with MiniExcel and inserts every row. There is no preview and no validation beyond the rules below.

| Import | Header row (first row, these names, any column order) | Row handling |
| --- | --- | --- |
| Cards | `code`, `rfid`, `type`, `access` | `code`: 1-4 digits, as text or number, stored as 4 digits with leading zeros added (Excel often drops them); `rfid` decimal 1-16777215; `type` PERMANENT or TEMPORARY; empty `access` = ALL |
| Residents | `name`, `room`, `card_code` | The 4-digit card code is the only link between a resident and a card. Empty `card_code` = no card. Otherwise the code (leading zeros optional) must match a PERMANENT card that has no resident (card codes are unique); if it does not, the import stops with `400 error.import_card_code` and the Excel row number. `room` must match a name in `rooms` after trimming spaces, ignoring upper / lower case; the name is stored as written in the room list. Otherwise the import stops with `400 error.import_room` and the Excel row number |

- Rows are read until the first row whose first column is empty.
- All rows go in one transaction. The first wrong row stops the import: nothing is saved and the page shows the error key of section 11 (`error.invalid`, `error.card_exists`, `error.code_exists`, `error.card_limit`, `error.import_room`, `error.import_card_code`) with the Excel row number (the header is row 1).
- A card import sets “download pending” on all controllers; a resident import needs no download.
- The result (“n rows imported”) and the file name are written to audit (IMPORT\_CARDS or IMPORT\_RESIDENTS).

## 13. Settings, languages, backup, logging

Runtime settings live in the `settings` table and are edited by ADMIN on the Admin Settings page (section 10). Only the listen URL, the database path and the log folder are in `appsettings.json`; everything else that is not in the settings list below is a fixed value. `appsettings.json` is the only configuration file, the same on every installation, and normally never changed.

```json
{
  "Urls": "http://127.0.0.1:8080",
  "Database": "C:\\ProgramData\\JantarAC\\jantar.db",
  "LogDir": "C:\\ProgramData\\JantarAC\\Logs"
}
```

### Settings list

This is the complete list of settings that ADMIN can change (Admin > Settings, section 10). The **Enabled** switch of each controller is on the Controllers page instead (column `controllers.enabled`, section 10). Each is one row of the `settings` table, stored as text. `PUT /api/settings` validates every value against the column "Valid values" and saves nothing if one value is invalid (`400 error.setting_invalid`, the key in `detail`). No setting changes anything that is sent on the wire: they only decide when and where the service does what sections 4-6 describe.

#### Settings (seeded by `sql/001_init.sql`)

| Key | Default | Meaning | Valid values | Takes effect |
| --- | --- | --- | --- | --- |
| `backup_time` | `02:30` | Time of the daily backup | `HH:MM`, 00:00-23:59 | At the next minute check |
| `log_level` | `3` | Technical log level (below) | `0`, `1`, `3` or `10` | At once |
| `log_keep_days` | `30` | Days the technical log files are kept | Integer 7-365 | After the next service start |

Only `log_keep_days` needs a service restart (it is applied at start); the other two work at once. Only ADMIN reads and writes the settings.

#### Fixed values (deliberately not settings)

| Value | Fixed at | Why not a setting |
| --- | --- | --- |
| Serial port | `COM1` | The bus is always on COM1 (`01_System_Setup.md` sets a USB adapter to COM1) |
| Reply timeout, OFFLINE after 3 failed requests, OFFLINE poll every 5 s, COM1 reopen every 10 s | 300 ms, 3, 5 s, 10 s | Legacy hardware timing (section 1: keep timing byte for byte) |
| Clock sync interval | 300 s | Legacy timing |
| Enrollment status read, enrollment timeout | every 400 ms, 30 s | Taken from the legacy enrollment |
| Status read for the door states | every 60 s | Only keeps the UI current |
| Default visit length, default ban length | 1 day, 1 month (both editable in their dialog) | Dialog defaults |
| App name and version in the footer | “KDNP Porta modul”, “v1.0” | Shown text; changes only with a new release |
| UI colours | The palette of section 9 | Approved design |
| Preselected reader of **Read at** in the card dialog | Key pickup (3/1); any reader in use can be chosen | Dialog default |
| Host visit count period | 30 days | Shown in the label “n visits / 30 days” |
| Open guest card limit per host | 3 DAY, 1 NIGHT | Warning only; fixed in the UI, no setting |
| Anti-passback: maximum age of an event that is still propagated | 60 s | Prevents a backlog after downtime from rewriting states |
| Check-in / check-out write order, card table chunk size, card limit | controllers 3, 2, 1; 96 bytes; 3008 | Protocol and controller memory |
| PORTA login session | never expires | The reception PC stays logged in across shifts and restarts |
| ADMIN login session | 12 h of inactivity (sliding) | ADMIN rights should not stay open on the shared reception PC |
| Live event list, page size, minimum password length, photo size | 50, 50 rows, 8 characters, 400 x 400 px / 150 KB / JPEG 0.85 | UI constants |
| Backup folder, backups kept | `C:\ProgramData\JantarAC\Backup`, 30 days | One PC, one place |
| Backup at start when the newest backup is older than | 24 h | Safety rule |
| Language of new users | `en` (column default of `users.lang`) | Each user switches it in the user menu (round icon in the header) |
| Listen address, database path, log folder | `appsettings.json` | Need a service restart and Windows administrator rights; normally never changed |
| Room list | `rooms.txt` (196 names), loaded once into `rooms` | Fixed for this site; no room editing in v1 |
| Controllers, readers, access levels and their groups | seed data | Fixed for this site; they must match the configuration downloaded from `hw/ctrl{c}.json` |

### Daily jobs

`DailyJobs` checks the clock once a minute and runs the backup (below, "Backup") once per day at `backup_time`. There is no other scheduled job; the controllers get a full download only when ADMIN presses **Send to controllers**.

### Login session

- Cookie authentication with sliding expiry: every request renews the cookie.
- PORTA: the session never expires (fixed): the cookie is persistent with the longest lifetime the browser keeps (400 days), renewed on every request, so the reception PC stays logged in across shifts, browser restarts and service restarts.
- ADMIN: always 12 hours of inactivity (fixed).
- **Log out** always ends the session at once.
- The cookie keys (ASP.NET Core Data Protection) are stored in `C:\ProgramData\JantarAC\Keys`, so sessions survive a service restart or update.
- On every request the server re-reads the user: a deactivated user, or a user whose role changed, is logged out at once (`401`).

### Languages

- Every visible text, including server error messages and event texts, is an i18n key; no literal text in HTML or JavaScript.
- Logs are English only and are never translated: the technical log files, the `audit` rows and the whole Admin Log page. The Log page always takes its texts from `en.json` (keys `log.*` for its labels and filters, `action.<CODE>` for action names, `event.<code>` for event texts), whatever the user's language; `log.*` and `action.*` keys exist only in `en.json`.
- Files `wwwroot/i18n/en.json` (complete) and `wwwroot/i18n/hu.json`. The Hungarian labels of the main screen elements are fixed in `03_User_Guide.md`, appendix "Hungarian labels"; `hu.json` uses exactly those words, and the English labels are the ones used in this document and the user guide. Texts that the appendix does not list (messages, error keys, setting labels) are translated by the developer into plain Hungarian. Flat keys grouped by prefix, for example `visit.checkin`, `visit.category.WORKER`, `control.hold`, `event.13`, `error.card_taken`; audit action names on the (English-only) Log page use `action.<CODE>` (for example `action.GATE_HOLD_ON` = “Permanent open on”), setting labels `setting.<key>`, reader and controller names on screen `reader.<id>` and `controller.<id>`. Values stored in the database (the reader, controller and user names in `audit`, `events` and `v_log`) are shown as stored.
- Each user has a language (`users.lang`), switched with EN / HU in the user menu of the header (section 9); new users start with `en`.
- Lookup: the user’s language, then English, then the key itself.
- A unit test fails if `hu.json` lacks a key that `en.json` has, except the English-only `log.*` and `action.*` keys.
- Dates are shown as `YYYY-MM-DD HH:mm` in both languages.

### Backup

- `DailyJobs` checks once a minute. At `backup_time` (02:30) it runs `VACUUM INTO 'C:\ProgramData\JantarAC\Backup\jantar_YYYYMMDD_HHmm.db'`, which makes a consistent copy while the service keeps working.
- Then `PRAGMA integrity_check` on the copy (must return `ok`), then delete `jantar_*.db` files in the backup folder older than 30 days.
- At startup, if the newest backup is older than 24 h, a backup runs at once.
- **Backup now** runs the same job; if the file name of that minute already exists it is replaced. A failure is logged and written to audit as `BACKUP_FAILED` (a red row on the Log page); a failed copy is deleted.
- Restore (manual, written in the installation guide): stop the service; copy the chosen backup over `jantar.db`; delete `jantar.db-wal` and `jantar.db-shm`; start the service.

### Logging

- Technical log files only; business actions go to the `audit` table. Serilog, one file per day `C:\ProgramData\JantarAC\Logs\service-YYYYMMDD.log`, kept `log_keep_days` days (30), applied at service start.
- The setting `log_level` (0, 1, 3 or 10; default 3) decides what is written, like the legacy `LogLevel`. Each level includes everything of the lower levels:

| Level | Adds |
| --- | --- |
| 0 | Start, stop, fatal errors |
| 1 | Errors and warnings: timeouts, protocol errors, verify failures, failed writes, COM1 opened or lost, controller online or offline |
| 3 (default) | Every command and write sent to a controller, one line each: controller, command, address, data bytes in hex, ACK or error, duration (for example `ctrl 3 WRITE 08211B 01 80 00 00 35 93 ACK 47 ms`); every event batch with its decoded events; start and end of each hardware job; full download steps. Polls that return no events are not logged |
| 10 | Everything, as the legacy level 10: the raw bytes of every frame on the wire, polls included, as sent (with `CC` stuffing) and as received, with byte timing |

- A change of `log_level` takes effect at once.

## 14. Installation scripts and service (to be built)

The developer delivers `install/install.ps1`, `install/uninstall.ps1` and the `init-admin` command-line mode of `JantarAC.Service.exe`. The target PC is Windows 11 Pro 64-bit; the service runs under LocalSystem and starts automatically at boot. The operating steps for the site are in `01_System_Setup.md`.

`install/install.ps1` (run as administrator) must:

1. Copy the published files (`dotnet publish -c Release -r win-x64 --self-contained`) to `C:\Program Files\JantarAC\`.
2. Create `C:\ProgramData\JantarAC\`, `...\Backup\`, `...\Logs\` and `...\Keys\`.
3. Ask for the first administrator's username, then run `JantarAC.Service.exe init-admin <username>`: asks for the password twice on the console (at least 8 characters, both equal, otherwise it asks again), creates the database (migration 1) if missing, fills `rooms` from `rooms.txt` (section 6, “Startup”), creates the ADMIN user with language `en`, exits with code 0. If the username already exists, it prints a message and exits with code 1, and `install.ps1` stops.
4. Register and start the service:

```text
sc.exe create JantarAC binPath= "C:\Program Files\JantarAC\JantarAC.Service.exe" start= auto DisplayName= "Jantar Access Control"
sc.exe failure JantarAC reset= 86400 actions= restart/60000/restart/60000/restart/60000
sc.exe start JantarAC
```
5. Create a desktop shortcut for all users: `"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe" --app=http://127.0.0.1:8080`, named "KDNP Porta modul". The Windows service keeps the name `JantarAC` and the display name "Jantar Access Control".

`install/uninstall.ps1` stops and deletes the service and removes `C:\Program Files\JantarAC\`; it leaves `C:\ProgramData\JantarAC` (database, backups, logs, cookie keys).

Update: stop the service, replace the program files, start the service; new SQL migrations run at start.

## 15. Legacy card export (manual, not built)

There is no migration tool. At cutover the site owner exports the card code and RFID number of every legacy card with `install/export_cards.sql` (shipped unchanged, run with `isql ... -i F:\export_cards.sql -o F:\cards_output.txt`), turns `F:\cards_output.txt` into the Excel files of section 12 by hand (adding `type`, `access` and the residents from the dormitory's own list) and loads them with the Excel import. Residents, open visits, events and visit history are not migrated; `TIRAN.GDB` is kept read-only as the archive. The steps are in `01_System_Setup.md`, section 6.

`install/export_cards.sql`, run with `-o F:\cards_output.txt`, writes `F:\cards_output.txt`: a header line `code;rfid`, then one line per card with the 4-digit code (leading zeros kept) and the decimal RFID number; cards with an empty or 0 RFID number are left out. The developer builds nothing for this section.

## 16. Acceptance tests

v1 is accepted when all automated tests pass and every on-site test below passes at the real readers.

### Automated

- **Driver:** the unit tests of section 5 (captured frames, replies, events, codecs, fake port).
- **Card table:** for a database with one resident card (ALL), one F\_ONLY card, one free visitor card and one visitor card with an open visit, the bytes built for each controller match section 3; the RFID order is ascending; chunks are 96 bytes with a shorter last chunk.
- **Full download:** with a fake port, the 28 steps of each `hw/ctrl{c}.json` are sent in order, `card_table` and `set_clock` are generated, and `download_pending` becomes 0; a timeout in step 10 leaves it at 1.
- **Events:** a fake controller returns 3 events; they are stored once, confirmed only after the commit; when the insert fails, the next poll returns the same events and they are stored then. An event with an impossible time is stored with the zero time and confirmed, and the event behind it is stored too; an entry with a button number in its code byte is stored as code 1 and propagated.
- **Anti-passback:** an entry event at controller 1 makes exactly the find, read and 1-byte write of section 6 at controller 2.
- **Check-in and check-out:** the writes go to controllers 3, 2, 1 with the exact 6 bytes (a check-in without departure writes `01 80 00 00 C7 9E` for an ALL card; `v_card_records` gives expiry 2099-12-30 for it); an offline controller is skipped and logged and the visit is still saved.
- **Door and reader commands:** with a fake port, Gate F one-time open sends exactly `05 02 80 40 00 02 01 01` then `05 02 80 40 00 02 02 01` to controller 1 and nothing else (no status read); Gate L one-time open sends doors 1, 2, 3, 4 of controller 2 in this order; Permanent open on / off send func `02` / `03` to the same doors; the L gate IN reader switch sends only `05 02 80 40 00 02 02 08` to controller 2 (off: `... 02 07`); the key pickup switch sends only `05 02 80 40 00 02 01 08` to controller 3; a command for a switched-off controller returns 409 `error.controller_disabled` and sends nothing; a door that does not answer gets the same payload 3 times and then the next door follows; each command writes one audit row.
- **Door state:** a poll reply with data `FC 00 01 00 00 01 00` from controller 1 sets relay and held open of door 1, shows the Gate F Permanent open switch as on in `GET /api/doors`, and sends exactly one `doors` message; the same reply again sends none.
- **Inside counters:** an entry at F makes `GET /api/residents/inside` return f = 1; a later exit at L of the same card gives f = 0, l = 0; a key pickup event changes nothing; a later entry at L gives l = 1.
- **Enrollment:** a fake status block with card `0A3EC8` at reader 1 returns 671432; a different reader is ignored; 30 s without a card returns the timeout; a second request while one runs returns 409.
- **API:** every ADMIN endpoint returns 403 for PORTA; check-in of a taken card returns 409; a VISITOR without host returns 400; a WORKER is stored with host and visit type null; `PUT /api/residents/{id}` leaves the ban unchanged; a ban ending yesterday returns 400; a type change of a card held by a resident returns 409 `error.card_in_use`; a code-only change of a card sets no download pending.
- **Open guest cards:** `GET /api/residents` returns `open_day` and `open_night` per host, counting only VISITOR visits that are not checked out; a checked-out visit, a WORKER visit and another host's visit are not counted.
- **Rooms:** the first start with an empty `rooms` table loads the 196 names of `rooms.txt` in file order (including `LMozgássérült` unchanged); a second start adds nothing; `POST /api/residents` with a room not in the list returns 400 `error.invalid`.
- **Excel import:** a resident row whose room is not in the list returns 400 `error.import_room` with its row number and saves nothing; `l601` is stored as `L601`; a resident row whose `card_code` matches no PERMANENT card without a resident returns 400 `error.import_card_code` with its row number and saves nothing; a card row with code `123` is stored as `0123`.
- **i18n:** `hu.json` has every key of `en.json` except `log.*` and `action.*`; the Log page shows English texts with the language set to `hu`.
- **Settings:** every key of section 13 accepts its default and its range limits and rejects a value just outside the range with `400 error.setting_invalid`; nothing is saved when one value is invalid.
- **Audit:** each action of section 6 writes exactly one `audit` row with user, card, person and place; `v_log` returns events and audit rows together, newest first.
- **Daily jobs:** the backup runs once at `backup_time` and not again that day.
- **Controller Enabled:** a disabled controller gets no frame at all (polling, writes, clock, download) and has no rows in `v_card_records`.
- **Log levels:** with a fake port, level 3 writes one line per write command and none per empty poll; level 10 writes the raw bytes of every frame.

### On site

- [ ] Resident card with ALL: entry and exit at F and L, key pickup; events show name, card code and reader.
- [ ] Anti-passback: entry at F, then entry at L is denied (event 14); exit at L, then entry works.
- [ ] Card with NONE is denied at every reader (event 13).
- [ ] Change a card to F\_ONLY, Send to controllers: F works, L is denied.
- [ ] VISITOR check-in: the card works at once at all readers.
- [ ] WORKER check-in without host works the same way.
- [ ] A visitor card after its departure date is denied (event 41, “Expired”).
- [ ] A visitor checked in with **Validity** unticked: the card works the next days too, the row never turns red, and the card is denied at once after check-out.
- [ ] Check-out: the card is denied at once and is back in the dropdown.
- [ ] Host picker filters by typed name and room, shows the 30-day count; a banned resident shows the red warning and the check-in still saves.
- [ ] PORTA sets a ban with a reason; the host picker shows the warning until the end date.
- [ ] Host picker shows “Now: d day, n night”; with 3 open DAY (or 1 open NIGHT) visits the red limit bar appears for that type and the check-in still saves; after a check-out the count goes down.
- [ ] Residents tab: a resident who enters at F raises “F side inside” by 1; after an exit at either gate it goes back.
- [ ] Read card in the card dialog at the key pickup reader fills the RFID number within 1 s; no card in 30 s gives the timeout message.
- [ ] Add a card, Send to controllers: the new card works and all other cards still work.
- [ ] Delete a card, Send to controllers: the card is denied.
- [ ] Excel import of 3 cards and 3 residents, then Send to controllers: the cards work and the residents show with their cards; a resident row with a room not in the list stops the import with its row number.
- [ ] The room dropdown of the resident dialog lists the 196 rooms and filters as you type.
- [ ] Control > Gate F > One-time open: both F turnstile directions release for about 1 s; the same for Gate L.
- [ ] Control > Gate F > Permanent open on: both F directions stay open; off: back to normal. The same for Gate L. The switch shows the real state after a page reload.
- [ ] **To verify on site (frame not in the legacy log):** each of the four gate reader switches (F in, F out, L in, L out) disables only its own reader: a card there gives event 37 while the other direction of the same gate still works; switched off, the reader works again. If a single-reader frame does not work, stop and report: the per-reader switches must then be changed (section 6).
- [ ] Key pickup reader disabled: a card gives event 37; switched off, it works again.
- [ ] Disconnect one controller from the bus: it shows offline on the Controllers page; a check-in still succeeds on the others and is logged; after reconnecting it comes back online.
- [ ] After a clock sync, each controller clock is within 2 s of the PC.
- [ ] Stop the service for 10 minutes, pass cards meanwhile, start it: all those events appear in history.
- [ ] Backup at the set time and with Backup now; the restore procedure works on a copy.
- [ ] PORTA sees only the Visitors and Residents tabs and the Control menu, with no edit controls except the ban button, and no controller state; the user menu has only the language and Log out.
- [ ] ADMIN lands on the Admin Cards page; the footer shows “KDNP Porta modul v1.0” and the running clock.
- [ ] Language switch EN / HU changes every visible text except the Log page, which stays English.
- [ ] Reboot the PC without logging in: the service runs and the readers’ events are collected.
- [ ] Log page: every action of this test run appears with user, card, person and place; every passage appears with name, card code and gate.
- [ ] With log level 10 the log file shows every byte sent and received; back at level 3 only commands and writes are logged.
- [ ] Switch one controller off: it shows grey on the Controllers page, its Control menu rows are grey, and Send to controllers does not offer it; switch it on: it is online and download pending.

## 17. Delivered files

Every input file exists once, at the repository path below (the first column is its original name); none of them contains personal data.

| File | Path in the repository | Content |
| --- | --- | --- |
| `00_Agent_Prompt.md` | `docs/dev/` | The task prompt for the developer agent |
| `01_System_Setup.md` | `docs/dev/` | Site setup, installation, cutover, on-site checks |
| `02_Development_Spec.md` | `docs/dev/` | This document |
| `03_User_Guide.md` | `docs/dev/` | Guide for reception and administrators; its appendix fixes the Hungarian labels |
| `04_Door_Control_Findings.md` | `docs/dev/` | Door and reader commands as captured in the legacy raw log of 18 Dec 2026; the evidence for section 6, “Door and reader commands” |
| `assets/ui_mockup.html` | `docs/dev/assets/` | The approved UI design, 16 views (sections 9 and 10); reference only, not served by the service |
| `assets/favicon-bce.svg` | `src/JantarAC.Service/wwwroot/favicon.svg` (unchanged) and `wwwroot/img/logo-white.svg` | The KDNP logo (black, 512 x 512). `logo-white.svg` is the same file with every `fill="black"` replaced by `fill="#FFFFFF"`, used in the header |
| `schema_v1.sql` | `src/JantarAC.Service/sql/001_init.sql` | Database schema and seed data (section 7) |
| `hw/ctrl1.json`, `hw/ctrl2.json`, `hw/ctrl3.json` | `src/JantarAC.Service/hw/` | The 28 full-download steps per controller, captured from the legacy download of 18 Dec 2026 (section 6) |
| `jantar_test_vectors.json` | `tests/Jantar.Driver.Tests/` | Captured requests with their exact bytes on the wire, replies, and event records with decoded values (section 5) |
| `install/rooms.txt` | `src/JantarAC.Service/rooms.txt` (copied to the publish output) | The 196 room names of the site, one per line, UTF-8, taken unchanged from the dormitory's list; loaded into `rooms` (section 6, “Startup”) |
| `install/export_cards.sql` | `install/` | The isql script that exports legacy card codes and RFID numbers to `F:\cards_output.txt` (section 15) |

Format of `hw/ctrl{c}.json`: `{"controller": c, "source": "<text>", "steps": [ ...28 steps... ]}`. Format of a step: `{"step": "clear" | "write" | "read", "payload": "03 03"}` with the payload as hex bytes separated by spaces, or `{"step": "card_table"}` / `{"step": "set_clock"}` without payload.

Format of `jantar_test_vectors.json`: `requests[]` with `hdr`, `addr`, `payload` (hex) and `wire` (exact bytes on COM1); `replies[]` with `request_payload`, `wire` (exact bytes received) and `data`; `events[]` with `controller`, `record` (8 bytes hex) and the decoded `month, day, hour, minute, second, reader, code, card` (year 2026).
