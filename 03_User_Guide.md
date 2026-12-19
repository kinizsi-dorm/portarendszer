# Jantar access control v1 – user guide

Version 1.0 · 19 Dec 2026 · Companion files: `01_System_Setup.md`, `02_Development_Spec.md`

This guide is for the reception staff (role PORTA) and the administrators (role ADMIN). It covers starting the system, daily reception work, card and resident administration, and what to do when something does not work. Installation and cutover are in `01_System_Setup.md`.

## 1. Overview

- The system runs as a Windows service on the reception PC and starts by itself when the PC starts. The user interface opens with the desktop shortcut **Jantar Access Control**.
- The gates and the key pickup reader decide access on their own. They keep working, and store passages, even when the PC is off; the passages appear in the system when it runs again.
- **PORTA** (reception) works on the Reception and Residents tabs: visitors in and out, door commands, visitor bans, live events.
- **ADMIN** can do everything PORTA can, and also manages cards, residents, users and settings, sends changes to the gates and reads the log.

### Words used

| Word | Meaning |
| --- | --- |
| Card code | The 4-digit number printed on the card. This is the number you see and type everywhere. |
| RFID number | The number stored inside the card. You only see it when you add a card. |
| PERMANENT card | A resident's card |
| TEMPORARY card | A visitor or service card, handed out at reception |
| Access level | ALL (everywhere), F_ONLY (F gate and key pickup), L_ONLY (L gate and key pickup), NONE (nowhere) |
| Send to controllers | Writing the card list into the gates. Needed after a card is added, deleted or its access is changed. |

## 2. Starting and logging in

1. Double-click **Jantar Access Control** on the desktop.
2. Enter your username and password, then **Log in**.
3. The header shows at all times:
   - three indicators **F**, **L**, **Key**: green = gate online, red = offline, amber = changes waiting to be sent;
   - a red bar "COM1 unavailable" if the PC cannot reach the gates;
   - **EN / HU** to switch the language; your name with **Change password**; **Log out**.

Your session stays open for 12 hours of inactivity, so the reception PC can stay logged in through a shift.

## 3. Reception tab

### Active visits

The main table lists every visitor and service worker who has a card: card code, name, category, host and room, day or night visit, arrival, departure, note. A red row means the departure time has passed: the card no longer opens the gates after that day, and the person should return it. Type a card code or name in the filter box to find a row.

### Checking a visitor in

