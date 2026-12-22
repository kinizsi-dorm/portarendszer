# Jantar access control v1 – system setup

Version 1.2 (final) · 19 Dec 2026 · Companion files: `02_Development_Spec.md`, `03_User_Guide.md`, `04_Door_Control_Findings.md`

This document is for the person who prepares the PC, installs v1 and switches the site over from the legacy Tiran / FrontDesk system. It describes the site, the PC, the installation, the first configuration, the cutover from the legacy system and the on-site acceptance checks. Software details are in `02_Development_Spec.md`; daily use is in `03_User_Guide.md`.

## 1. The site

Three Jantar controllers on one RS-485 bus are connected to the PC's COM1 port. Two turnstile gates (F and L) each have one entry and one exit card reader; the key pickup point has one reader.

| Controller address | Model | Location in v1 | Readers in use |
| --- | --- | --- | --- |
| 1 | Populus 2 | F gate | reader 1 = F gate IN, reader 2 = F gate OUT |
| 2 | Populus 4 | L gate | reader 2 = L gate IN, reader 1 = L gate OUT |
| 3 | Regis NT | Key pickup | reader 1 = Key pickup |

- Controller 2 readers 3-4 (labelled "card swallower" in the legacy system) and controller 3 reader 9 (keyboard) are not used.
- Global anti-passback works between the F and L gates: a card that entered at one gate cannot enter again at the other gate before it has exited.
- The controllers decide access on their own from the card table stored in them. They keep working, and store passages, while the PC is off; v1 collects the stored passages when it runs again.

### Access levels

Every card has one access level. New cards get ALL.

| Access level | F gate | L gate | Key pickup |
| --- | --- | --- | --- |
| ALL | yes | yes | yes |
| F_ONLY | yes | no | yes |
| L_ONLY | no | yes | yes |
| NONE | no | no | no |

Visitor and worker cards (type TEMPORARY) open the readers only while a visit is checked in, and only until the end of the departure date; a visit checked in without a validity end works until it is checked out.

## 2. PC requirements

| Item | Requirement |
| --- | --- |
| Operating system | Windows 11 Pro 64-bit, current updates |
| Serial port | COM1 connected to the controller bus: 19200 baud, 8 data bits, no parity, 1 stop bit. A built-in port or a USB-serial adapter set to COM1 |
| Browser | Microsoft Edge (part of Windows 11) |
| Disk | 2 GB free on C: for the program, the database, 30 days of backups and logs |
| Network | Not needed; the system runs only on this PC (`127.0.0.1`) |
| For the cutover | The legacy PC with Firebird 2.0 and `TIRAN.GDB`, and a USB pendrive that appears as drive F: |

COM1 must not be used by any other program. The legacy services must be stopped before v1 starts (section 6).

## 3. Windows 11 settings for 24/7 operation

Set these before the installation, as an administrator.

| Setting | Where | Value |
| --- | --- | --- |
| Sleep | Settings > System > Power > Screen and sleep | "When plugged in, put my device to sleep after": Never. The screen may turn off. |
| Hibernate | Administrator command prompt | `powercfg /h off` |
| Windows Update active hours | Settings > Windows Update > Advanced options > Active hours | Manually, 06:00 to 24:00. Updates then restart the PC only at night, after the 02:30 backup. |
| USB selective suspend (only with a USB-serial adapter) | Control Panel > Power Options > Change plan settings > Change advanced power settings > USB settings | Disabled |
| Adapter power saving (only with a USB-serial adapter) | Device Manager > Ports (COM & LPT) > the adapter > Power Management | Untick "Allow the computer to turn off this device to save power" |
| COM port number (only with a USB-serial adapter) | Device Manager > the adapter > Port Settings > Advanced | COM Port Number: COM1 |
| Windows user | Settings > Accounts | A normal local account for the reception. Nobody needs to be logged in for the system to work. |

## 4. Installation

All steps are done by `install/install.ps1` from the release package. Run it in PowerShell as administrator:

```text
Set-ExecutionPolicy -Scope Process Bypass
.\install\install.ps1
```

What the script does:

1. Copies the program to `C:\Program Files\JantarAC\`.
2. Creates `C:\ProgramData\JantarAC\` with the subfolders `Backup`, `Logs` and `Keys` (login cookie keys, so logins survive a service restart).
3. Asks for the first administrator's username and password (entered twice), creates the database `C:\ProgramData\JantarAC\jantar.db` and loads the room list (the 196 rooms of `rooms.txt`, which ships with the program). Rooms cannot be changed in v1.
4. Registers the Windows service "Jantar Access Control" (`JantarAC`): automatic start at boot, restart after 1 minute if it stops, and starts it.
5. Creates the desktop shortcut "KDNP Porta modul", which opens the user interface in an Edge app window.

Check after the installation:

- Services (`services.msc`): "Jantar Access Control" is Running, start type Automatic.
- The desktop shortcut "KDNP Porta modul" opens the login page.
- Admin > Residents > **New**: the room dropdown lists the 196 rooms.

### Files and folders

| Path | Content |
| --- | --- |
| `C:\Program Files\JantarAC\` | Program files |
| `C:\ProgramData\JantarAC\jantar.db` | Database (with `jantar.db-wal` and `jantar.db-shm` while the service runs) |
| `C:\ProgramData\JantarAC\Backup\` | Daily backups `jantar_YYYYMMDD_HHmm.db`, kept 30 days |
| `C:\ProgramData\JantarAC\Logs\` | Technical log files `service-YYYYMMDD.log`, kept 30 days (setting `log_keep_days`) |
| `C:\Program Files\JantarAC\appsettings.json` | Listen address `http://127.0.0.1:8080`, database path, log folder; normally never changed |

### Update to a new version

