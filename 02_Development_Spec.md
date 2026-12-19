# Jantar access control v1 – development specification

Version 1.0 · 19 Dec 2026 · Companion files: `01_System_Setup.md`, `03_User_Guide.md`, `schema_v1.sql`, `hw/ctrl1-3.json`, `jantar_test_vectors.json`, `install/export_legacy.sql`

## 1. Scope, decisions, terms

v1 replaces the legacy programs TiranService, Tiran1 and FrontDesk and their Firebird database with one Windows service, one SQLite database and one browser UI. It drives the existing Jantar controllers on COM1 with exactly the frames the legacy system sends. Every hardware detail in this document was taken from level-10 logs of the legacy system (14 and 18 Dec 2026) and re-verified against them; nothing on the wire is guessed.

**Rules for the whole build:** keep what worked in the legacy system byte for byte (frames, order, timing, offline behaviour); build only the features listed here; prefer the simplest working solution; no feature, setting or table beyond this document.

### Features in v1

| Area | Feature |
| --- | --- |
| Controllers | Event polling, global anti-passback between the two gates, clock sync every 300 s, full download (configuration and card table) |
| Cards | Add (RFID number read at a reader or typed), delete, set access level, Excel import |
| Residents | Create, edit, delete, photo, link to a card, Excel import, visitor ban with reason |
| Visits | Check-in form (VISITOR or SERVICE), host picker with 30-day visit count and ban warning, active list, check-out |
| Doors | Momentary open per reader, emergency release of all doors, restore, disable and enable readers |
| Events | Live feed and searchable history |
| Platform | Two roles (ADMIN, PORTA), user management, business log of actions and passages (Log page), technical log files with levels 0-10, English UI with a Hungarian language file, daily backup, settings page |

### Not in v1

Temporary-card workflow of the legacy program (only visitor cards are used), macros, alarms, time and attendance, reports and printing (a later version), parking, CNS, special visitors, the legacy TCP port 6006, the card swallower function, controller 2 readers 3-4, controller 3 reader 9 (keyboard), names in the controller card records, data retention rules (all data is kept), migration of the legacy event and visit history.

### Fixed decisions

| Topic | Decision |
| --- | --- |
| Platform | Windows 11 Pro 64-bit, one PC, the UI runs in a browser on the same PC (`127.0.0.1`), one reception workstation |
| Database | SQLite in WAL mode, used only by the service, data kept forever |
| Hardware access | Only the `Jantar.Driver` module inside the service talks to COM1 |
| Controller offline during a write | Log it and continue with the other controllers; no retry, no message to PORTA (legacy behaviour) |
| Card add, delete, change | Card add, delete or access change marks all controllers “download pending”; ADMIN then sends the whole card table (legacy behaviour). Resident data is never written to the controllers; the card record holds no name (13 zero bytes) |
| Check-in, check-out | Written at once into the one card record on each controller (legacy behaviour) |
| Access level of new cards | ALL; F\_ONLY and L\_ONLY exist but are rarely used |
| Broken or lost card | Deleted (hard delete); there is no card status |
| Visitor ban | Only a warning to PORTA; never blocks a check-in |
| Business rules | Enforced by the API and UI, not by database triggers |
| Names in code | Short English identifiers everywhere; every UI text comes from an i18n key |

### Terms

