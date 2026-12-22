# Gate emulator: design and test checklist

22 Dec 2026 · Built: `tools/emulator` (setup and use: `tools/emulator/README.md`). Not yet tried on Windows with com0com.

## 1. Goal

Test the installed Portarendszer service without the gates, on one PC. The server PC has no RS-232 port and the USB adapter is not bought yet, so an emulator on the same PC plays the three controllers through a virtual COM port pair.

```text
 One Windows PC
 JantarAC service --COM1==COM11-- GateEmulator
 (unchanged)      virtual pair    (controllers 1, 2, 3)
```

The tool is one small program: **GateEmulator**. No network, bridge or second PC is needed.

**Scope:** the emulator does only what the controllers and their readers do. It sends reader and controller events, and it handles at a basic level everything the server sends to a controller: card table download and card record updates, reader disable / enable, gate opening, clock setting, status and memory reads (section 3.1). Reception work, such as visitor check-in and check-out, is done in the FrontDESK screen and is not a function of the emulator.

**What the user sees:** the card table stored in the gates, live; a list of all cards, to pick one and touch it to any of the five readers; and every change the server sends, as the gates receive it. A card is let in only if it is in the table that was sent, is authorized and has not expired.

**Separation:** the emulator has its own folder and solution. It does not reference the original projects, is not in `JantarAC.sln` or the release package, and no original file is changed. The two programs meet only at the COM port, so the service cannot tell the emulator from real controllers. This also keeps the spec rule (section 2) that the product contains no simulator.

**No change to the build:** the port name is not a setting. It is fixed to `COM1` in `AppConfig.cs` (`PortName`), and `appsettings.json` has no entry for it. Because the virtual port is itself named `COM1`, the installed build opens it as it is: no code change, rebuild or settings change. COM1 must be free on the test PC (no built-in port or other device using that name).

The setup works on any Windows PC that has the service installed: the server PC, or the laptop if the server PC should stay untouched.

## 2. Check first: the virtual COM port driver

This is the main risk, so try it first.

