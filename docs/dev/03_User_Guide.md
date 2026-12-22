# Jantar access control v1 – user guide

Version 1.2 (final) · 19 Dec 2026 · Companion files: `01_System_Setup.md`, `02_Development_Spec.md`, `assets/ui_mockup.html` (pictures of every screen)

This guide is for the reception staff (role PORTA) and the administrators (role ADMIN). The program is called **KDNP Porta modul** (version v1.0). It covers starting the system, daily reception work, card and resident administration, and what to do when something does not work. Installation and cutover are in `01_System_Setup.md`.

## 1. Overview

- The system runs as a Windows service on the reception PC and starts by itself when the PC starts. The user interface opens with the desktop shortcut **KDNP Porta modul**.
- The gates and the key pickup reader decide access on their own. They keep working, and store passages, even when the PC is off; the passages appear in the system when it runs again.
- **PORTA** (reception) works on the FrontDESK screen: the Visitors and Residents tabs and the **Control** menu: visitors in and out, gate and reader commands, visitor bans, live events.
- **ADMIN** works on the administration pages: cards, residents, visits, log, controllers, users and settings; ADMIN sends changes to the gates and is the only one who sets passwords. Reception work (check-in, Control menu, bans) is done with a PORTA account.

### Words used

| Word | Meaning |
| --- | --- |
| Card code | The 4-digit number printed on the card. This is the number you see and type everywhere. |
| RFID number | The number stored inside the card. You only see it when you add a card. |
| PERMANENT card | A resident's card |
| TEMPORARY card | A visitor or worker card, handed out at reception |
| Access level | ALL (everywhere), F_ONLY (F gate and key pickup), L_ONLY (L gate and key pickup), NONE (nowhere) |
| Send to controllers | Writing the card list into the gates. Needed after a card is added, deleted or its access is changed. |

## 2. Starting and logging in

1. Double-click **KDNP Porta modul** on the desktop.
2. Enter your username and password, then **Log in**. Reception users get the FrontDESK screen, administrators the administration pages.
3. The screen has:
   - at the top a dark bar with the logo; for reception the **Control** menu; on the right a round icon with **P** (reception) or **A** (administrator). The icon opens a small menu: **Language: EN / HU** and **Log out**;
   - at the bottom a bar with the program name **KDNP Porta modul v1.0** and the current date and time;
   - a red bar "COM1 unavailable" under the top bar if the PC cannot reach the gates; Control commands do not work then.

There is no password change for users: if you forget your password, or want a new one, ask an administrator (Admin > Users > **Set password**).

A PORTA (reception) session stays open until **Log out**, also across shifts and PC restarts; it never expires by itself. An ADMIN session ends after 12 hours of inactivity. Log out when you leave the PC with ADMIN rights.

## 3. Visitors tab

### Visitors

The main table lists every visitor and worker who has a card: card code, name, category, host and room, day or night visit, arrival, departure, note. A visit without an end date shows "no end" and is never red. A red row means the departure time has passed: the card no longer opens the gates after that day, and the person should return it. Type a card code or name in the filter box to find a row.

### Checking a visitor in

