# Decisions

Choices made where the specification (`docs/dev/02_Development_Spec.md`) leaves something open, and every disagreement found between the attached files. Nothing here changes a frame, a payload or the order of frames sent to the controllers.

## Disagreements between the files

| # | Files | Difference | Resolution |
| --- | --- | --- | --- |
| 1 | `04_Door_Control_Findings.md` vs spec section 6 | None found in frames or order: spec 6 already follows the findings (gate commands write every door of the controller in ascending order, func 02/03 for permanent open, no status read after a command). | No change. |
| 2 | `04_Door_Control_Findings.md` section 7 item 6 vs spec section 4 | Legacy `hdr` values come from two counters; v1 uses one counter. | Spec wins (the controller only echoes `hdr`); tests compare frames with the vector's `hdr`. |
| 3 | User guide appendix vs the owner's wish for short texts | The appendix lists both "Card (free temporary)" and "Card", "Host (search by name or room)" and "Host", "Card code (free PERMANENT cards)" and "Card code (field)", "Reason (required)". | The short labels of the same appendix are used (Card / Kártya, Host / Vendégfogadó, Card code / Kártyakód, Reason / Indok); password and log-days labels have no parenthesised remarks either. |
| 4 | `docs/dev/assets/ui_mockup.html` vs spec 9/10 | Mockup shows a text room field, no Validity tick box, Hungarian Log page, short dates. | Spec wins (searchable room dropdown, Validity tick box, English Log page, `YYYY-MM-DD HH:mm`). |

## Driver (`src/Jantar.Driver`)

1. `FindCard`: the address range `080000`-`091A00` is taken inclusive, as written. A reply that is not 3 bytes (for example an ACK) is a protocol error; a 3-byte reply outside the table is "not found".
2. `CardRecord`: the expiry date is written only when `ExpiryCheck` is true (spec 4: `00 00` when the flag is off).
3. An impossible date (month 0, day 0, hour > 23 ...) in an event record gives the event the zero time `1899-12-30 00:00:00` and a level 1 log line with its bytes, as the legacy program does. In the status block it stays a `JantarProtocolException`. Never seen in the captured data.
4. A data reply with `len` = 0 is treated like an ACK by `GetEvents` (state null, flags reset to `20`).
5. Argument checks before anything is sent: RFID and addresses fit in 3 bytes, `ReadMemory` length 1-71, `SetClock` year 2000-2255, payload length fits 16 bits.
6. Level 10 "byte timing": each RX line carries the milliseconds from the end of the write to the last byte received.
7. Event code byte: split as in the legacy program (spec 4), so CardX is stored as 16. The button number is dropped; bit 7 was off in all 134 captured raw events.

## Hardware worker and services (`src/JantarAC.Service/Hardware`)

1. Online state starts "unknown"; the first good reply writes `CONTROLLER_ONLINE` once per controller and service start; a controller that never answers becomes OFFLINE after 3 failures.
2. COM1 loss writes one `COM_LOST` row (place `COM1`) and no `CONTROLLER_OFFLINE` rows; a failed reopen is logged at level 3; a port missing at startup writes `COM_LOST` once.
3. While COM1 is down, queued jobs still run and fail at once with a port error without touching the port (check-in and anti-passback write `HW_WRITE_FAILED`, door commands write their audit row with ok = 0).
4. Anti-passback "record mismatch" is logged and audited as `HW_WRITE_FAILED` ("any failure" in spec 6); "card not on controller" is logged at level 1 without an audit row, for anti-passback and check-in alike.
5. Enrollment: a reader on a switched-off controller gives `409 error.controller_disabled`; a cancel writes no `CARD_READ` row; the 30 s start after the first clear-last-card; the next status read is queued 400 ms after the previous one ended; enrollment status reads also refresh the door state, clock and model.
6. Full download: one job per controller, the next queued when the previous ends; the step file and the card table are prepared before the first frame (a bad file sends nothing); a non-hardware failure is reported as `error.hw_protocol` (only three keys exist); an unknown id gives `404 error.not_found`, a switched-off id `409 error.controller_disabled`; an empty list with nothing pending answers 202 and does nothing; `download` progress during the card table is sent when the percent changes, not per chunk.
7. The startup and the 60 s status reads are one priority-5 job covering all enabled controllers.
8. A door command whose controller is switched off after the API accepted it sends nothing and writes its audit row with ok = 0, details `error.controller_disabled`.
9. Polls run back to back like the legacy service; when every enabled controller is offline and waiting its 5 s, the worker waits 20 ms between checks.
10. Timings (5 s, 10 s, 300 s, 60 s, 400 ms, 30 s) are fixed values in the code; they are internal properties only so that tests can shorten them. There is no test mode in the service.
11. Gate and reader commands: at most 3 attempts per door, as in the legacy program. Each attempt has the same payload with the next `hdr`. No second attempt when COM1 is lost. Three failed attempts in a row also make the controller OFFLINE (spec 6). All other writes are still tried once.
12. Events with the zero time: the unique key (controller, time, reader, code, card) keeps only one event of the same card, reader and code; every such event is in the technical log with its bytes.

## Web layer, jobs, import (`src/JantarAC.Service/Web`, `Jobs`, `Import`)

