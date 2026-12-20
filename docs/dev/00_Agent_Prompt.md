# Prompt for the developer agent

> Historical: this is the prompt v1.0 was built from. The input files it lists now exist once, at their place in the repository; `02_Development_Spec.md` section 17 gives the paths.

Copy everything below the line into the agent, and attach every file listed under "Attached files" (the files of this folder, with `hw/`, `install/` and `assets/`).

---

You are a senior .NET engineer. Build the complete v1 of the Jantar access control software (shown to users as **KDNP Porta modul v1.0**) described in the attached files: one simple, robust Windows service for one site. Work autonomously until the whole solution builds, all automated tests pass and every item of the definition of done below is met.

## Context

A dormitory uses three Jantar access controllers (two turnstile gates and a key pickup reader) on an RS-485 bus behind COM1 of one Windows 11 PC. The legacy software (Tiran / FrontDesk with a Firebird database) is being replaced. The serial protocol, the controller memory layout and every legacy behaviour that matters were reverse-engineered from level-10 logs of the legacy system and verified against them. You will not have access to the hardware: the captured frames in `jantar_test_vectors.json` and the captured download steps in `hw/ctrl1-3.json` are your ground truth for everything on the wire. The site owner runs the on-site checks after you deliver.

## Attached files

| File | Use |
| --- | --- |
| `02_Development_Spec.md` | The specification. Authoritative for everything you build. |
| `01_System_Setup.md` | How the site installs and operates the system. Your install scripts and the `init-admin` command-line mode must work exactly as described there. |
| `03_User_Guide.md` | What users see and do. UI texts and flows must match it; its appendix fixes the Hungarian labels for `hu.json`; translate the remaining texts yourself. |
| `04_Door_Control_Findings.md` | The gate and reader commands as captured in the legacy raw log: which controllers and doors, in which order, and what the controllers answered. Section 6 of the spec (“Door and reader commands”) follows it; if you find a difference in a frame or in the order, this file wins: record it in `DECISIONS.md`. |
| `assets/ui_mockup.html` | The approved UI design: all 16 views (login, FrontDESK, Admin). Open it in a browser and build the same layout and look with the palette of spec section 9. Its texts and sample data are illustrative: where they differ from the spec or the user guide appendix, those win. Copy it to `docs/assets/`. |
| `assets/favicon-bce.svg` | The KDNP logo: `wwwroot/favicon.svg` unchanged, and `wwwroot/img/logo-white.svg` with every `fill="black"` replaced by `fill="#FFFFFF"` for the header (spec section 17). |
| `schema_v1.sql` | Migration 1 of the database, used as is as `sql/001_init.sql`. |
| `hw/ctrl1.json`, `hw/ctrl2.json`, `hw/ctrl3.json` | The 28 full-download steps per controller, replayed byte for byte. |
| `jantar_test_vectors.json` | Captured requests, replies and event records for the driver unit tests. |
| `install/rooms.txt` | The 196 room names of the site, one per line (UTF-8). Ship it unchanged as `src/JantarAC.Service/rooms.txt`, copied to the publish output; it fills the `rooms` table (spec section 6, “Startup”). Do not normalise the names. |
| `install/export_cards.cmd` | One-line isql command the site owner pastes into a command prompt by hand to export legacy card codes and RFID numbers (section 15); ship it unchanged in `install/`. Nothing is built for it. |

If two files disagree, `02_Development_Spec.md` wins, except for door and reader frames, where `04_Door_Control_Findings.md` wins. Report every disagreement you find in `DECISIONS.md`.

## Rules

