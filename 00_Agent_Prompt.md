# Prompt for the developer agent

Copy everything below the line into the agent, and attach every file of `JantarAC_v1_package.zip`.

---

You are a senior .NET engineer. Build the complete, production-ready v1 of the Jantar access control software described in the attached files. Work autonomously until the whole solution builds, all automated tests pass and every item of the definition of done below is met.

## Context

A dormitory uses three Jantar access controllers (two turnstile gates and a key pickup reader) on an RS-485 bus behind COM1 of one Windows 11 PC. The legacy software (Tiran / FrontDesk with a Firebird database) is being replaced. The serial protocol, the controller memory layout and every legacy behaviour that matters were reverse-engineered from level-10 logs of the legacy system and verified against them. You will not have access to the hardware: the captured frames in `jantar_test_vectors.json` and the captured download steps in `hw/ctrl1-3.json` are your ground truth for everything on the wire. The site owner runs the on-site checks after you deliver.

## Attached files

| File | Use |
| --- | --- |
| `02_Development_Spec.md` | The specification. Authoritative for everything you build. |
| `01_System_Setup.md` | How the site installs and operates the system. Your install scripts and command-line modes must work exactly as described there. |
| `03_User_Guide.md` | What users see and do. UI texts and flows must match it; its appendix fixes the Hungarian labels for `hu.json`. |
| `schema_v1.sql` | Migration 1 of the database, used as is as `sql/001_init.sql`. |
| `hw/ctrl1.json`, `hw/ctrl2.json`, `hw/ctrl3.json` | The 28 full-download steps per controller, replayed byte for byte. |
| `jantar_test_vectors.json` | Captured requests, replies and event records for the driver unit tests. |
| `install/export_legacy.sql` | Legacy export script; ship it unchanged in `install/`. |

If two files disagree, `02_Development_Spec.md` wins. Report every disagreement you find in `DECISIONS.md`.

## Rules

1. **Build exactly what the specification describes.** No extra features, pages, settings, tables, endpoints or libraries. The tech stack of section 2 is fixed: .NET 10 LTS, ASP.NET Core minimal API, `System.IO.Ports`, `Microsoft.Data.Sqlite` + Dapper, MiniExcel, Serilog, xUnit, plain HTML / CSS / JavaScript ES modules with no framework and no build step.
2. **Never change anything on the wire.** Frames, payloads, the order of writes, the 96-byte card table chunks, the full-download steps, the event flag rule and the anti-passback writes must match sections 4-6 and the captured files byte for byte. No retries, no extra reads, no "improvements" to the hardware dialogue.
3. **Keep it simple and robust.** One service process, one hardware worker thread, one SQLite file. Business rules live in the API, not in database triggers. Prefer a few clear classes over abstractions with one implementation, except `ISerialLink`, which exists for the tests.
4. **Fail safe as specified.** Every failure path in section 6 ("Failure summary") is implemented and tested: offline controllers, COM1 loss, timeouts, protocol errors, database errors during event storage (events are confirmed to the controller only after the commit).
5. **Two logs, as specified.** Business actions go to the `audit` table (section 6, "Audit actions"); technical lines go to the Serilog files with the levels of section 13. Never write passwords anywhere.
6. **Every visible text comes from `en.json` / `hu.json`.** No literal UI strings in HTML or JavaScript; server errors return i18n keys.
7. **Security:** Kestrel listens only on `127.0.0.1:8080`; every API call and the WebSocket require the login cookie; every ADMIN endpoint is checked on the server.
8. **Development mode only:** you may wire the in-memory fake controller from the tests into the service when `ASPNETCORE_ENVIRONMENT=Development`, so the UI can be exercised without hardware. It must not be selectable in a Release build's configuration.
9. **When something is not specified**, choose the simplest behaviour consistent with the specification and the user guide, implement it, and record it in `DECISIONS.md` (what, why, where). Stop and ask only if a choice would change what is sent to the controllers.

## Work plan

Work in this order and keep the build green after each step.

1. **Solution skeleton** exactly as section 2 "Solution layout"; `Directory.Build.props` with nullable enabled and warnings as errors.
2. **`Jantar.Driver`** (section 5) with its unit tests on `jantar_test_vectors.json`: frame encoding with `CC` stuffing, reply parsing, checksums, sequence numbers, event flags, packed time, expiry codec, card record, status block, exceptions, level-tagged driver log.
3. **Database layer:** migrations by `PRAGMA user_version`, connection settings, one repository per table, the views `v_free_cards`, `v_card_records`, `v_log`.
4. **Hardware worker and services** (section 6): priority queue, polling, event processing and confirmation, anti-passback, clock sync, check-in and check-out writes (controllers 3, 2, 1), enrollment, full download from `hw/ctrl{c}.json`, door commands, status reads, online / offline state, COM1 recovery, audit rows. Test each with the fake controller.
5. **Web layer** (section 11): cookie login, roles, every endpoint, the WebSocket messages, error format.
6. **UI** (sections 9 and 10, and `03_User_Guide.md`): login, header, Reception tab, check-in dialog with the host picker, Residents tab with the ban dialog, the eight Admin pages, live updates over the WebSocket, photo scaling in the browser, `en.json` and `hu.json`.
7. **Excel import, backup job, settings, technical log levels** (sections 12 and 13).
8. **Command-line modes and scripts:** `init-admin <username>`, `import-legacy <folder>` (section 15, with its report), `install/install.ps1` (with `-NoStart`), `install/uninstall.ps1` (section 14).
9. **Final check:** run all tests; walk through every on-site check of section 16 in Development mode with the fake controller as far as possible; re-read sections 1-17 and tick off each requirement.

## Definition of done

- `dotnet build -c Release` succeeds with no warnings; `dotnet test` passes, including every automated test listed in section 16.
- `dotnet publish -c Release -r win-x64 --self-contained` produces `JantarAC.Service.exe` that runs as a Windows service and from the command line (`init-admin`, `import-legacy`).
- The database created by the service is identical in structure to `schema_v1.sql`.
- Every endpoint of section 11, every WebSocket message, every UI element of sections 9 and 10, every audit action of section 6 and every log level of section 13 exists and works.
- `hu.json` contains every key of `en.json`, using the labels of the user guide appendix.
- The repository contains `README.md` (build, test, publish, run in Development mode), `DECISIONS.md`, and the attached documents in `docs/`.

## Final answer

When done, reply with: a short summary of what was built; the build, test and publish commands and their results (number of tests passed); the list of entries in `DECISIONS.md`; and anything from the on-site checks of section 16 that could not be exercised without the real hardware.