1. Press **New check-in**.
2. Choose **VISITOR** (a resident's guest) or **SERVICE** (a worker with no host).
3. Fill in the form:

| Field | VISITOR | SERVICE | Notes |
| --- | --- | --- | --- |
| Card | required | required | Only free visitor cards are listed, by card code |
| Name | required | required | The person's name |
| Host | required | - | Open the list or type part of a name or room number (see below) |
| Visit type | required | - | DAY or NIGHT; DAY is preselected |
| Arrival | required | required | Filled with the time the form opened; can be changed |
| Departure | required | required | Filled with arrival + 1 day; can be changed. The card works until the end of that day. |
| Note | optional | optional | Free text |

4. Press **Save**. The visit appears in the table and the card works at once at all gates.

If the message "Card no longer free" appears, another user has just given out that card: choose another one.

### Choosing the host

Each resident in the host list shows name, room and the number of visits received in the last 30 days, for example `Kiss Anna · 214 · 6 visits / 30 days`.

A resident who is banned from receiving visitors shows a red badge "No visitors until YYYY-MM-DD". When you choose such a resident, a red bar under the field shows the end date and the reason. This is a warning only: the system still lets you save the visit, and the decision is yours.

### Checking a visitor out

When the person returns the card, press **Check out** in their row and confirm. The card stops working at once and is free for the next visitor. A wrong check-in is corrected by checking the visit out and checking it in again.

### Doors panel

Each reader has a row with its state (normal, held open, reader disabled) and an **Open** button:

- **Open** releases that turnstile direction once (about 1 second; key pickup about 3 seconds).
- **Emergency release** holds all doors of all gates open until **Restore**. Use it in an emergency (fire, evacuation). The system asks for confirmation.
- **Restore** returns all doors to normal operation.
- **Disable readers** makes all readers refuse every card (a card then shows "Reader disabled"). The system asks for confirmation. **Enable readers** switches them back on.

Every door command is recorded with your name.

### Live events

The bottom panel shows the last 50 passages, newest first: time, reader, event, card code, name. Red rows are refused cards:

| Event | Meaning | What to do |
| --- | --- | --- |
| Entry, Exit, Pass | Allowed | - |
| Denied | The card has no access here, or a visitor card is past its departure date | Check the card's access level or the visit |
| Path error | Anti-passback: the card entered at one gate and tries to enter again without exiting | The person must exit first, or use **Open** if it is justified |
| Reader disabled | The readers were disabled | **Enable readers** when appropriate |
| Unknown card | The card is not in the system | Hand it to an administrator |

## 4. Residents tab

Search by name, room or card code. The table shows photo, name, room, card code, access level, visits in the last 30 days and any visitor ban. Click a row to see the large photo.

Reception cannot change resident data, with one exception: the visitor ban.

- **Ban visitors**: the end date is filled with today + 1 month (can be changed); the reason is required. **Save**.
- **Lift ban**: confirm; the ban and its reason are removed.

A ban never blocks a check-in; it only shows the warning described in section 3.

## 5. Administration (ADMIN)

The **Admin** link in the header opens the administration pages. While changes wait to be sent to the gates, every Admin page shows the bar "Changes not yet sent to the controllers" with **Send to controllers**.

### Cards

- **Add card**:
  1. Card code: the 4 digits printed on the card.
  2. RFID number: choose the reader (default: key pickup), press **Read card** and hold the card to that reader. The number fills in within a second. If nothing happens in 30 seconds, the read stops; try again. The number can also be typed (decimal, or 6 hexadecimal digits).
  3. Type: PERMANENT for a resident, TEMPORARY for a visitor card.
  4. Access: ALL unless there is a reason for another level.
  5. **Save**, then **Send to controllers** (the card works only after that).
- **Change access**: then **Send to controllers**.
- **Edit code**: changes only the printed code in the system; no sending needed.
- **Delete** a broken or lost card: not possible while a resident or an open visit holds it (the message shows who). Then **Send to controllers**.
- **Import from Excel**: see section 6.

If **Read card** says "Card already registered", the card is already in the system with the code shown.

### Residents

- **Create / Edit**: name, room, card (a free PERMANENT card, chosen by code), photo, note, visitor ban. The photo is resized automatically before upload.
- **Delete** when a resident moves out: the card becomes free; the history keeps the name.
- Resident changes never need **Send to controllers**: the gates only know cards.
- **Import from Excel**: see section 6.

### Send to controllers

Press **Send to controllers** after adding, deleting or changing the access of cards. You can collect several changes and send once.

- Each gate refuses cards for about 20 seconds while its card list is rewritten; the three controllers are done one after the other (about 1 minute in total). Choose a quiet moment.
- The Controllers page shows the progress and the result for each controller. If a controller fails (for example it is offline), it stays amber; send again when it is online.

### Visits and Events

- **Visits**: every visit ever registered, with filters (dates, category, open only, text). Open visits can be checked out here.
- **Events**: every passage, with filters (dates, reader, event, text).

### Log

One list of everything that happened, newest first: passages (name, card code, gate) and actions (who did what: logins, check-ins and check-outs, door commands, card reads, card and resident changes, bans, imports, sends to controllers, settings changes, backups, controllers going offline). Failed or refused rows are red. Filter by date, type, action or text, for example to answer "who opened the F gate yesterday" or "when did card 0123 go in and out".

### Controllers

For each controller: online state, time of the last answer, controller clock, model, changes waiting. **Sync clocks now** sets all controller clocks to the PC time (this also happens automatically every 5 minutes). **Send to controllers** sends to all controllers with waiting changes, or to one chosen controller.

### Users

Create users (username, name, role PORTA or ADMIN, initial password of at least 8 characters), edit name, role or active state, reset a password. The last active ADMIN cannot be deactivated. Deactivate users who leave instead of deleting them, so the log keeps their name.

### Settings

| Setting | Default | Meaning |
| --- | --- | --- |
| Backup time | 02:30 | Daily backup |
| Backup folder | `C:\ProgramData\JantarAC\Backup` | Where backups go |
| Backup days | 30 | Older backups are deleted |
| Visit days | 1 | Default visit length |
| Ban months | 1 | Default length of a visitor ban |
| Host statistics days | 30 | Period of the "visits / 30 days" count |
| Enrollment reader | Key pickup | Default reader for **Read card** |
| Clock sync seconds | 300 | Automatic clock sync interval |
| Serial port | COM1 | Port of the gate bus |
| Log level | 3 | Detail of the technical log files (section 7) |

**Backup now** makes a backup at once; the list below it shows the existing backups.

## 6. Excel import

Use an `.xlsx` file. The first row holds the column names, in any order; each further row is one card or one resident. The import stops at the first row whose first cell is empty. There is no preview: all rows are saved, or, if one row is wrong (for example an RFID number that already exists), none is saved and the message shows the row number.

| Import | Columns | Values |
| --- | --- | --- |
| Cards | `code`, `rfid`, `type`, `access` | code: 4 digits (format the column as text to keep leading zeros); rfid: decimal or 6 hexadecimal digits; type: PERMANENT or TEMPORARY; access: ALL, F_ONLY, L_ONLY or NONE (empty = ALL) |
| Residents | `name`, `room`, `card_code` | card_code: the 4-digit code of an existing PERMANENT card, or empty |

After a card import, press **Send to controllers**. Import the cards before the residents that use them.

## 7. Operation and troubleshooting

### Regular tasks

| When | Task |
| --- | --- |
| Every shift | Check that the F, L and Key indicators are green. |
| Every morning | Check the red rows in Active visits and ask for the cards back. |
| Weekly | Admin > Settings: the newest backup is from last night. Copy one backup to another medium. |
| After card changes | Make sure no amber indicator is left (Send to controllers). |

### Problems

| Symptom | Cause | What to do |
| --- | --- | --- |
| A controller indicator is red | The controller does not answer (power, cable, bus) | Check the controller's power and the bus cable. The gate still works on its own; passages are collected when it is back. Changes made meanwhile: send to controllers when it is green again. |
| Red bar "COM1 unavailable" | The PC cannot open the serial port (cable or adapter unplugged, another program uses COM1) | Check the cable or USB adapter. The system retries every 10 seconds by itself. |
| The page does not open | The service is not running | Windows Services: start "Jantar Access Control". If it stops again, call the administrator with the log file of the day. |
| A new card does not work | Not yet sent to the controllers | Admin: **Send to controllers** |
| A visitor card does not work | Departure date passed, or the visit is checked out, or the controller was offline during check-in | Check the visit; if needed check out and check in again |
| A resident card is refused with "Path error" | Anti-passback | The person must exit through a gate first; or use **Open** |
| Indicator stays amber after sending | That controller failed during sending | Wait until it is green, then send again |
| Read card finds nothing | The card was not held to the chosen reader within 30 seconds | Choose the right reader and try again |

### Collecting information for support

1. Admin > Settings: set **Log level** to 10.
2. Reproduce the problem.
3. Set **Log level** back to 3 (level 10 writes several hundred MB per hour).
4. Send the file `C:\ProgramData\JantarAC\Logs\service-YYYYMMDD.log` of that day, with the time of the problem.

### Restoring a backup

Restoring needs Windows administrator rights; follow `01_System_Setup.md`, section 8.

## Appendix: Hungarian labels

The Hungarian language file uses these labels for the main screen elements.

| English | Hungarian |
| --- | --- |
| Reception | Recepció |
| Residents | Lakók |
| Admin | Adminisztráció |
| Log in / Log out | Belépés / Kilépés |
| Change password | Jelszó módosítása |
| Active visits | Aktív látogatások |
| New check-in | Új vendég |
| VISITOR / SERVICE | Vendég / Szerviz |
| DAY / NIGHT | Nappali / Éjszakai |
| Card | Kártya |
| Card code | Kártyakód |
| RFID number | RFID-szám |
| Name | Név |
| Host | Fogadó lakó |
| Room | Szoba |
| Visit type | Látogatás típusa |
| Arrival / Departure | Érkezés / Távozás |
| Note | Megjegyzés |
| Save / Cancel | Mentés / Mégse |
| Check out | Kijelentkeztetés |
| Card no longer free | A kártya már nem szabad |
| n visits / 30 days | n látogatás / 30 nap |
| No visitors until | Vendégfogadás tiltva eddig: |
| Ban visitors / Lift ban | Vendégfogadás tiltása / Tiltás feloldása |
| Reason | Indok |
| Doors | Ajtók |
| Open | Nyitás |
| Emergency release / Restore | Vészhelyzeti nyitás / Visszaállítás |
| Disable readers / Enable readers | Olvasók tiltása / Olvasók engedélyezése |
| Normal / Held open / Reader disabled | Normál / Nyitva tartva / Olvasó tiltva |
| Live events | Élő események |
| Entry / Exit / Pass | Bejárat / Kijárat / Áthaladás |
| Denied / Path error | Elutasítva / Útvonal hiba |
| Unknown card | Ismeretlen kártya |
| Cards | Kártyák |
| Add card / Read card | Új kártya / Kártya beolvasása |
| Edit code / Change access / Delete | Kód módosítása / Jogosultság módosítása / Törlés |
| PERMANENT / TEMPORARY | Állandó / Ideiglenes |
| ALL / F_ONLY / L_ONLY / NONE | Mindenhova / Csak F kapu / Csak L kapu / Nincs jog |
| Import from Excel | Importálás Excelből |
| Send to controllers | Küldés a vezérlőkre |
| Changes not yet sent to the controllers | A változások még nincsenek elküldve a vezérlőkre |
| Visits / Events / Log | Látogatások / Események / Napló |
| Controllers / Online / Offline | Vezérlők / Elérhető / Nem elérhető |
| Sync clocks now | Órák szinkronizálása |
| Users / Settings | Felhasználók / Beállítások |
| Backup now | Mentés most |
| COM1 unavailable | A COM1 port nem elérhető |