| Term | Meaning |
| --- | --- |
| Controller | One Jantar unit on the RS-485 bus behind COM1, addressed 1, 2 or 3 |
| Reader | A card reader attached to a controller, numbered 1-4; reader n opens door n |
| RFID number | The 24-bit number the reader sends and the controller stores (`cards.number`), for example `F21080` = 15863936 |
| Card code | The 4-digit number printed on the card (`cards.code`); the only number operators see and type |
| Group | The access structure id stored in each card record; 1 = allowed, 2 = no access |
| Access level | ALL, F\_ONLY, L\_ONLY or NONE: which group a card gets on each controller |
| Full download | Rewriting all tables of a controller, including the whole card table |
| PORTA | Reception role; ADMIN = administrator role |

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
| `EventService` | service | Stores polled events, resolves card to person, triggers anti-passback, pushes events to the browser. |
| `CardService` | service | Check-in and check-out writes, enrollment, full download. |
| `DoorService` | service | Door and reader commands, status reads. |
| `ClockSync` | service | Queues a clock job every 300 s. |
| `BackupJob` | service | Daily SQLite backup at 02:30, deletes backups older than 30 days. |
| `Web` | service | REST API, one WebSocket, cookie login, static UI files. |
| `Import` | service | Excel import of cards and residents; one-time legacy migration command. |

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
| Logging | `Serilog` with a rolling daily file sink; the service's own technical log levels 0-10 (section 13) decide what is written. Business actions go to the \`audit\` table, not to files |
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
    Jobs/                       BackupJob
    Import/                     ExcelImport, LegacyImport
    sql/001_init.sql            = schema_v1.sql
    hw/ctrl1.json ctrl2.json ctrl3.json   legacy download blocks (section 6)
    wwwroot/                    index.html, login.html, css/app.css, js/*.js, i18n/en.json, i18n/hu.json
  tests/Jantar.Driver.Tests/    test vectors from jantar_test_vectors.json
  tests/JantarAC.Service.Tests/ fake controller (in-memory ISerialLink), database tests
  install/install.ps1, uninstall.ps1
```

The fake controller used in tests implements the same `ISerialLink` interface as the real port (section 5); no separate simulator program is built.

## 3. Site hardware, access levels, card states, event codes

Three controllers on one RS-485 bus behind COM1 serve five readers in use: two gates (F and L) with one entry and one exit reader each, and the key pickup reader. The two gate controllers are different models of the same Jantar family (2 and 4 reader inputs); they speak the same protocol and are handled identically.

### Controllers

| Address | Model (from status block) | Name in v1 | Global anti-passback | Doors addressed by emergency commands |
| --- | --- | --- | --- | --- |
| 1 | Populus 2, `POP7`, firmware 6.12 | F gate | yes | 1, 2 |
| 2 | Populus 4, `POP7` | L gate | yes | 1, 2, 3, 4 |
| 3 | Regis NT, `REG7` | Key pickup | no | 1 |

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
| TEMPORARY card after check-out | `[group of NONE] 80 00 00 C7 9E` (date 2099-12-30) | unchanged | check-out |

Flag `80` switches on the expiry check: the controller admits the card until the end of the stored date. The controller checks only the date, not the time.

### Event codes

| Code | Meaning | i18n key | English text | Hungarian text |
| --- | --- | --- | --- | --- |
| 1 | Entry granted | `event.1` | Entry | Bejárat |
| 2 | Exit granted | `event.2` | Exit | Kijárat |
| 3 | Pass granted (key pickup) | `event.3` | Pass | Áthaladás |
| 13 | Denied: no access or expired | `event.13` | Denied | Elutasítva |
| 14 | Denied: anti-passback (path error) | `event.14` | Path error | Útvonal hiba |
| 37 | Denied: reader disabled | `event.37` | Reader disabled | Olvasó tiltva |
| any other | Stored raw | `event.other` | Event {code} | Esemény {code} |

Codes 1, 2, 3, 13, 14 and 37 are the only codes in the captured logs; 13, 14 and 37 are shown in red.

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

### Event polling

- Each controller has a `flags` byte, starting at `0x20`.
- Request payload: `07 ((flags AND 0x30) OR 0x40)`.
- Reply: ACK, or data of 7 + 8n bytes (n = 1-8). The 7 header bytes were always `FC 00 00 00 00 00 00` and are ignored.
- After a data reply with n ≥ 1 has been stored: `flags = (flags AND 0xDF) XOR 0x10`. This tells the controller the batch arrived; without it the next poll returns the same events.
- After an ACK or n = 0: `flags = 0x20`.
- Captured flag sequence: `60, 50, 40, 60`.

Event record (8 bytes): bytes 0-3 packed time with reader, byte 4 event code, bytes 5-7 RFID number big-endian.

### Function register

Write `05 02 80 40 00 02 [door] [func]`; door = reader number.

| func | Action | Effect seen in the status block |
| --- | --- | --- |
| `01` | Momentary open | relay bit on about 1 s (about 3 s on controller 3), then off by itself |
| `02` | Open and hold (emergency release) | relay bit and latch bit on |
| `03` | Back to normal | relay and latch bits off |
| `07` | Enable reader | disabled bit off |
| `08` | Disable reader | disabled bit on; a card at that reader gives event 37 |
| `0F` (door 1) | Activate after a full download | - |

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

public sealed record EventRecord(DateTime Time, int Reader, int Code, int Rfid);
public sealed record EventBatch(IReadOnlyList<EventRecord> Events);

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

// level 1 = errors, 3 = commands and writes, 6 = all non-empty frames, 8 = all frames, 10 = raw wire bytes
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
| Trace | When `log` is set, the driver reports each request and reply with a level (section 13): writes and commands at 3 (controller, command, address, data hex, ACK or error, duration), every frame with data at 6, every poll frame at 8, the raw bytes as sent and received (with stuffing) and timing at 10. The service passes on only messages at or below the setting `log_level`. |
| Time | `SetClock` uses `DayOfWeek` (Sunday = 0); `PackedTime.Decode` applies the year rule of section 4 with `now` |

### Unit tests (tests/Jantar.Driver.Tests)

- Every request in `jantar_test_vectors.json` encodes to its `wire` bytes, including the 7 frames that need `CC` stuffing.
- Every reply in the file parses to its `data` bytes.
- Every event record decodes to its listed month, day, hour, minute, second, reader, code and card.
- `ExpiryCodec`: `35 93` ↔ 2026-12-19 and `C7 9E` ↔ 2099-12-30.
- `CardRecord: RFID F21080, group 1, expiry 2026-12-19 gives F2 10 80 01 80 00 00 35 93 00 00 and 13 zero bytes`.
- A fake `ISerialLink` covers: ACK, data reply, timeout, wrong checksum, wrong `hdr`, and the event flag sequence `60, 50, 40, 60`.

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
2. Start the web server (the UI works even when COM1 does not).
3. Open COM1 (setting `serial_port`).
4. Queue: clock sync of all controllers, then a status read of each.
5. Polling starts when the queue is empty.

### Event processing

1. `GetEvents(c)`. No events: next controller.
2. For each event: look up the card by RFID number; the resident holding it; the open visit on it (`out_at IS NULL`). Snapshot the card code and the person’s name (resident name or visitor name).
3. Insert all events of the reply in one transaction with `INSERT OR IGNORE` (the unique key drops repeats).
4. After the commit: `ConfirmEvents(c)`. If the insert failed, do not confirm: the controller sends the same events again on the next poll, so no event is lost.
5. Push each newly inserted event to the browser (`event` message).
6. Anti-passback: for each new event with code 1 or 2 from a controller with `apb = 1`, whose time is at most 60 s before the server time, queue an anti-passback job. Older events (a backlog after downtime) are stored but not propagated.

### Anti-passback job

State = 1 after an entry (code 1), 2 after an exit (code 2). For every other enabled controller with `apb = 1` (controller 1 ↔ controller 2):

1. `FindCard(c, rfid)`; not found: skip.
2. `ReadMemory(c, addr, 5)`; bytes 0-2 must equal the RFID number, otherwise log and skip.
3. `WriteMemory(c, addr + 4, [(byte4 AND 0xFC) OR state])`.

Any failure is logged; no retry.

### Clock sync

Every `clock_sync_s` seconds (300) and at startup: `SetClock(c, DateTime.Now)` for each enabled controller. A failure is logged only. A status read of all controllers is queued every 60 s at the same priority, to keep the door state in the UI current.

### Check-in

1. API (one transaction): the card must be TEMPORARY with no open visit, otherwise `409 error.card_taken`; insert the visit; commit.
2. Queue the check-in job and answer `201` to the browser (the visit appears at once).
3. Job, for controllers 3, 2, 1 (the legacy order), each enabled:
   1. `FindCard(c, rfid)`; not found: log `card not on controller`, continue with the next controller.
   2. `ReadMemory(c, addr, 5)`; bytes 0-2 must equal the RFID number.
   3. `WriteMemory(c, addr + 3, [group, 0x80, 0x00, 0x00, exp_hi, exp_lo])`: group = the card’s access level on this controller (ALL = 1 for every new card); expiry = date part of `departure`.
   4. `ReadMemory(c, addr + 3, 6)` must equal the 6 bytes written; otherwise log `verify failed`.
   5. Any exception: log, audit HW\_WRITE\_FAILED (card, controller, error), continue with the next controller. PORTA gets no message (legacy behaviour).

### Check-out

API sets `out_at` and `out_by` and commits, then queues a job with the same steps, writing `[group of NONE, 0x80, 0x00, 0x00, 0xC7, 0x9E]`.

### Card add, delete and change

Adding a card, deleting a card and changing a card’s access level only change the database and set `download_pending = 1` on all enabled controllers. Nothing is written to the controllers until ADMIN starts the full download (legacy behaviour: the whole table is rewritten, with one row more, one row less or one row changed).

### Card enrollment (reading a new card’s RFID number at a reader)

This is how Tiran1 read a card on 18 Dec 2026 at 16:53:55 (controller 3, reader 1, card `0A3EC8`), and the service went on polling events meanwhile.

1. ADMIN picks a reader (default: setting `enroll_reader` = `3/1`, the key pickup reader) and presses **Read card**.
2. Job: `ClearLastCard(c)`.
3. Every 400 ms, for at most 30 s, a short job: `ReadStatus(c)`. When `LastCardRfid` is not 0 and `LastCardReader` equals the chosen reader: `ClearLastCard(c)`, stop, send the RFID number to the browser (`enroll` message).
4. After 30 s without a card, or on **Cancel**: `ClearLastCard(c)`, send `enroll` with `error.enroll_timeout` or `cancelled`.
5. If the RFID number already exists in `cards`, the browser shows “Card already registered, code ####” and does not fill the field.

Only one enrollment runs at a time; a second request gets `409`. Holding the card to the reader also produces a normal access event, which is stored as usual.

### Full download

Started by ADMIN (**Send to controllers**) for all controllers with `download_pending = 1`, or for one chosen controller. Controllers are handled one after the other; each controller is one job, so other jobs run between controllers.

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

| UI action | Driver calls |
| --- | --- |
| Open (one reader) | `ExecuteFunction(c, reader, Pulse)` |
| Emergency release | `ExecuteFunction(..., HoldOpen)` on controller 1 doors 1-2, controller 2 doors 1-4, controller 3 door 1 |
| Restore | `Normal` on the same doors |
| Disable readers (all, or one controller) | `DisableReader` on the same doors (of that controller) |
| Enable readers (all, or one controller) | `EnableReader` on the same doors (of that controller) |

After each command: `ReadStatus` of the controllers involved, then a `doors` message with, per reader in use, relay on, held open and disabled. A failure on one door is logged and the others still run.

### Failure summary

| Failure | Result |
| --- | --- |
| No reply, bad reply | Exception from the driver; 3 in a row make the controller OFFLINE; polled every 5 s until it answers |
| Write job hits an OFFLINE controller | The job still tries once; the failure is logged; no retry, no PORTA message |
| COM1 lost | All OFFLINE, reopen every 10 s, red COM1 banner in the UI header |
| Database error in an API call | Transaction rolled back, HTTP 500 with `error.database`, logged |
| Database error while storing events | Events not confirmed, read again on the next poll |
| Service process ends | Windows restarts it after 1 minute (service recovery, section 14) |

### Audit actions

Every user action and every business-relevant service action writes one `audit` row: time, user (id and name; empty for the service), action code, card code and RFID number when a card is involved, person name, place (reader, gate or controller name), details, ok. Passages are not copied into `audit`: they are the `events` rows, and the Log page shows both through the view `v_log`.

| Action code | Written when | Card / person / place / details |
| --- | --- | --- |
| `LOGIN`, `LOGIN_FAILED` | login attempt | details = username |
| `VISIT_CHECKIN`, `VISIT_CHECKOUT` | check-in, check-out | card, visitor name, details = category, host, departure |
| `HW_WRITE_FAILED` | a check-in, check-out or anti-passback write failed on a controller | card, place = controller, details = error |
| `DOOR_OPEN` | Open on one reader | place = reader |
| `DOOR_RELEASE`, `DOOR_RESTORE` | emergency release, restore | place = all doors |
| `READERS_DISABLE`, `READERS_ENABLE` | disable or enable readers | place = all or the controller |
| `CARD_READ` | enrollment returned a card or timed out | card, place = reader, ok = 0 on timeout |
| `CARD_ADD`, `CARD_DELETE`, `CARD_ACCESS`, `CARD_EDIT` | card changes | card, details = old -> new |
| `RESIDENT_ADD`, `RESIDENT_EDIT`, `RESIDENT_DELETE`, `RESIDENT_PHOTO` | resident changes | person, card, details = changed fields |
| `BAN_SET`, `BAN_LIFT` | visitor ban | person, details = end date and reason |
| `IMPORT_CARDS`, `IMPORT_RESIDENTS` | Excel import | details = file name, rows |
| `DOWNLOAD_START`, `DOWNLOAD_DONE`, `DOWNLOAD_FAILED` | full download | place = controller, details = cards written or error |
| `CLOCK_SYNC` | manual Sync clocks now | - |
| `CONTROLLER_OFFLINE`, `CONTROLLER_ONLINE`, `COM_LOST`, `COM_OPEN` | hardware state changes | place = controller or COM port |
| `USER_ADD`, `USER_EDIT`, `PASSWORD_CHANGE`, `SETTINGS_CHANGE` | administration | details = changed fields (never passwords) |
| `BACKUP_DONE`, `BACKUP_FAILED` | backup | details = file or error |

## 7. Database

The SQLite file `C:\ProgramData\JantarAC\jantar.db` has 10 tables and 3 views. Cards hold only card data; residents and visits point at cards; events keep raw hardware values and a snapshot of code and name, so history stays readable after deletes. The database enforces types, unique RFID numbers and foreign keys; all other rules are in the API.

### Tables

| Table | Holds | Relations |
| --- | --- | --- |
| `cards` | RFID number (unique), 4-digit code, type PERMANENT or TEMPORARY, access level | - |
| `residents` | name, room, photo, note, visitor ban end date and reason | `card_id` → cards, at most one resident per card; set to NULL when the card is deleted |
| `visits` | category VISITOR or SERVICE, visitor name, DAY or NIGHT, arrival, departure, note, who checked in and out, check-out time | `card_id` → cards, `host_id` → residents, `in_by` and `out_by` → users; all set to NULL when the target is deleted |
| `access_levels`, `access_groups` | the 4 access levels and their group per controller | seed data |
| `controllers`, `readers` | 3 controllers, 5 readers | seed data |
| `events` | controller time, controller, reader, code, RFID number, card code and name snapshot | → cards, residents, visits, set to NULL on delete |
| `users` | username, name, password hash, role, language, active | - |
| `settings` | key and value | seed data |

Also: `audit` holds the business log of user and service actions (section 6, Audit actions) with user, card, person and place as snapshots; the view `v_log` lists `events` (passages) and `audit` (actions) together for the Admin Log page. Residents are linked to cards only through `residents.card_id`; no resident data is ever written to a controller.

### Rules enforced by the API

| Rule | How |
| --- | --- |
| A resident gets a PERMANENT card, a visit a TEMPORARY card | The pickers only list that type |
| One open visit per card | The dropdown lists `v_free_cards`; check-in re-checks inside its transaction and returns `409 error.card_taken` |
| VISITOR needs a host and DAY or NIGHT; SERVICE has neither | Form and API validation, `400` |
| Departure after arrival | Form and API validation, `400` |
| A card held by a resident or an open visit cannot be deleted | `409 error.card_in_use` with the holder’s name |
| At most 3008 cards | `409 error.card_limit` |
| Visitor ban | Only shown as a warning; never blocks |

### Values used in the code

| Item | Rule |
| --- | --- |
| Times | Server local time as text `YYYY-MM-DD HH:MM:SS`; dates as `YYYY-MM-DD` |
| Hardware expiry date | `date(departure)` |
| Card code | Text of 4 digits, shown with leading zeros |
| Ban active | `ban_until IS NOT NULL AND ban_until >= date('now','localtime')` |
| Visits in the last 30 days | `COUNT(*) FROM visits WHERE host_id = ? AND category = 'VISITOR' AND arrival >= datetime('now','localtime','-30 days')`, days from setting `host_stats_days` |

### DDL (`sql/001_init.sql`, same statements as `schema_v1.sql`)

```sql
PRAGMA journal_mode = WAL;
PRAGMA foreign_keys = ON;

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

CREATE TABLE cards (
    id          INTEGER PRIMARY KEY,
    number      INTEGER NOT NULL UNIQUE CHECK (number BETWEEN 1 AND 16777215),  -- RFID number
    code        TEXT,                                 -- 4-digit code printed on the card
    type        TEXT    NOT NULL CHECK (type IN ('PERMANENT','TEMPORARY')),
    access      TEXT    NOT NULL DEFAULT 'ALL' REFERENCES access_levels(code),
    created_at  TEXT    NOT NULL DEFAULT (datetime('now','localtime'))
);

CREATE TABLE residents (
    id          INTEGER PRIMARY KEY,
    name        TEXT    NOT NULL,
    room        TEXT    NOT NULL,
    card_id     INTEGER UNIQUE REFERENCES cards(id) ON DELETE SET NULL,
    photo       BLOB,                                 -- JPEG, max 400 x 400 px, <= 150 KB
    note        TEXT,
    ban_until   TEXT,                                 -- date; no visitors until then (warning only)
    ban_note    TEXT,
    created_at  TEXT    NOT NULL DEFAULT (datetime('now','localtime')),
    updated_at  TEXT    NOT NULL DEFAULT (datetime('now','localtime'))
);
CREATE INDEX ix_residents_room ON residents(room);
CREATE INDEX ix_residents_name ON residents(name);

CREATE TABLE visits (
    id           INTEGER PRIMARY KEY,
    category     TEXT    NOT NULL CHECK (category IN ('VISITOR','SERVICE')),
    card_id      INTEGER REFERENCES cards(id) ON DELETE SET NULL,
    name         TEXT    NOT NULL,                    -- visitor or service worker
    host_id      INTEGER REFERENCES residents(id) ON DELETE SET NULL,   -- VISITOR only
    visit_type   TEXT    CHECK (visit_type IN ('DAY','NIGHT')),         -- VISITOR only
    arrival      TEXT    NOT NULL,
    departure    TEXT    NOT NULL,                    -- validity end; its date goes to the controllers
    note         TEXT,
    in_by        INTEGER REFERENCES users(id) ON DELETE SET NULL,
    out_at       TEXT,                                -- NULL = card still out
    out_by       INTEGER REFERENCES users(id) ON DELETE SET NULL
);
CREATE INDEX ix_visits_open    ON visits(card_id) WHERE out_at IS NULL;
CREATE INDEX ix_visits_arrival ON visits(arrival);
CREATE INDEX ix_visits_host    ON visits(host_id, arrival);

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
    card_code    TEXT,                                -- snapshot at ingest
    name         TEXT,                                -- snapshot at ingest
    UNIQUE (ctrl, time, reader, code, card_number)
);
CREATE INDEX ix_events_time     ON events(time);
CREATE INDEX ix_events_card     ON events(card_number, time);
CREATE INDEX ix_events_resident ON events(resident_id, time);
CREATE INDEX ix_events_visit    ON events(visit_id);

CREATE TABLE audit (
    id           INTEGER PRIMARY KEY,
    time         TEXT    NOT NULL DEFAULT (datetime('now','localtime')),
    user_id      INTEGER REFERENCES users(id) ON DELETE SET NULL,   -- NULL = the service itself
    user_name    TEXT,                                -- snapshot
    action       TEXT    NOT NULL,                    -- action code (section 6)
    card_code    TEXT,
    card_number  INTEGER,
    person       TEXT,                                -- resident or visitor name snapshot
    place        TEXT,                                -- reader, gate or controller name
    details      TEXT,
    ok           INTEGER NOT NULL DEFAULT 1 CHECK (ok IN (0,1))
);
CREATE INDEX ix_audit_time ON audit(time);

CREATE TABLE settings (
    key    TEXT PRIMARY KEY,
    value  TEXT NOT NULL
);

CREATE TRIGGER trg_residents_updated AFTER UPDATE ON residents
BEGIN UPDATE residents SET updated_at = datetime('now','localtime') WHERE id = NEW.id; END;

-- FrontDESK card dropdown
CREATE VIEW v_free_cards AS
SELECT c.id, c.code, c.number FROM cards c
WHERE c.type = 'TEMPORARY'
  AND NOT EXISTS (SELECT 1 FROM visits v WHERE v.card_id = c.id AND v.out_at IS NULL)
ORDER BY c.code, c.number;

-- One row per card and controller: the values for the card table of a full download
CREATE VIEW v_card_records AS
SELECT c.number, ctl.address AS ctrl,
       CASE WHEN c.type = 'PERMANENT' OR v.id IS NOT NULL THEN g.group_no ELSE n.group_no END AS group_no,
       CASE WHEN v.id IS NOT NULL THEN 128 ELSE 0 END AS flags,
       CASE WHEN v.id IS NOT NULL THEN date(v.departure) END AS expiry
FROM cards c
CROSS JOIN controllers ctl
JOIN access_groups g ON g.access = c.access AND g.controller_id = ctl.id
JOIN access_groups n ON n.access = 'NONE'   AND n.controller_id = ctl.id
LEFT JOIN visits v    ON v.card_id = c.id AND v.out_at IS NULL
WHERE ctl.enabled = 1;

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

-- Seed data
INSERT INTO controllers (id, address, name, apb) VALUES
 (1, 1, 'F gate', 1), (2, 2, 'L gate', 1), (3, 3, 'Key pickup', 0);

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
 ('serial_port',      'COM1'),
 ('clock_sync_s',     '300'),
 ('backup_time',      '02:30'),
 ('backup_keep_days', '30'),
 ('backup_dir',       'C:\ProgramData\JantarAC\Backup'),
 ('visit_days',       '1'),
 ('ban_months',       '1'),
 ('host_stats_days',  '30'),
 ('enroll_reader',    '3/1'),
 ('log_level',        '3');

PRAGMA user_version = 1;
```

## 8. Roles and permissions

There are two roles. PORTA works only in the FrontDESK screen; ADMIN can do everything, including all former Tiran1 functions. The server checks the role on every API call (`403` otherwise); hiding buttons in the UI is not enough.

| Function | PORTA | ADMIN |
| --- | --- | --- |
| Check in a visitor or service worker | yes | yes |
| Check out a visit | yes | yes |
| See active visits | yes | yes |
| See residents (list, search, photo) | yes, read only | yes |
| Set or lift a resident’s visitor ban (reason required) | yes | yes |
| Create, edit, delete residents; photo; link a card; Excel import | no | yes |
| Open one door | yes | yes |
| Emergency release, restore | yes | yes |
| Disable or enable readers | yes | yes |
| Live event feed (last 50) | yes | yes |
| Event and visit history search | no | yes |
| Add (with card reading), delete cards; change card access; Excel import | no | yes |
| Send to controllers (full download), sync clocks | no | yes |
| Controllers page | no (header indicators only) | yes |
| Users, settings, backup, Log page (actions and passages) | no | yes |
| Change own language and own password | yes | yes |

PORTA cannot change a visit after check-in; a wrong entry is corrected by checking the visit out and in again. Emergency release and disabling readers ask for confirmation in a dialog. Every action in this table writes an audit row with the username (section 6).

## 9. FrontDESK UI (PORTA)

After login, PORTA sees one screen with two tabs, **Reception** and **Residents**, and nothing else; ADMIN sees the same screen plus an **Admin** link. All lists update live over the WebSocket; there is no refresh button. Times are shown as `YYYY-MM-DD HH:mm`.

### Login

Username, password, **Log in**. Wrong data: “Wrong username or password”. After login the user’s language is used.

### Header (every page)

App name · three controller indicators F, L, Key (green = online, red = offline, amber = download pending) · red banner “COM1 unavailable” when the port is down · language switch EN / HU · user name with **Change password** · **Log out**.

### Reception tab

| Area | Content |
| --- | --- |
| Active visits (main area) | Table: card code, name, category, host (name and room), DAY or NIGHT, arrival, departure, note. A row whose departure has passed is red. Filter box: card code or name. Row button **Check out**. Button **New check-in** above the table. |
| Doors panel (right) | One row per reader in use: name, state (normal / held open / reader disabled), button **Open**. Below: **Emergency release**, **Restore**, **Disable readers**, **Enable readers** (all doors). |
| Live events (bottom) | Last 50 events, newest first: time, reader name, event text, card code, name. Codes 13, 14 and 37 in red. Unknown card: “Unknown card” and the RFID number. |

### Check-in dialog

Step 1: two large buttons, **VISITOR** and **SERVICE**. Step 2 shows the fields for that choice.

| Field | VISITOR | SERVICE | Default and rules |
| --- | --- | --- | --- |
| Card | required | required | Dropdown of free TEMPORARY cards by card code (`v_free_cards`) |
| Name | required | required | Visitor or service worker name, max 60 characters |
| Host | required | - | Host picker, below |
| Visit type | required | - | DAY or NIGHT, DAY preselected |
| Arrival | required | required | Date and time when the dialog opened, editable |
| Departure | required | required | Arrival + `visit_days` days (1), same time, editable; must be after arrival. Its date is the last day the card works. |
| Note | optional | optional | Max 200 characters |

**Save** sends the check-in; the dialog closes and the visit appears in the list. If the card was taken meanwhile: message “Card no longer free” and the dropdown reloads.

### Host picker

- One dropdown that opens the full resident list (sorted by name) and filters as PORTA types part of a name or room number.
- Each entry: name · room · “n visits / 30 days” (VISITOR check-ins with this host in the last `host_stats_days` days).
- A resident with an active visitor ban shows a red badge “No visitors until YYYY-MM-DD”. After choosing such a resident, a red bar under the field shows the end date and the reason.
- The warning never blocks; **Save** works as usual.

### Check-out

**Check out** asks “Check out {name}, card {code}?”. On **Yes** the visit gets `out_at` and `out_by`; the card is free in the dropdown at once.

### Residents tab

- Search box (name, room or card code) and a table: photo thumbnail, name, room, card code, card access, visits in the last 30 days, ban badge with end date.
- A click on a row opens a panel: large photo, the same data, and the buttons **Ban visitors** and **Lift ban**. Nothing else can be edited here.
- **Ban visitors** dialog: end date (default today + `ban_months` months = 1 month, editable), reason (required, max 200 characters), **Save**. **Lift ban** asks for confirmation and clears both fields.

## 10. Admin UI (ADMIN)

Admin replaces Tiran1 and has eight pages in a left menu, plus a link back to FrontDESK. Lists show 50 rows per page, can be searched and sorted by column; every delete asks for confirmation. While any controller has `download_pending = 1`, every Admin page shows the banner “Changes not yet sent to the controllers” with the button **Send to controllers**.

### Cards

- Table: card code, RFID number (decimal and hex), type, access, holder (resident name, or visitor name of the open visit, or empty).
- **Add card** dialog:

| Field | Rule |
| --- | --- |
| Card code | Required, exactly 4 digits |
| RFID number | Required. Button **Read card** with a reader dropdown (the 5 readers, default from `enroll_reader`): ADMIN holds the card to that reader and the field fills itself (section 6). It can also be typed: decimal, or 6 hex digits. |
| Type | PERMANENT or TEMPORARY |
| Access | ALL (default), F\_ONLY, L\_ONLY, NONE |

- **Delete** (blocked while a resident or an open visit holds the card), **Change access** and **Edit code**. Add, delete and access change set “download pending”; a code change needs no download.
- **Import from Excel** (section 12).

### Residents

- Table: photo thumbnail, name, room, card code, visits in the last 30 days, ban badge.
- **Create / Edit** dialog: name (required, max 60), room (required, max 20), card (picker of PERMANENT cards without a resident, by card code, or none), photo (upload, scaled in the browser), note, visitor ban end date and reason. Resident changes are never written to the controllers and need no download.
- **Delete**: the card becomes free; events and visits keep the name.
- **Import from Excel** (section 12).

### Visits

All visits with filters: date range of arrival, category, open only, text (visitor name, host name, card code). Columns as on Reception plus check-in user, check-out time and user. Open visits have **Check out**.

### Events

All events with filters: date range, reader, event code, text (name, card code, RFID number). Columns: time, reader, event text, card code, name, RFID number.

### Log

One list of `v_log`, newest first, default range today: time, type (passage or action), action or event text, user, card code, RFID number, person, place (gate and reader, or controller), details; failed rows (denied passages, failed actions) in red. Filters: date range, type, action, text (person, card code, user). Answers questions like “who opened the F gate yesterday” or “when did card 0123 go in and out”.

### Controllers

- Table per controller: name, address, online state, time of the last good reply, controller clock and model from the last status read, download pending.
- **Sync clocks now** (all controllers).
- **Send to controllers**: all pending controllers, or a single controller chosen in a dropdown. Warning before start: “Cards are refused at that controller for about 20 seconds while its card table is rewritten.” Progress bar per controller (step n of 28, card table percent) and result.

### Users

Table: username, name, role, language, active. **Create**: username, name, role, initial password (min 8 characters). **Edit**: name, role, active. **Reset password**. The last active ADMIN cannot be deactivated or changed to PORTA. Users are never deleted (the log keeps their name); they are deactivated.

### Settings

| Setting | Default | Effect |
| --- | --- | --- |
| `backup_time` | 02:30 | Time of the daily backup |
| `backup_dir` | `C:\ProgramData\JantarAC\Backup` | Backup folder |
| `backup_keep_days` | 30 | Older backups are deleted |
| `visit_days` | 1 | Default visit length in the check-in dialog |
| `ban_months` | 1 | Default length of a visitor ban |
| `host_stats_days` | 30 | Period of the host visit count |
| `enroll_reader` | 3/1 | Default reader for **Read card** (controller/reader) |
| `clock_sync_s` | 300 | Clock sync interval in seconds |
| `serial_port` | COM1 | Serial port; on change the worker closes and reopens the port |
| `log_level` | 3 | Technical log file level 0-10 (section 13); default 3 |

The page also has **Backup now** and the list of backup files (name, size, date). All settings take effect at once.

## 11. API and WebSocket

The UI uses a JSON REST API under `/api` and one WebSocket at `/ws`, both on `http://127.0.0.1:8080`, both requiring the login cookie (except `POST /api/login`). JSON field names are `snake_case`. Errors: `{"error": "<i18n key>", "detail": "<text>"}` with status 400 (validation), 401 (not logged in), 403 (role), 404, 409 (conflict) or 500. Lists with paging take `page` (from 1) and return `{"rows": [...], "total": n}` with 50 rows per page. Hardware actions return `202` as soon as they are queued; the result comes over the WebSocket.

### Endpoints

Role PORTA means PORTA and ADMIN.

| Method and path | Role | Body / query | Result |
| --- | --- | --- | --- |
| `POST /api/login` | - | `username, password` | `id, name, role, lang`, sets the cookie (12 h, sliding) |
| `POST /api/logout` | PORTA | - | 204 |
| `GET /api/me` | PORTA | - | `id, name, role, lang` |
| `PUT /api/me/lang` | PORTA | `lang` (`en`/`hu`) | 204 |
| `PUT /api/me/password` | PORTA | `old_password, new_password` | 204 |
| `GET /api/visits/open` | PORTA | - | open visits: `id, category, card_id, card_code, name, host_id, host_name, host_room, visit_type, arrival, departure, note` |
| `POST /api/visits` | PORTA | `category, card_id, name, host_id, visit_type, arrival, departure, note` | 201 `id` |
| `POST /api/visits/{id}/checkout` | PORTA | - | 204 |
| `GET /api/visits` | ADMIN | `from, to, category, open, q, page` | paged visits incl. `in_by_name, out_at, out_by_name` |
| `GET /api/cards/free` | PORTA | - | `id, code` of `v_free_cards` |
| `GET /api/residents` | PORTA | `q` | `id, name, room, card_id, card_code, card_access, visits_30d, ban_until, ban_note, has_photo`, sorted by name; used by the host picker and both resident lists |
| `GET /api/residents/{id}/photo` | PORTA | - | `image/jpeg` or 404 |
| `PUT /api/residents/{id}/ban` | PORTA | `until` (date), `note` (required) | 204 |
| `DELETE /api/residents/{id}/ban` | PORTA | - | 204 |
| `POST /api/residents` | ADMIN | `name, room, card_id, note` | 201 `id` |
| `PUT /api/residents/{id}` | ADMIN | `name, room, card_id, note` | 204 |
| `PUT /api/residents/{id}/photo` | ADMIN | raw JPEG body | 204 |
| `DELETE /api/residents/{id}/photo` | ADMIN | - | 204 |
| `DELETE /api/residents/{id}` | ADMIN | - | 204 |
| `GET /api/cards` | ADMIN | `q, page` | `id, code, number, type, access, holder` |
| `POST /api/cards` | ADMIN | `code, number, type, access` | 201 `id` |
| `PUT /api/cards/{id}/access` | ADMIN | `access` | 204 |
| `DELETE /api/cards/{id}` | ADMIN | - | 204, or 409 `error.card_in_use` |
| `POST /api/enroll` | ADMIN | `reader_id` | 202, or 409 when one is running |
| `DELETE /api/enroll` | ADMIN | - | 202 (cancel) |
| `GET /api/doors` | PORTA | - | per reader: `reader_id, name, relay, held_open, disabled` |
| `POST /api/doors/{reader_id}/open` | PORTA | - | 202 |
| `POST /api/doors/release`, `/restore` | PORTA | - | 202 |
| `POST /api/doors/disable`, `/enable` | PORTA | `controller_id` (optional, empty = all) | 202 |
| `GET /api/events/recent` | PORTA | - | last 50 events |
| `GET /api/events` | ADMIN | `from, to, reader_id, code, q, page` | paged events |
| `GET /api/controllers` | ADMIN | - | `id, name, address, online, last_reply, clock, model, download_pending` |
| `POST /api/controllers/sync-clock` | ADMIN | - | 202 |
| `POST /api/controllers/download` | ADMIN | `controller_id` (optional, empty = all pending) | 202 |
| `POST /api/import/cards`, `/api/import/residents` | ADMIN | multipart `file` (.xlsx) | `inserted`, or 400 with the row number |
| `GET /api/users`, `POST /api/users`, `PUT /api/users/{id}` | ADMIN | `username, name, role, password` / `name, role, active` | list / 201 / 204 |
| `PUT /api/users/{id}/password` | ADMIN | `password` | 204 |
| `GET /api/settings`, `PUT /api/settings` | ADMIN | `{key: value, ...}` | all settings / 204 |
| `POST /api/backup` | ADMIN | - | `file` |
| `GET /api/backups` | ADMIN | - | `name, size, time` |

Two more endpoints: `GET /api/log` (ADMIN; `from, to, source` = event or audit, `action, q, page`) returns `v_log` rows newest first, default range today; `PUT /api/cards/{id}` (ADMIN; `code`) changes the 4-digit code.

Event rows (`recent`, history, WebSocket) have: `id, time, reader_id, reader_name, ctrl, reader, code, card_number, card_code, name`.

### WebSocket `/ws` (server to browser only)

On connect the server sends one `controllers` and one `doors` message with the current state. Every message is `{"type": "...", ...}`.

| `type` | Content | Browser reaction |
| --- | --- | --- |
| `event` | one event row | prepend to the live list (keep 50) |
| `visits` | `changed` | reload open visits and free cards |
| `residents` | `changed` | reload resident lists |
| `cards` | `changed` | reload the Cards page |
| `doors` | per reader `relay, held_open, disabled` | update the Doors panel |
| `controllers` | per controller `online, download_pending`; `com_ok` | header indicators, COM1 banner, Admin banner |
| `download` | `controller_id, step, steps, percent, done, error` | progress on the Controllers page |
| `enroll` | `card_number` or `error` | fill or explain the RFID field |

## 12. Excel import

The Cards and Residents pages each have **Import from Excel**: the server reads the first sheet of the `.xlsx` file with MiniExcel and inserts every row. There is no preview and no extra validation.

| Import | Header row (first row, these names, any column order) | Row handling |
| --- | --- | --- |
| Cards | `code`, `rfid`, `type`, `access` | `code` as text (4 digits kept with leading zeros); `rfid` decimal, or 6 hex digits; `type` PERMANENT or TEMPORARY; empty `access` = ALL |
| Residents | `name`, `room`, `card_code` | Empty `card_code` = no card; otherwise the resident is linked to the card with that code |

- Rows are read until the first row whose first column is empty.
- All rows go in one transaction. If the database rejects a row (for example an RFID number that already exists), nothing is saved and the page shows the error with the Excel row number.
- A card import sets “download pending” on all controllers; a resident import needs no download.
- The result (“n rows imported”) and the file name are written to audit (IMPORT\_CARDS or IMPORT\_RESIDENTS).

## 13. Settings, languages, backup, logging

Runtime settings live in the `settings` table and are edited on the Admin Settings page (section 10). Only the listen URL and the database path are in `appsettings.json`.

```json
{
  "Urls": "http://127.0.0.1:8080",
  "Database": "C:\\ProgramData\\JantarAC\\jantar.db",
  "LogDir": "C:\\ProgramData\\JantarAC\\Logs"
}
```

### Languages

- Every visible text, including server error messages and event texts, is an i18n key; no literal text in HTML or JavaScript.
- Files `wwwroot/i18n/en.json` (complete) and `wwwroot/i18n/hu.json`. The Hungarian labels of the main screen elements are fixed in `03_User_Guide.md`, appendix "Hungarian labels"; `hu.json` uses exactly those words, and the English labels are the ones used in this document and the user guide. Flat keys grouped by prefix, for example `visit.checkin`, `door.release`, `event.13`, `error.card_taken`.
- Each user has a language (`users.lang`), switched with EN / HU in the header; new users get English.
- Lookup: the user’s language, then English, then the key itself.
- A unit test fails if `hu.json` lacks a key that `en.json` has.
- Dates are shown as `YYYY-MM-DD HH:mm` in both languages.

### Backup

- `BackupJob` checks once a minute. At `backup_time` (02:30) it runs `VACUUM INTO '<backup_dir>\jantar_YYYYMMDD_HHmm.db'`, which makes a consistent copy while the service keeps working.
- Then `PRAGMA integrity_check` on the copy (must return `ok`), then delete `jantar_*.db` files in `backup_dir` older than `backup_keep_days` (30) days.
- At startup, if the newest backup is older than 24 h, a backup runs at once.
- **Backup now** runs the same job. A failure is logged and shown to ADMIN as a banner until the next good backup.
- Restore (manual, written in the installation guide): stop the service; copy the chosen backup over `jantar.db`; delete `jantar.db-wal` and `jantar.db-shm`; start the service.

### Logging

- Technical log files only; business actions go to the `audit` table. Serilog, one file per day `C:\ProgramData\JantarAC\Logs\service-YYYYMMDD.log`, kept 30 days.
- The setting `log_level` (0-10, default 3) decides what is written, like the legacy `LogLevel`. Each level includes everything of the lower levels:

| Level | Adds |
| --- | --- |
| 0 | Start, stop, fatal errors |
| 1 | Errors and warnings: timeouts, protocol errors, verify failures, failed writes, COM1 opened or lost, controller online or offline |
| 3 (default) | Every command and write sent to a controller, one line each: controller, command, address, data bytes in hex, ACK or error, duration (for example `ctrl 3 WRITE 08211B 01 80 00 00 35 93 ACK 47 ms`); every event batch with its decoded events; start and end of each hardware job; full download steps |
| 6 | Every request and reply frame in hex, except polls that returned no events |
| 8 | Every poll frame as well |
| 10 | Everything, as the legacy level 10: the raw bytes on the wire as sent (with `CC` stuffing) and as received, byte timing, queue operations, each database statement with its duration |

- A change of `log_level` takes effect at once.

## 14. Installation scripts and service (to be built)

The developer delivers `install/install.ps1`, `install/uninstall.ps1` and the `init-admin` and `import-legacy` command-line modes of `JantarAC.Service.exe`. The target PC is Windows 11 Pro 64-bit; the service runs under LocalSystem and starts automatically at boot. The operating steps for the site are in `01_System_Setup.md`.

`install/install.ps1` (run as administrator) must:

1. Copy the published files (`dotnet publish -c Release -r win-x64 --self-contained`) to `C:\Program Files\JantarAC\`.
2. Create `C:\ProgramData\JantarAC\`, `...\Backup\` and `...\Logs\`.
3. Ask for the first administrator's username, then run `JantarAC.Service.exe init-admin <username>`: asks for the password twice on the console, creates the database (migration 1) if missing, creates the ADMIN user, exits.
4. Register and start the service:

```text
sc.exe create JantarAC binPath= "C:\Program Files\JantarAC\JantarAC.Service.exe" start= auto DisplayName= "Jantar Access Control"
sc.exe failure JantarAC reset= 86400 actions= restart/60000/restart/60000/restart/60000
sc.exe start JantarAC
```

   A switch `-NoStart` skips `sc.exe start` (used at cutover before the legacy import).
5. Create a desktop shortcut for all users: `"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe" --app=http://127.0.0.1:8080`, named "Jantar Access Control".

`install/uninstall.ps1` stops and deletes the service and removes `C:\Program Files\JantarAC\`; it leaves `C:\ProgramData\JantarAC` (database, backups, logs).

Update: stop the service, replace the program files, start the service; new SQL migrations run at start.

## 15. Legacy migration tool (`import-legacy`)

Cards, residents and open visits move to v1 once, at cutover. Access levels of resident cards are read from the controllers themselves, because they are exactly what works today. The legacy event and visit history is not copied; the file `TIRAN.GDB` is kept read-only as the archive.

### Export from the legacy database

Run on the legacy PC while Firebird is running; the files go to the F: pendrive. The script is shipped as `install/export_legacy.sql`.

```text
cd /d "C:\Program Files\Firebird\Firebird_2_0\bin"
isql -user SYSDBA -password masterkey "C:\Program Files\Jantar\TiranData\TIRAN.GDB" -i F:\export_legacy.sql
```

```sql
SET HEADING OFF;
OUTPUT F:\users.txt;
SELECT CAST(CODE AS INTEGER) || ';' || CAST(CARD AS INTEGER) || ';' || COALESCE(NAME, '') || ';' || COALESCE(DEPARTMENT, '') FROM USERS;
OUTPUT F:\actvisitors.txt;
SELECT CAST(CODE AS INTEGER) || ';' || CAST(CARD AS INTEGER) || ';' || COALESCE(NAME, '') || ';' || COALESCE(VISITTO, '') || ';' || COALESCE(COMMENTS, '') || ';' || COALESCE(CAST(DATETIMEIN AS VARCHAR(24)), '') || ';' || COALESCE(CAST(DATETIMEOUT AS VARCHAR(24)), '') FROM ACTVISITORS;
OUTPUT;
```

The files are Windows-1250 text (the legacy database stores Hungarian text in that code page), one record per line; the importer trims spaces and skips empty lines.

### Import rules (`JantarAC.Service.exe import-legacy F:\`)

| Legacy data | v1 result |
| --- | --- |
| `USERS.CARD` | `cards.number` (RFID number); rows with CARD 0 or empty are skipped |
| `USERS.CODE` | `cards.code`, formatted as 4 digits with leading zeros |
| `DEPARTMENT` = `VISITOR` (any case) | TEMPORARY card, access ALL, no resident |
| `DEPARTMENT` = `VISITOR ACCESS` or `TEMPORARY` | Not imported (legacy template cards) |
| RFID `018653` (99923) | Not imported (retired special card) |
| Every other row | PERMANENT card and a resident: `name` = `NAME`, `room` = `DEPARTMENT` |
| Access of a PERMANENT card | Read from the controllers: per controller `FindCard`, then `ReadMemory(addr, 4)`, byte 3 = group (not found = 2). Groups ctrl 1 / 2 / 3: 1/1/1 = ALL, 1/2/1 = F\_ONLY, 2/1/1 = L\_ONLY, anything else = NONE |
| Same RFID number twice in `USERS` | First row imported, the others listed in the report |
| `ACTVISITORS` row | Open visit: category VISITOR, card by `CARD`, `name` = `NAME`, `arrival` = `DATETIMEIN`, `departure` = `DATETIMEOUT` (or arrival + 1 day if empty), `note` = `COMMENTS` + “ / host: “ + `VISITTO`; host and visit type empty |

The import needs COM1 (the legacy services must be stopped) and takes about 3 minutes for 780 cards. It writes a report to the console and to `F:\import_report.txt`: counts of cards, residents and visits imported, skipped rows with the reason, duplicate RFID numbers, and cards whose groups gave NONE although they were not 2/2/2.

The cutover procedure for the site (order of steps, rollback) is in `01_System_Setup.md`.

## 16. Acceptance tests

v1 is accepted when all automated tests pass and every on-site test below passes at the real readers.

### Automated

- **Driver:** the unit tests of section 5 (captured frames, replies, events, codecs, fake port).
- **Card table:** for a database with one resident card (ALL), one F\_ONLY card, one free visitor card and one visitor card with an open visit, the bytes built for each controller match section 3; the RFID order is ascending; chunks are 96 bytes with a shorter last chunk.
- **Full download:** with a fake port, the 28 steps of each `hw/ctrl{c}.json` are sent in order, `card_table` and `set_clock` are generated, and `download_pending` becomes 0; a timeout in step 10 leaves it at 1.
- **Events:** a fake controller returns 3 events; they are stored once, confirmed only after the commit; when the insert fails, the next poll returns the same events and they are stored then.
- **Anti-passback:** an entry event at controller 1 makes exactly the find, read and 1-byte write of section 6 at controller 2.
- **Check-in and check-out:** the writes go to controllers 3, 2, 1 with the exact 6 bytes; an offline controller is skipped and logged and the visit is still saved.
- **Enrollment:** a fake status block with card `0A3EC8` at reader 1 returns 671432; a different reader is ignored; 30 s without a card returns the timeout.
- **API:** every ADMIN endpoint returns 403 for PORTA; check-in of a taken card returns 409; a VISITOR without host returns 400.
- **i18n:** `hu.json` has every key of `en.json`.
- **Audit:** each action of section 6 writes exactly one `audit` row with user, card, person and place; `v_log` returns events and audit rows together, newest first.
- **Log levels:** with a fake port, level 3 writes one line per write command and none per empty poll; level 10 writes the raw bytes of every frame.

### On site

- [ ] Resident card with ALL: entry and exit at F and L, key pickup; events show name, card code and reader.
- [ ] Anti-passback: entry at F, then entry at L is denied (event 14); exit at L, then entry works.
- [ ] Card with NONE is denied at every reader (event 13).
- [ ] Change a card to F\_ONLY, Send to controllers: F works, L is denied.
- [ ] VISITOR check-in: the card works at once at all readers.
- [ ] SERVICE check-in without host works the same way.
- [ ] A visitor card after its departure date is denied (event 13).
- [ ] Check-out: the card is denied at once and is back in the dropdown.
- [ ] Host picker filters by typed name and room, shows the 30-day count; a banned resident shows the red warning and the check-in still saves.
- [ ] PORTA sets a ban with a reason and lifts it.
- [ ] Read card at the key pickup reader fills the RFID number within 1 s; no card in 30 s gives the timeout message.
- [ ] Add a card, Send to controllers: the new card works and all other cards still work.
- [ ] Delete a card, Send to controllers: the card is denied.
- [ ] Excel import of 3 cards and 3 residents, then Send to controllers: the cards work and the residents show with their cards.
- [ ] Open per reader: the turnstile releases about 1 s (key pickup about 3 s).
- [ ] Emergency release holds all doors open; Restore returns them to normal.
- [ ] Disable readers: a card gives event 37; Enable readers restores access.
- [ ] Disconnect one controller from the bus: it shows offline; a check-in still succeeds on the others and is logged; after reconnecting it comes back online.
- [ ] After a clock sync, each controller clock is within 2 s of the PC.
- [ ] Stop the service for 10 minutes, pass cards meanwhile, start it: all those events appear in history.
- [ ] Backup at the set time and with Backup now; the restore procedure works on a copy.
- [ ] PORTA sees only Reception and Residents, with no edit controls except the ban buttons.
- [ ] Language switch EN / HU changes every visible text.
- [ ] Reboot the PC without logging in: the service runs and the readers’ events are collected.
- [ ] Log page: every action of this test run appears with user, card, person and place; every passage appears with name, card code and gate.
- [ ] With log level 10 the log file shows every byte sent and received; back at level 3 only commands and writes are logged.

## 17. Delivered files

The package `JantarAC_v1_package.zip` holds this document and every file it refers to; none of them contains personal data.

| File | Goes to | Content |
| --- | --- | --- |
| `00_Agent_Prompt.md` | - | The task prompt for the developer agent |
| `01_System_Setup.md` | `docs/` | Site setup, installation, cutover, on-site checks (Hungarian) |
| `02_Development_Spec.md` | `docs/` | This document |
| `03_User_Guide.md` | `docs/` | Guide for reception and administrators (Hungarian) |
| `schema_v1.sql` | `src/JantarAC.Service/sql/001_init.sql` | Database schema and seed data (section 7) |
| `hw/ctrl1.json`, `hw/ctrl2.json`, `hw/ctrl3.json` | `src/JantarAC.Service/hw/` | The 28 full-download steps per controller, captured from the legacy download of 18 Dec 2026 (section 6) |
| `jantar_test_vectors.json` | `tests/Jantar.Driver.Tests/` | Captured requests with their exact bytes on the wire, replies, and event records with decoded values (section 5) |
| `install/export_legacy.sql` | `install/` | The isql export script for the migration (section 15) |

Format of a step in `hw/ctrl{c}.json`: `{"step": "clear" | "write" | "read", "payload": "03 03"}` with the payload as hex bytes separated by spaces, or `{"step": "card_table"}` / `{"step": "set_clock"}` without payload.

Format of `jantar_test_vectors.json`: `requests[]` with `hdr`, `addr`, `payload` (hex) and `wire` (exact bytes on COM1); `replies[]` with `request_payload`, `wire` (exact bytes received) and `data`; `events[]` with `controller`, `record` (8 bytes hex) and the decoded `month, day, hour, minute, second, reader, code, card` (year 2026).
