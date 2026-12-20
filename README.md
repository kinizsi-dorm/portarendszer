# KDNP Porta modul v1.0 (Jantar access control)

One Windows service (`JantarAC`) that drives the three Jantar controllers on COM1, stores everything in one SQLite database and serves the browser UI on `http://127.0.0.1:8080`.

| Folder | Content |
| --- | --- |
| `src/Jantar.Driver` | Serial protocol: frames, checksums, codecs, `JantarClient` |
| `src/JantarAC.Service` | Service: database, hardware worker, web API, WebSocket, UI (`wwwroot`), `init-admin` |
| `tests/` | xUnit tests (driver vectors, fake controller, database, API) |
| `install/` | `install.ps1`, `uninstall.ps1`, `export_cards.cmd` |
| `docs/dev/` | Development documents: agent prompt, system setup, specification, user guide, door control findings, UI mockup |
| `build/release/` | The built release: `app/` (program) and `install/` (scripts) |

Requirements for building: .NET 10 SDK.

## Build and test

```text
dotnet build
dotnet test
```

## Publish

```text
dotnet publish src/JantarAC.Service -c Release -r win-x64 --self-contained -o build/release/app
```

`build/release/app` holds `JantarAC.Service.exe` with `appsettings.json`, `rooms.txt`, `sql/`, `hw/` and `wwwroot/`. No .NET installation is needed on the target PC.

## Install

The release folder `build/release` has the published files in `app\` and a copy of the `install\` folder next to it:

```text
release\app\...            (published files)
release\install\install.ps1
release\install\uninstall.ps1
release\install\export_cards.cmd
```

On the target PC, in PowerShell as administrator:

```text
Set-ExecutionPolicy -Scope Process Bypass
.\install\install.ps1
```

The script copies the program to `C:\Program Files\JantarAC\`, creates `C:\ProgramData\JantarAC\` (`Backup`, `Logs`, `Keys`), asks for the first administrator and runs `JantarAC.Service.exe init-admin <username>`, registers and starts the service "Jantar Access Control" and creates the desktop shortcut "KDNP Porta modul". Details, the cutover and the on-site checks are in `docs/dev/01_System_Setup.md`.

Uninstall: `.\install\uninstall.ps1` (keeps `C:\ProgramData\JantarAC`).

Update: stop the service, replace the files in `C:\Program Files\JantarAC\`, start the service; database migrations run at start.

Decisions taken during development are in `DECISIONS.md`.