1. Services: stop "Jantar Access Control".
2. Replace the files in `C:\Program Files\JantarAC\` with the new release (keep `appsettings.json` if it was changed).
3. Start the service. Database changes of the new version are applied automatically at start.

### Uninstall

`.\install\uninstall.ps1` as administrator stops and removes the service and the program folder. `C:\ProgramData\JantarAC\` (database, backups, logs) stays.

## 5. First configuration

1. Open the desktop shortcut and log in with the first administrator.
2. **Admin > Users**: create the reception users with role PORTA, and a second ADMIN user as a spare. Reception work (check-in, Control menu, bans) needs a PORTA user; ADMIN users only see the administration pages.
3. **Admin > Settings**: check the values; the defaults fit the site. Every change except `log_keep_days` takes effect without restarting the service; the valid values of each setting are in `02_Development_Spec.md` section 13 ("Settings list").

| Setting | Default | Meaning |
| --- | --- | --- |
| `backup_time` | 02:30 | Time of the daily backup (to `C:\ProgramData\JantarAC\Backup`, kept 30 days) |
| `log_level` | 3 | Technical log detail: 0, 1, 3 or 10 (section 8) |
| `log_keep_days` | 30 | Days the technical log files are kept (applied after a service restart) |

Fixed, not settings: the default visit length (1 day) and ban length (1 month), the preselected reader of Read at in the card dialog (key pickup), the serial port COM1, the clock sync every 5 minutes, the 30-day host visit count, the backup folder and the 30 days backups are kept, the language of new users (EN), and the login sessions (PORTA never expires, ADMIN ends after 12 hours of inactivity).

4. **Admin > Controllers**: all three controllers are enabled and show "online". Press **Sync clocks now**.
5. Each user can switch the language (EN / HU) in the menu of the round icon at the top right. Users cannot change their own password: an administrator sets passwords on Admin > Users (**Set password**).

## 6. Cutover from the legacy system

Only the cards are taken from the legacy database, by hand: their 4-digit code and RFID number. Residents come from the dormitory's own resident list. Open visits, events and visit history are not moved; `TIRAN.GDB` is kept as a read-only archive. Plan about one hour; the gates keep working during the cutover except for about one minute in step 7.

1. **Export the cards** on the legacy PC (Firebird running, the F: pendrive plugged in): open a command prompt (cmd.exe) and paste this one line, which is also the last line of `install/export_cards.cmd` in the release package:

```text
>"%TEMP%\export_cards.sql" echo SET HEADING OFF;& >>"%TEMP%\export_cards.sql" echo SELECT 'code;rfid' FROM RDB$DATABASE;& >>"%TEMP%\export_cards.sql" echo SELECT CASE WHEN CAST(CODE AS INTEGER) ^< 10 THEN '000' WHEN CAST(CODE AS INTEGER) ^< 100 THEN '00' WHEN CAST(CODE AS INTEGER) ^< 1000 THEN '0' ELSE '' END ^|^| CAST(CODE AS INTEGER) ^|^| ';' ^|^| CAST(CARD AS INTEGER) FROM USERS WHERE CODE IS NOT NULL AND CARD IS NOT NULL AND CAST(CARD AS INTEGER) ^> 0 ORDER BY CAST(CODE AS INTEGER);& "C:\Program Files\Firebird\Firebird_2_0\bin\isql.exe" -user SYSDBA -password masterkey "C:\Program Files\Jantar\TiranData\TIRAN.GDB" -i "%TEMP%\export_cards.sql" -o F:\cards_output.txt
```

   This writes `F:\cards_output.txt`: the line `code;rfid`, then one line per card, for example `0123;15863936` (card code with leading zeros; RFID number in decimal). Cards without an RFID number are left out.

2. **Prepare the two Excel files** (`03_User_Guide.md`, section 6), on any PC:
   - `cards.xlsx` from `cards_output.txt`, columns `code`, `rfid`, `type`, `access`: type PERMANENT for resident cards, TEMPORARY for visitor cards; access ALL unless a card must have F\_ONLY, L\_ONLY or NONE. Leave out cards that are no longer used. Each card code and each RFID number may appear only once.
   - `residents.xlsx` from the resident list, columns `name`, `room`, `card_code` (the 4-digit code of the resident's card). Each `room` must be one of the 196 rooms in `app/rooms.txt` of the release package (upper / lower case does not matter); otherwise the import stops at that row.
   - Write down the visitors who are inside at the moment of the cutover (card code, name, host, departure or "no end"); they are checked in again in step 8.
3. **Stop the legacy system**: close Tiran1 and FrontDesk; in Services stop the services that run `TiranServiceV6.exe` and `TiranServerV6.exe` and set their start type to Disabled.
4. If v1 runs on a different PC than the legacy system, move the COM1 cable to the v1 PC now.
5. **Install v1**: Windows settings of section 3, then `.\install\install.ps1`.
6. **Import**: log in as ADMIN; Admin > Cards > **Import from Excel** with `cards.xlsx`, then Admin > Residents > **Import from Excel** with `residents.xlsx`. If a row is wrong, nothing is saved and the message shows the row number: correct the file and import it again.
7. **Send to controllers**: Admin > Controllers > **Send to controllers** for all three. Each controller refuses cards for about 20 seconds while its card table is rewritten; the whole send takes about 1 minute. Until this step the controllers work with the legacy card table.
8. **Check the visitors in again** that were written down in step 2: after step 7 a visitor card works only with an open visit.
9. **Check**: run the on-site checks of section 7.
10. **Archive**: copy `TIRAN.GDB` to a safe place and keep it read-only.

### Rollback

If v1 has to be stopped during the cutover:

1. Services: stop "Jantar Access Control" and set it to Disabled.
2. Set the legacy services back to Automatic and start them; start Tiran1 and FrontDesk.
3. In Tiran1, send the tables to all controllers once.

## 7. On-site acceptance checks

Do these at the real readers after the cutover, with one test resident card and one test visitor card.

- [ ] Resident card with ALL: entry and exit at F and L, key pickup; the live events show name, card code and reader.
- [ ] Anti-passback: entry at F, then entry at L is denied (event "Path error"); exit at L, then entry works.
- [ ] A card with NONE is denied at every reader.
- [ ] Change a card to F_ONLY and send to controllers: F works, L is denied. Set it back.
- [ ] Visitor check-in: the card works at once at all readers.
- [ ] Worker check-in (no host) works the same way.
- [ ] A visitor card is denied after its departure date: check in a test visitor with today as departure date; the next morning the card is denied (event "Expired").
- [ ] Check in a test visitor with **Validity** unticked: the card still works the next day and its row is not red; after check-out it is denied at once.
- [ ] Check-out: the card is denied at once and is free again in the card list.
- [ ] The host list filters by typed name and room and shows the 30-day visit count; a banned resident shows the red warning and the check-in still saves.
- [ ] Reception sets a visitor ban with a reason; the host list shows the warning until the end date.
- [ ] In the card dialog, Read at the key pickup reader fills the RFID number within 1 second; without a card the read stops after 30 seconds with a message.
- [ ] Add a card and send to controllers: the new card works and the other cards still work.
- [ ] Delete a card and send to controllers: the card is denied.
- [ ] Excel import of 3 cards and 3 residents, then send to controllers: the cards work and the residents show with their cards.
- [ ] Control > Gate F > One-time open: the F turnstile releases once in both directions for about 1 second; the same for Gate L.
- [ ] Control > Gate F > Permanent open on: the F gate stays open in both directions; off: back to normal. The same for Gate L.
- [ ] **To verify on site** (this command was never seen in the legacy log): Control > Gate F > In reader disabled on: a card at F IN gives "Reader disabled" while F OUT still works; off: F IN works again. The same for F out, L in and L out. If one reader cannot be disabled alone, stop and report it to the developer.
- [ ] Control > Key pickup > Reader disabled on: a card gives "Reader disabled"; off: it works again.
- [ ] Residents tab: a test resident who enters at F counts in "F side inside"; after an exit at either gate the counter goes back.
- [ ] Disconnect one controller from the bus: it shows offline on Admin > Controllers; a check-in still works on the others; after reconnecting it comes back online.
- [ ] After a clock sync, every controller clock (Admin > Controllers) is within 2 seconds of the PC.
- [ ] Stop the service for 10 minutes, pass cards meanwhile, start it again: all those passages appear in the history.
- [ ] The backup runs at the set time and with Backup now; the restore procedure of section 8 works on a test copy.
- [ ] Log page: every action of this test shows user, card, person and place; every passage shows name, card code and gate.
- [ ] A PORTA user sees only the Visitors and Residents tabs and the Control menu, with no edit controls except the ban button; the round P icon offers only the language and Log out. An ADMIN user lands on Admin > Cards.
- [ ] Language switch EN / HU changes every visible text except the Log page, which always stays English.
- [ ] Reboot the PC and do not log in to Windows: passages still appear in the history after logging in to the web interface.
- [ ] With log level 10 the log file shows every byte sent and received; back at level 3 only commands and writes are logged.
- [ ] Switch one controller off on Admin > Controllers: it shows grey, its rows in the reception Control menu are grey and Send to controllers does not offer it; switch it on: it is online and has changes waiting.

## 8. Operation and maintenance

### Daily backup and restore

The service backs up the database every day at 02:30 to `C:\ProgramData\JantarAC\Backup\` and keeps 30 days. Copy a recent backup to another medium once a week.

Restore a backup:

1. Services: stop "Jantar Access Control".
2. Copy the chosen `jantar_YYYYMMDD_HHmm.db` over `C:\ProgramData\JantarAC\jantar.db`.
3. Delete `jantar.db-wal` and `jantar.db-shm` in the same folder, if present.
4. Start the service. If cards were added or deleted after the backup was made, send to controllers.

### Technical log level

`log_level` (Admin > Settings) controls the technical log files in `C:\ProgramData\JantarAC\Logs\`:

| Level | Written |
| --- | --- |
| 0 | Start, stop, fatal errors |
| 1 | + errors and warnings (timeouts, failed writes, COM1 lost, controller offline) |
| 3 (normal) | + every command and write sent to a controller, with the bytes and the result |
| 10 | Everything, like the legacy level 10: every byte sent and received, polls included |

For troubleshooting set 10, reproduce the problem, send the log file of that day, then set 3 again. Level 10 produces large files (the legacy system wrote about 450 MB per hour at this level).

### Business log

Who did what (check-ins, gate and reader commands, card and resident changes, bans, downloads, settings) and every passage (name, card code, gate, time) is stored in the database and shown on Admin > Log. It is kept forever and is part of every backup.