1. Pages: `/` redirects to `/login.html`, `/index.html` (PORTA) or `/admin.html` (ADMIN); opening the other role's page or the login page while logged in redirects to the own page. `/api/*` never redirects: 401 `error.unauthorized` / 403 `error.forbidden`.
2. An unknown `/api` path gives 404 `error.not_found` for a logged-in user, 401 otherwise.
3. JSON is snake_case; `GET /api/residents` also returns `note` (the resident edit dialog needs it).
4. Audit rows are written after the data transaction commits; `Audit.Write` logs (level 1) and swallows its own failure so that a failed audit insert never undoes a business action.
5. Manual resident room must match a room name exactly (dropdown, `400 error.invalid` detail `room`); the Excel import matches trimmed and case-insensitive and stores the room-list spelling (spec 12).
6. Excel import: multipart field `file`, anything else `400 error.invalid` detail `file`; a missing header column gives `error.invalid` detail `1`; numeric cells (`123`, `123.0`) are accepted for `code` and `rfid`; a blank room gives `error.import_room`; a resident `card_code` already used by an earlier row of the same file gives `error.import_card_code`.
7. Settings: numbers or strings are accepted in JSON and stored as text (`log_keep_days` normalised, `007` -> `7`); one invalid or unknown key rejects the whole PUT.
8. Daily backup: runs when `backup_time` falls between the previous minute check and this one and no backup ran that day; a backup at startup (newest older than 24 h) counts as that day's run. Backup and Keys folders are `Backup` and `Keys` next to the database file (`C:\ProgramData\JantarAC\...` with the shipped `appsettings.json`).
9. `init-admin` exit codes: 0 created, 1 username exists, 2 no console input or empty username. A missing `rooms.txt` prints a warning (and an error in the log) but does not stop the command.
10. The service's own technical log is the only log: ASP.NET Core's default logging providers are removed, so the files contain only the lines of spec section 13.

## UI (`src/JantarAC.Service/wwwroot`)

1. Extra i18n keys: `enroll.card_exists` ("Card already registered, code {code}") for the card read, while `error.card_exists` stays the API 409 text; `error.network` and `error.unknown` for an unreachable server and an unexpected reply.
2. Import errors show "Row n: <error text>" (detail = Excel row).
3. The language switch calls `PUT /api/me/lang`, stores the language in the browser and reloads the page. The login page uses the language last used in that browser, English by default.
4. All date-times are shown as `YYYY-MM-DD HH:mm`, the live event list included.
5. A visit row is red when its departure date-time has passed (re-checked every 30 s); the controller checks only the date.
6. The "Changes not yet sent" banner counts only enabled controllers, because a switched-off one cannot be sent to.
7. Send dialog: **Start** is grey while nothing is ticked (an empty list would mean "all pending" on the server).
8. **Read at** is a split button: the main part starts the read at the chosen reader, `▾` opens the reader list; closing the dialog during a read cancels it.
9. The resident card picker loads all card pages (at most 3008 cards) and lists PERMANENT cards without a resident, the resident's own card and "none".
10. Photo: scaled to at most 400 x 400 without upscaling, JPEG 0.85; if the result is still over 150 KB the quality is lowered step by step (down to about 0.35) before upload.
11. Server-paged lists (Cards, Visits, Log) sort the loaded page in the browser; the server order is code (Cards) and newest first (Visits, Log), as the API defines no sort parameter.
12. The Log page has a Refresh button, because it does not update live; its action filter is grouped into passages and actions.
13. Dialogs dim the page behind them with a light backdrop (no shadow other than under the dialog itself).
14. Open guest cards per host (`open_day`, `open_night` of `GET /api/residents`) are shown in the host picker, the FrontDESK resident panel and the Admin resident list. The limit of 3 DAY and 1 NIGHT is a fixed UI constant, not a setting; reaching it for the chosen type shows a red bar and never blocks **Save**.
15. The Hungarian term for host is "Vendégfogadó" (owner's choice); English stays "Host".
16. Event names: Expired (41) and CardX (16) are red in the live events and have their own filter entry on the Log page; Reset (20), DC on (22), DC off (23) and Battery off (24) have a name and a filter entry, but are not red in the live events. The Log page shows every event other than 1, 2 and 3 in red (`v_log`, `ok`), as before.

## Legacy program (static analysis, 22 Dec 2026)

Taken from the code of `TiranServiceV6.exe`, `Tiran1.exe` and `FrontDesk.exe` and from the default database `TIRAN.GDB` of the legacy installer. Nothing was run; none of it was tried on a real controller.

| Topic | Legacy behaviour | v1 |
| --- | --- | --- |
| Event with an impossible time | Logged, stored with zero time, batch confirmed | Same |
| Event code byte | Bit 7 on: button number and 3-bit code; 5 is 13, 0 with a button is 16 | Same, without the button |
| Event names | Table `SMALL`: 13 Error, 14 Path error, 16 CardX, 20 Reset, 22 DC On, 23 DC Off, 24 Batt off, 37 Felh.8, 41 Expired | Named in spec 3 |
| Gate and reader commands | At most 3 attempts | Same |
| Single reader disable | Same frame for one door | Same |
| COM1 loss | Port reopened after more than 1000 failed replies in a row | Reopened every 10 s |
| Controller loss | Polled in every round | OFFLINE after 3 failures, polled every 5 s |
| Clock sync | `TimeSync = 300` | 300 s |