1. Press **New check-in**.
2. At the top choose **VISITOR** (a resident's guest) or **WORKER** (a worker with no host). VISITOR is preselected.
3. Fill in the form:

| Field | VISITOR | WORKER | Notes |
| --- | --- | --- | --- |
| Card | required | required | Only free visitor cards are listed, by card code |
| Name | required | required | The person's name |
| Host | required | - | Open the list or type part of a name or room number (see below) |
| Visit type | required | - | The DAY / NIGHT switch; DAY is preselected |
| Arrival | required | required | Filled with the time the form opened; can be changed |
| Validity | optional | optional | The **Validity** box is ticked by default, with the departure next to it: arrival + 1 day, can be changed. The card works until the end of that day. Untick it when a card is given out for several occasions: the card then works until you check the visit out. |
| Note | optional | optional | Free text |

4. Press **Save**. The visit appears in the table and the card works at once at all gates.

If the message "Card no longer free" appears, another user has just given out that card: choose another one.

### Choosing the host

Each resident in the host list shows name, room and the number of visits received in the last 30 days, and how many guest cards are out for them now, for example `Szabó Éva · L601 · 3 visits / 30 days · Now: 2 day, 0 night`.

A resident who is banned from receiving visitors shows a red badge "No visitors until YYYY-MM-DD". When you choose such a resident, a red bar under the field shows the end date and the reason. This is a warning only: the system still lets you save the visit, and the decision is yours.

A resident may have at most 3 day and 1 night guest cards out at once. If the chosen resident already has 3 day cards and you choose DAY, or 1 night card and you choose NIGHT, a red bar shows "Limit reached: max 3 day and 1 night guest cards". This is also only a warning.

### Checking a visitor out

When the person returns the card, press **Check out** in their row and confirm. The card stops working at once and is free for the next visitor. A wrong check-in is corrected by checking the visit out and checking it in again.

### Control menu (gates and readers)

**Control** in the top bar opens the gate and reader commands. A click acts at once, without a question. Every command is recorded with your name.

| Group | Row | What it does |
| --- | --- | --- |
| Gate F, Gate L | **One-time open** | Releases the gate once in both directions (about 1 second). |
| Gate F, Gate L | **Permanent open** (switch) | On: the gate stays open in both directions until you switch it off. Off: back to normal. |
| Gate F, Gate L | **In reader disabled**, **Out reader disabled** (switches) | On: that one reader refuses every card (the event shows "Reader disabled"). Off: it works again. |
| Key pickup | **Reader disabled** (switch) | The same for the key pickup reader. The key pickup has no open command. |

The switches always show the real state of the gates. If a gate's rows are grey, an administrator has switched that controller off.

### Live events

The bottom panel shows the last 50 passages, newest first: time, reader, event, card code, name. Red rows are refused cards:

| Event | Meaning | What to do |
| --- | --- | --- |
| Entry, Exit, Pass | Allowed | - |
| Denied | The card has no access here | Check the card's access level or the visit |
| Expired | A visitor card is past its departure date | Check the visit; if needed check out and check in again |
| CardX | The controller did not accept the card | Read the card again; if it repeats, hand it to an administrator |
| Path error | Anti-passback: the card entered at one gate and tries to enter again without exiting | The person must exit first, or use **One-time open** if it is justified |
| Reader disabled | That reader is switched off in the Control menu | Switch **... reader disabled** off when appropriate |
| Unknown card | The card is not in the system | Hand it to an administrator |

Reset, DC on, DC off and Battery off are not passages: the controller restarted, or its power supply changed. If they repeat, tell the administrator.

An event dated 1899-12-30 came from a controller with a wrong time in the record; the passage itself is real.

## 4. Residents tab

At the top two counters show how many residents are inside: **F side inside** and **L side inside**. A resident counts on the side of the gate where they last entered; after an exit at either gate they are outside. The counters are totals only; the list does not show where each resident is. Passages made while a card was not yet in the system, or through an opened gate without a card, are not seen, so the counters are a good estimate, not a head count.

Search by name, room or card code. The table shows photo, name, room, card code and any visitor ban. Click a row: the large photo, the guest cards out now and the button **Ban visitors** appear below the list.

Reception cannot change resident data, with one exception: the visitor ban.

- **Ban visitors**: the end date is filled with today + 1 month (can be changed, not to a past day); the reason is required. **Save**. The ban ends by itself after the end date; it cannot be lifted earlier. Setting a new ban replaces the old end date and reason.

A ban never blocks a check-in; it only shows the warning described in section 3.

## 5. Administration (ADMIN)

An administrator lands on these pages after login. The menu on the left has **Cards**, **Residents**, **Visits**, **Log**, **Controllers**, **Users** and **Settings**. While changes wait to be sent to the gates, every page shows the bar "Changes not yet sent to the controllers" with **Send to controllers**.

All lists work the same way: click a row to select it; **New** opens an empty dialog, **Edit** (or a double click on the row) opens the selected row in the same dialog; **Edit** and **Delete** are grey until a row is selected. Every delete asks for confirmation.

### Cards

The list shows card code, RFID number (decimal and hex), type and access level.

- **New** card:
  1. Card code: the 4 digits printed on the card. Each code can exist only once.
  2. RFID number: choose the reader in **Read at** (default: key pickup), click it and hold the card to that reader. The number fills in within a second. If nothing happens in 30 seconds, the read stops; try again. The number can also be typed as a decimal number.
  3. Type: PERMANENT for a resident, TEMPORARY for a visitor card.
  4. Access: ALL unless there is a reason for another level.
  5. **Save**, then **Send to controllers** (the card works only after that).
- **Edit**: the same dialog. A change of the RFID number, type or access needs **Send to controllers**; a change of the code alone does not. The type cannot be changed while a resident or a visitor holds the card.
- **Delete** a broken or lost card: not possible while a resident or an open visit holds it (the message shows who). Then **Send to controllers**.
- **Go to holder**: for a resident's card, opens the Residents page with that resident selected.
- **Import from Excel**: see section 6.

If **Read at** says "Card already registered", the card is already in the system with the code shown.

### Residents

The list shows photo, name, room, card code, the visits received in the last 30 days and the guest cards out now.

- **New / Edit**: photo, name, room (choose it from the room list: open the list or type part of the name, for example `L601`; other values cannot be entered), card code (a free PERMANENT card, chosen by code), note. The visitor ban is not set here but by reception on the Residents tab (section 4). The photo is resized automatically before upload.
- **Delete** when a resident moves out: the card becomes free; the history keeps the name.
- Resident changes never need **Send to controllers**: the gates only know cards.
- **Import from Excel**: see section 6.

### Send to controllers

Press **Send to controllers** after adding, deleting or changing cards. You can collect several changes and send once. A window lists the controllers, with the ones that have waiting changes ticked; **Start** sends to the ticked ones and shows a progress bar and the result for each.

- Each gate refuses cards for about 20 seconds while its card list is rewritten; the three controllers are done one after the other (about 1 minute in total). Choose a quiet moment.
- If a controller fails (for example it is offline), it stays amber on the Controllers page; send again when it is online.

### Visits

Every visit ever registered, with filters (dates, category, open only, text). Open visits can be checked out here.

### Log

The Log page is always in English, whatever language you chose. One list of everything that happened, newest first: passages (name, card code, gate) and actions (who did what: logins, check-ins and check-outs, door commands, card reads, card and resident changes, bans, imports, sends to controllers, settings changes, backups, controllers going offline). Failed or refused rows are red. This is also the history of all passages. Filter by date, type, action (for example Denied) or text (name, card code, user, gate), for example to answer "who opened the F gate yesterday" or "when did card 0123 go in and out".

### Controllers

This is the only place that shows whether each controller answers (the red bar "COM1 unavailable" appears on every page when the PC cannot reach the bus). For each controller: state (green online, amber changes waiting, red offline, grey switched off), time of the last answer, controller clock, model, changes waiting, and the **Enabled** switch. Switch a controller off only when it is removed or broken for a longer time: the system then leaves it alone (no events, no writes, no sending, its rows in the reception Control menu are grey) and its state is grey; the gate itself keeps working with the cards stored in it. When you switch it on again, press **Send to controllers**. **Sync clocks now** sets all controller clocks to the PC time (this also happens automatically every 5 minutes). **Send to controllers** sends to all controllers with waiting changes, or to one chosen controller.

### Users

**New** user (username, name, role PORTA or ADMIN, initial password of at least 8 characters); **Edit** name, role or active state; **Set password** gives the selected user a new password (at least 8 characters). Users cannot change their own password; an administrator sets it here, also for administrators. The last active ADMIN cannot be deactivated. Deactivate users who leave instead of deleting them, so the log keeps their name.

### Settings

| Setting | Default | Meaning |
| --- | --- | --- |
| Backup time | 02:30 | Daily backup to `C:\ProgramData\JantarAC\Backup`; backups are kept 30 days |
| Log level | 3 | Detail of the technical log files: 0, 1, 3 or 10 (section 7) |
| Log days | 30 | Days the technical log files are kept |

**Backup now** makes a backup at once; the list below it shows the existing backups.

## 6. Excel import

Use an `.xlsx` file. The first row holds the column names, in any order; each further row is one card or one resident. The import stops at the first row whose first cell is empty. There is no preview: all rows are saved, or, if one row is wrong (for example an RFID number that already exists), none is saved and the message shows the row number.

| Import | Columns | Values |
| --- | --- | --- |
| Cards | `code`, `rfid`, `type`, `access` | code: the 4-digit card code (missing leading zeros are added); rfid: decimal number; type: PERMANENT or TEMPORARY; access: ALL, F_ONLY, L_ONLY or NONE (empty = ALL) |
| Residents | `name`, `room`, `card_code` | room: exactly one of the site's rooms (the list in the room dropdown, for example `L601`, `FB2`, `LMozgássérült`; upper / lower case does not matter); a room not on the list stops the import and shows the row number. card_code: the 4-digit code of an existing PERMANENT card without a resident, or empty. The code is the link between the resident and the card; if no such card has that code, the import stops and shows the row number |

After a card import, press **Send to controllers**. Import the cards before the residents that use them.

## 7. Operation and troubleshooting

### Regular tasks

| When | Task |
| --- | --- |
| Every day (ADMIN) | Admin > Controllers: all three controllers are green. |
| Every morning | Check the red rows in Active visits and ask for the cards back. |
| Weekly | Admin > Settings: the newest backup is from last night. Copy one backup to another medium. |
| After card changes | Make sure the bar "Changes not yet sent to the controllers" is gone (Send to controllers). |

### Problems

| Symptom | Cause | What to do |
| --- | --- | --- |
| A controller is red on Admin > Controllers | The controller does not answer (power, cable, bus) | Check the controller's power and the bus cable. The gate still works on its own; passages are collected when it is back. Changes made meanwhile: send to controllers when it is green again. |
| Red bar "COM1 unavailable" | The PC cannot open the serial port (cable or adapter unplugged, another program uses COM1) | Check the cable or USB adapter. The system retries every 10 seconds by itself. |
| The page does not open | The service is not running | Windows Services: start "Jantar Access Control". If it stops again, call the administrator with the log file of the day. |
| A new card does not work | Not yet sent to the controllers | Admin: **Send to controllers** |
| A visitor card does not work | Departure date passed (only when Validity was ticked), or the visit is checked out, or the controller was offline during check-in | Check the visit; if needed check out and check in again |
| Every card is refused at one reader with "Reader disabled" | That reader is switched off in the Control menu | Control: switch the reader's **... reader disabled** off |
| A resident card is refused with "Path error" | Anti-passback | The person must exit through a gate first; or use Control > **One-time open** |
| A controller stays amber after sending | That controller failed during sending | Wait until it is green, then send again |
| Read at finds nothing | The card was not held to the chosen reader within 30 seconds | Choose the right reader and try again |

### Collecting information for support

1. Admin > Settings: set **Log level** to 10.
2. Reproduce the problem.
3. Set **Log level** back to 3 (level 10 writes several hundred MB per hour).
4. Send the file `C:\ProgramData\JantarAC\Logs\service-YYYYMMDD.log` of that day, with the time of the problem.

### Restoring a backup

Restoring needs Windows administrator rights; follow `01_System_Setup.md`, section 8.

## Appendix: Hungarian labels

The Hungarian language file uses these labels. They follow the approved design (`assets/ui_mockup.html`); where the mockup still shows an English word (for example the Admin menu), this table wins. The Log page and all logs are never translated: they are always in English, also when the language is HU (the mockup's Hungarian Log page is only a sketch).

| English | Hungarian |
| --- | --- |
| KDNP Porta modul (app name, not translated) | KDNP Porta modul |
| Username / Password | Felhasználónév / Jelszó |
| Log in / Log out | Belépés / Kilépés |
| Wrong username or password | Hibás felhasználónév vagy jelszó |
| Language | Nyelv |
| Control | Vezérlés |
| Gate F / Gate L / Key pickup | Kapu F / Kapu L / Kulcsfelvétel |
| Controller names (`controller.1-3`): F gate / L gate / Key pickup | F kapu / L kapu / Kulcsfelvétel |
| Reader names (`reader.1-5`): F gate - IN / F gate - OUT / L gate - IN / L gate - OUT / Key pickup | F kapu be / F kapu ki / L kapu be / L kapu ki / Kulcsfelvétel |
| One-time open | Egyszeri nyitás |
| Permanent open | Állandó nyitás |
| In reader disabled / Out reader disabled | Befelé olvasó tiltva / Kifelé olvasó tiltva |
| Reader disabled | Olvasó tiltva |
| Visitors | Vendégek |
| Residents | Lakók |
| New check-in | Új belépés |
| Filter: card code or name | Szűrő: kód vagy név |
| VISITOR / WORKER | VENDÉG / DOLGOZÓ |
| DAY / NIGHT | NAPPALI / ÉJSZAKAI |
| Card (free temporary) | Kártya (szabad ideiglenes) |
| Card | Kártya |
| Card code (column) | Kód |
| Card code (field) | Kártyakód |
| RFID number | RFID-szám |
| Name | Név |
| Host | Vendégfogadó |
| Host (search by name or room) | Vendégfogadó (keresés névre vagy szobára) |
| Room | Szoba |
| Visit type | Típus |
| Category | Kategória |
| Arrival / Departure | Érkezés / Távozás |
| Validity | Érvényesség |
| no end | nincs lejárat |
| Note | Megjegyzés |
| Save / Cancel / Close | Mentés / Mégse / Bezárás |
| Check out | Kiléptet |
| Card no longer free | A kártya már nem szabad |
| n visits / 30 days | n látogatás / 30 nap |
| Now: d day, n night | Most: d nappali, n éjszakai |
| Limit reached: max 3 day and 1 night guest cards | Limit elérve: max 3 nappali és 1 éjszakai vendégkártya |
| Guest cards now (column) | Vendégkártyák most |
| No visitors until {date}: {reason} | Vendégfogadás tiltva {date}-ig: {reason} |
| Ban visitors | Vendégfogadás tiltása |
| Ban end date | Tiltás vége |
| Reason (required) | Indok (kötelező) |
| The ban cannot be lifted; it ends by itself on the end date. A new ban overwrites the previous one. | A tiltás nem oldható fel, a végdátumon lejár. Új tiltás felülírja az előzőt. |
| Ban (column) | Tiltás |
| F side inside / L side inside | F oldalon bent / L oldalon bent |
| Search: name, room, card code | Keresés: név, szoba, kártyakód |
| Photo / Remove photo | Fotó / Fotó törlése |
| Live events | Élő események |
| Entry / Exit / Pass | Bejárat / Kijárat / Áthaladás |
| Denied / Path error | Elutasítva / Útvonal hiba |
| Reader disabled / Expired / CardX | Olvasó tiltva / Lejárt kártya / CardX |
| Reset / DC on / DC off / Battery off | Újraindulás / Táp be / Táp ki / Akkumulátor ki |
| Unknown card | Ismeretlen kártya |
| Cards / Residents / Visits / Log / Controllers / Users / Settings (Admin menu) | Kártyák / Lakók / Látogatások / Napló / Vezérlők / Felhasználók / Beállítások |
| New / Edit / Delete | Új / Szerkesztés / Törlés |
| Search | Keresés |
| Go to holder | Ugrás birtokosra |
| New card / Edit card | Új kártya / Kártya szerkesztése |
| Read at: {reader} | Olvasás: {reader} |
| RFID (dec / hex) | RFID (dec / hex) |
| Type / Access | Típus / Hozzáférés |
| PERMANENT / TEMPORARY | Állandó / Ideiglenes |
| ALL / F_ONLY / L_ONLY / NONE | Mindenhova / Csak F kapu / Csak L kapu / Nincs jog |
| Import from Excel | Excel import |
| New resident / Edit resident | Új lakó / Lakó szerkesztése |
| Card code (free PERMANENT cards) | Kártyakód (szabad, állandó kártyák) |
| Visits in 30 days | Vendégek 30 napban |
| Date from / to | Dátum -tól / -ig |
| Open only | Csak nyitott |
| Check-out time / Checked in by | Kilépés / Rögzítette |
| Send to controllers | Küldés a vezérlőkre |
| Start | Indítás |
| Changes not yet sent to the controllers | Változások még nincsenek elküldve a vezérlőkre |
| Cards are refused at that controller for about 20 seconds while its card table is rewritten. | A kártyákat a vezérlők kb. 20 másodpercig elutasítják, amíg a kártyatábla íródik. |
| Name / Address / State / Last reply / Download pending / Enabled (Controllers columns) | Név / Cím / Állapot / Utolsó válasz / Letöltés vár / Engedélyezve |
| online / offline / download pending / switched off | online / nem elérhető / letöltésre vár / kikapcsolva |
| Sync clocks now | Órák szinkronizálása |
| Username / Role / Active | Felhasználónév / Szerep / Aktív |
| New user | Új felhasználó |
| Initial password (min. 8 characters) | Kezdő jelszó (min. 8 karakter) |
| Set password | Jelszó beállítása |
| Daily backup time / Log level / Log files kept (days) | Napi mentés ideje / Naplószint / Naplófájlok megőrzése (nap) |
| Backup now / Backups | Biztonsági mentés most / Mentések |
| Yes / No | Igen / Nem |
| COM1 unavailable | A COM1 port nem elérhető |