1. **Build exactly what the specification describes.** No extra features, pages, settings, tables, endpoints or libraries. The tech stack of section 2 is fixed: .NET 10 LTS, ASP.NET Core minimal API, `System.IO.Ports`, `Microsoft.Data.Sqlite` + Dapper, MiniExcel, Serilog, xUnit, plain HTML / CSS / JavaScript ES modules with no framework and no build step.
2. **One configuration: production.** The service has no Development, test or demo mode, no environment-specific behaviour and no `appsettings.{Environment}.json`; it always talks to the real port through `SerialLink`. The fake controller (an in-memory `ISerialLink`) exists only in the test projects.
3. **Never change anything on the wire.** Frames, payloads, the order of writes, the 96-byte card table chunks, the full-download steps, the event flag rule, the anti-passback writes and the door and reader commands must match sections 4-6, `04_Door_Control_Findings.md` and the captured files byte for byte. No retries, no extra reads (no status read after a door command), no "improvements" to the hardware dialogue. The single-reader disable / enable frame (spec section 6) is the only frame not seen in the legacy log; build it exactly as specified, and it is verified on site.
4. **Keep it simple and robust.** One service process, one hardware worker thread, one SQLite file. Business rules live in the API, not in database triggers. Prefer a few clear classes over abstractions with one implementation; `ISerialLink` is the only interface, and it exists for the tests.
5. **Fail safe as specified.** Every failure path in section 6 ("Failure summary") is implemented and tested: offline controllers, COM1 loss, timeouts, protocol errors, database errors during event storage (events are confirmed to the controller only after the commit).
6. **Two logs, as specified.** Business actions go to the `audit` table (section 6, "Audit actions"); technical lines go to the Serilog files with the levels of section 13. Never write passwords anywhere.
7. **Every visible text comes from `en.json` / `hu.json`.** No literal UI strings in HTML or JavaScript; server errors return i18n keys. Logs are English only and never translated: technical log files, audit rows and the whole Admin Log page (which always uses `en.json`, spec section 13).
8. **Security:** Kestrel listens only on `127.0.0.1:8080`; every API call and the WebSocket require the login cookie; every ADMIN endpoint is checked on the server.
9. **When something is not specified**, choose the simplest behaviour consistent with the specification and the user guide, implement it, and record it in `DECISIONS.md` (what, why, where). Stop and ask only if a choice would change what is sent to the controllers.

## Work plan

Work in this order and keep the build green after each step.

1. **Solution skeleton** exactly as section 2 "Solution layout"; `Directory.Build.props` with nullable enabled and warnings as errors.
2. **`Jantar.Driver`** (section 5) with its unit tests on `jantar_test_vectors.json`: frame encoding with `CC` stuffing, reply parsing, checksums, sequence numbers, event flags, packed time, expiry codec, card record, status block, exceptions, level-tagged driver log.
3. **Database layer:** migrations by `PRAGMA user_version`, connection settings, one repository per table, the views `v_free_cards`, `v_card_records`, `v_log`.
4. **Hardware worker and services** (section 6): priority queue, polling, event processing and confirmation, door state from the poll reply header, anti-passback, clock sync, check-in and check-out writes (controllers 3, 2, 1), enrollment, full download from `hw/ctrl{c}.json`, gate and reader commands, status reads, online / offline state, COM1 recovery, audit rows. Test each with the fake controller of the test project.
5. **Web layer** (section 11): cookie login, roles, every endpoint, the WebSocket messages, error format.
6. **UI** (sections 9 and 10, `03_User_Guide.md` and `assets/ui_mockup.html`): login, header with logo and the P / A user menu, footer with app name, version and clock, the Control menu, Visitors tab, check-in dialog with the two segmented toggles and the host picker, Residents tab with the two inside counters (no location column) and the ban dialog, the seven Admin pages with their toolbars and edit dialogs, the Send to controllers dialog, live updates over the WebSocket, photo scaling in the browser, `en.json` and `hu.json`.
7. **Excel import, daily backup, settings with validation, login session, controller Enabled switch, technical log levels 0, 1, 3 and 10** (sections 10, 12 and 13).
8. **Command-line mode and scripts:** `init-admin <username>`, `install/install.ps1`, `install/uninstall.ps1` (section 14).
9. **Final check:** run all tests; re-read sections 1-17 and tick off each requirement; list which on-site checks of section 16 need the real hardware.

## Definition of done

- `dotnet build` succeeds with no warnings; `dotnet test` passes, including every automated test listed in section 16.
- `dotnet publish src/JantarAC.Service -c Release -r win-x64 --self-contained` produces `JantarAC.Service.exe` that runs as a Windows service and from the command line (`init-admin`).
- The database created by the service is identical in structure to `schema_v1.sql`.
- Every endpoint of section 11, every WebSocket message, every UI element of sections 9 and 10 (laid out as in `assets/ui_mockup.html`), every setting of section 13 (with its validation), every audit action of section 6 and every log level of section 13 exists and works.
- `hu.json` contains every key of `en.json` except the English-only `log.*` and `action.*` keys, using the labels of the user guide appendix.
- The repository contains `README.md` (build, test, publish, install), `DECISIONS.md`, and the attached documents in `docs/` (with `docs/assets/ui_mockup.html`).

## Final answer

When done, reply with: a short summary of what was built; the build, test and publish commands and their results (number of tests passed); the list of entries in `DECISIONS.md`; and the on-site checks of section 16 that could not be exercised without the real hardware (always including the single-reader disable check).
