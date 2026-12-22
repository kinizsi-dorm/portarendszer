# Gate emulator

Test tool: it plays the three gate controllers and their five readers on a virtual COM port, so the installed Portarendszer service can be tested without the gates. The service is not changed and cannot tell the difference. Design and full test checklist: `docs/dev/05_Gate_Emulator_Plan.md`.

| Folder | Content |
| --- | --- |
| `build/` | `GateEmulator.exe`, ready to run on 64-bit Windows; nothing else to install |
| `src/GateEmulator/` | Source code |
| `tests/GateEmulator.Tests/` | Tests |

This folder is independent: it does not reference the main project, and the main project does not reference it.

## One-time setup

On the PC where the service is installed. COM1 must not be used by anything else.

1. **Back up the database.** Stop the service "Jantar Access Control" and copy `C:\ProgramData\JantarAC`. Test events stay in the database for good; restore this copy before going live.
2. **Install com0com** (virtual COM ports, signed package 3.0.0.0) and create the pair in its `setupc` prompt, as administrator:

   ```text
   install PortName=COM1,EmuOverrun=yes,EmuBR=yes PortName=COM11,EmuOverrun=yes,EmuBR=yes
   ```

   Keep `EmuOverrun=yes`: without it the service can hang while the emulator is closed.
3. Check in Device Manager that both ports are there without a warning sign. **Code 52** means that Windows blocked the driver because Secure Boot is on. Turn Secure Boot off for the test period (if BitLocker is on, save the recovery key and suspend BitLocker first).

## Use

1. Start `build\GateEmulator.exe`. It opens COM11 by itself: **PORT OPEN**.
2. Start the service: **SERVER ACTIVE**, and all three controllers show **polling**.
3. In the Admin UI send the full download to all controllers. The card list fills up. Do this after every emulator start, because the tables are kept in memory only.
4. Select a card and press a reader button. The result appears next to the buttons and in the live events of the web UI.

| On the window | Meaning |
| --- | --- |
| Tick box at a controller | Unticked: the controller does not answer (offline). Its events wait until it is back |
| Card list | What each controller has stored. A cell turns yellow for 5 seconds when it changes |
| Load card codes | Optional: reads the card export (`cards_output.txt`, lines `code;rfid`) to show the 4-digit codes. The controllers only know RFID numbers |
| Add RFID | Adds a card that was never sent, to try an unknown card |
| Result | "By the stored table" decides like a gate. The other choices force a denial, for example Expired |
| Controller event | Power, battery, reset, or a card event with an invalid time |
| Log | Newest line on top: cards, and everything the server sent except polls and reads |

A new card or a changed access level appears only after a full download. A visitor check-in or check-out, a disabled reader and an opened gate appear at once.

## After testing

Stop the service, close the emulator, run `remove 0` in `setupc`, uninstall com0com, turn Secure Boot (and BitLocker) back on, and restore the database copy. Then connect the real adapter as COM1, start the service and send a full download.

## Build and test

Requires the .NET 10 SDK. In this folder:

```text
dotnet test
dotnet publish src/GateEmulator -c Release -r win-x64 --self-contained -o build
```