The proposed driver is **com0com 3.0.0.0, signed package**. [A test on Windows 11 Pro](https://emupos.readthedocs.io/en/latest/spikes/windows-serial/) found that with Secure Boot **on** Windows blocks it (Code 52), and with Secure Boot **off** it works. Other users report mixed results.

1. On the test PC run `Confirm-SecureBootUEFI` in an administrator PowerShell (`True` = on).
2. Install com0com. In its `setupc` prompt create the pair:
   `install PortName=COM1,EmuOverrun=yes,EmuBR=yes PortName=COM11,EmuOverrun=yes,EmuBR=yes`
3. Device Manager must show both ports without a warning sign.

`EmuOverrun=yes` is required. Without it a write blocks when nobody reads the other end, and the service has no write timeout, so its hardware thread would hang whenever the emulator is closed.

If the driver is blocked:

- **A (proposed):** turn Secure Boot off on the test PC for the test period and back on afterwards. If BitLocker is on, save the recovery key and suspend BitLocker first.
- **B:** use a virtual COM port product with a Microsoft-signed driver. HW VSP3 and Eterlogic VSPE are candidates; their signatures have not been checked.

## 3. GateEmulator

One small window. It opens `COM11` (19200 8N1, no handshake) and answers as controllers 1, 2 and 3. If the port cannot be opened, it shows the error.

### 3.1 Frames to answer

Rules: spec section 4. Find complete requests in the incoming bytes (one read may hold half a frame), undo the `CC CC` stuffing, check the checksum, and echo `hdr` and `addr`. Bad frames get no reply. Reply after about 20 ms (real controllers: 16-80 ms; the service's limit is 300 ms).

| Request | Reply |
| --- | --- |
| `07 flags` poll | 7 header bytes with the door state, plus up to 8 events. The same events are sent again until the service confirms them (flag rule) |
| `06` read | Bytes from memory. Status block `028010`: door state, running clock, model (`POP7`, `POP7`, `REG7`), last card read |
| `05` write | Store, ACK. This covers the full download, every later change of a card record (including the anti-passback state) and clearing the last card |
| `05` to `028040` | Door function: 01 one-time open (relay on for 1 s, controller 3: 3 s), 02 / 03 permanent open on / off, 07 / 08 reader enable / disable, 0F ACK only |
| `08` find card | Record address, or `FF FF FF` when not found |
| `04` set clock | Set the emulated clock, ACK |
| `03` clear table | Clear (table 01 = cards), ACK |

`FakeBus.cs` in the service tests shows similar logic; the emulator has its own code, with no link to it.

### 3.2 Window

From top to bottom:

- **Connection:** port, Connect / Disconnect, and the states PORT OPEN and SERVER ACTIVE.
- **Controllers:** one line each with a tick box (answers or offline), polling or silent, reader states, gate state, number of stored cards, waiting events and clock.
- **Card list** with search, **Load card codes** and **Add RFID**.
- **Touch:** the selected card, the five reader buttons and the last result in green or red.
- **Result** choice and the controller events.
- **Log**, newest line on top.

**Card list = gate table.** One list serves both purposes. Each row is a card; the three gate columns show what that controller really has stored, decoded from its memory: allowed, no access, valid until, inside / outside, or not in table.

- Rows come from the tables the server sent. **Add RFID** adds a card that is in no table, to try an unknown card.
- The controllers never receive the 4-digit card code or a name, only the RFID number. **Load card codes** therefore reads an optional text file with `code;rfid` lines (the format of the existing card export, `cards_output.txt`). It fills the Code column and adds cards that were not sent. Without it the list shows RFID numbers only. The emulator does not read the server's database.

**Changes from the server** appear at once: the changed cell is highlighted for 5 seconds and a log line is written.

| Done in the web UI | Seen in the emulator |
| --- | --- |
| Visitor check-in | The card's row changes to "until (date)" on all three controllers, or "allowed" when no validity end was given. The visitor card must already be in the sent table |
| Visitor check-out | The row changes to "no access" |
| Reader disabled / enabled | The reader shows DISABLED / enabled |
| One-time or permanent open | The gate shows open for about 1 s / held open |
| Full download | The table is emptied and filled again |
| New card, or changed access level | Nothing until ADMIN sends the full download. This is how the real system works |

**Touching a card** queues the event and sets "last card read", so reading a new card in the Admin UI also works. With *By the stored table*, each controller decides from its own table, in this order:

| Check | Result |
| --- | --- |
| 1. Reader is disabled | 37 Reader disabled |
| 2. Card is not in this controller's table | 16 CardX |
| 3. Expiry check is on and the date is in the past | 41 Expired |
| 4. Group is not 1 | 13 Denied |
| 5. F and L gates only: entry while inside, or exit while outside | 14 Path error |
| 6. Otherwise | Let in: 1 Entry, 2 Exit or 3 Pass; F and L also store inside / outside |

**Other controls**

- **Result** can instead force one of the denials (13, 14, 16, 37, 41), for example to see Expired without waiting a day. It can never force a pass.
- **Tick box** of a controller unticked: that controller does not answer. Its events queue and arrive when it is back.
- **Disconnect** closes COM11, as with an unplugged cable.
- **Bad time** sends an event of the selected card with time bytes `00 00 00 01`.
- The log leaves out polls and reads.

Readers (controller / reader): F IN 1/1, F OUT 1/2, L IN 2/2, L OUT 2/1, Key pickup 3/1.

The tables are kept in memory only. After each emulator start, ADMIN sends a full download; until then every card gives CardX.

### 3.3 What is assumed

- The raw logs contain only codes 1, 2, 3, 13, 14 and 37. The bytes for the others follow how the service decodes them: 41 = `29`, 16 = `88`, reset 20 = `14`, power on 22 = `16`, power off 23 = `17`, battery off 24 = `18` (the last four with card 0).
- The order of the checks above is a guess, and so is CardX for a card that is not in the table. The emulator is no proof of how the real controllers decide.

### 3.4 Left out

- **Log replay:** the raw logs hold only 134 events, with old times. The buttons cover the same codes.
- Scripts, saved scenarios, saved state, LCD texts, TCP.

## 4. Technology and layout

.NET 10, C# and WinForms with `System.IO.Ports`, the same stack as the project. Published as one self-contained `.exe`, so nothing else has to be installed.

```text
tools/emulator/
  README.md               setup and use
  GateEmulator.sln
  Directory.Build.props   own file, so the settings in the repository root do not apply
  src/GateEmulator/       MainForm, SerialLoop (COM port), RequestParser, Controller, CardTable, CardCodes
  tests/GateEmulator.Tests/   parser, replies and card decision, with its own copy of jantar_test_vectors.json
  build/                  GateEmulator.exe
```

## 5. Test checklist

Before testing, stop the service and copy `C:\ProgramData\JantarAC`. Test events and audit rows stay in the database for good, so restore this copy before going live.

Start order: emulator, then service.

- [ ] All three controllers are ONLINE, and stay ONLINE for 10 minutes
- [ ] Full download to all three finishes without an error; the card count in the emulator equals the number of cards in the Admin UI
- [ ] Read a new card at a reader in the Admin UI and add it: "not in table" and CardX until the full download, let in after it
- [ ] The card at F IN, F OUT, L IN, L OUT, Key pickup: Entry, Exit, Entry, Exit, Pass in the live events
- [ ] Entry at F, then entry at L: Path error (inside state passed on to the other gate)
- [ ] A card with access NONE: Denied. A card with F_ONLY: let in at F, Denied at L (after a full download)
- [ ] Visitor check-in in FrontDESK: the row changes on all three controllers and the card is let in
- [ ] Visitor check-out in FrontDESK: the row changes to "no access" and the card is Denied
- [ ] Forced Expired: shown as Expired in the live events
- [ ] Clock setting from the server shows in the emulator log
- [ ] Reader disabled in the web UI: DISABLED in the emulator, a touch gives Reader disabled; enable it again
- [ ] One-time open and permanent open on / off show in the emulator
- [ ] Power on, power off, battery off and reset events appear
- [ ] Bad-time event is stored as `1899-12-30`, and the next event still arrives
- [ ] Controller 2 offline: only it goes OFFLINE; three swipes made meanwhile arrive once each when it is back
- [ ] Disconnect: all three go OFFLINE; reconnect: ONLINE without restarting the service

**Not covered:** the loss of COM1 itself (COM1 stays open when the emulator disconnects), the RS-232 adapter, cabling, real timing, and the real controllers' decisions. The on-site tests in spec section 16 are still needed.

## 6. When the real adapter arrives

1. Stop the service and close the emulator.
2. Remove the pair (`setupc remove 0`), uninstall com0com, and turn Secure Boot (and BitLocker) back on.
3. Set the adapter to COM1 (`01_System_Setup.md`).
4. Restore the database copy from section 5, start the service, send a full download to all controllers.
