# WorkWatch Server — first milestone

This milestone provides device registration, online/offline status, and a basic administrator audit log.

## Requirements

- Windows 10
- .NET 8 SDK

## Easiest local start

From the repository root, open PowerShell and run:

```powershell
Set-ExecutionPolicy -Scope Process Bypass
.\scripts\Start-WorkWatch-Local.ps1
```

The helper creates a fresh random admin key for this run and prints it in the PowerShell window. Enter that key in the dashboard at `http://127.0.0.1:5080`. Keep the PowerShell window open; press Ctrl+C to stop the server. The key changes the next time you start the helper.

Alternatively, start the server manually:

```powershell
$env:WorkWatch__AdminKey = "your-own-random-secret-of-at-least-32-characters"
dotnet restore .\src\WorkWatch.Server\WorkWatch.Server.csproj
dotnet run --project .\src\WorkWatch.Server\WorkWatch.Server.csproj
```

The server listens on `http://127.0.0.1:5080`, accessible only from this PC.

## API

- `GET /api/health` — service health
- `POST /api/devices` — register a device; requires `X-WorkWatch-Admin-Key`
- `POST /api/heartbeat` — update last-seen time; requires that device's bearer token
- `GET /api/devices` — list devices and online status; requires `X-WorkWatch-Admin-Key`
- `GET /api/audit` — return the latest 100 audit events; requires `X-WorkWatch-Admin-Key`

The registration, device-list, and audit endpoints are limited to 20 requests per minute per client IP. This is an additional safeguard, not a substitute for HTTPS or proper administrator sign-in.

## Audit log

The server records successful device registrations and failed administrator authentication attempts. Each record contains a UTC timestamp, event type, source IP, and optional target device ID. It does not record administrator keys, passwords, bearer tokens, or device-token values.

The audit endpoint currently returns the latest 100 events. Audit records are stored in the local SQLite database. This is an initial audit trail, not a tamper-proof or production-grade security log.

Example registration body:

```json
{ "displayName": "Office Laptop 01" }
```

The registration response contains a device token exactly once. Treat it like a password; do not commit it or share it in screenshots.

A device is considered online when its last heartbeat was received within 45 seconds.

## Important deployment notes

- This version is local-only. Phone and TV access are not enabled yet.
- Do not expose it directly to the internet or company Wi-Fi.
- Before network access, implement HTTPS, stronger administrator sign-in, access controls, secure token revocation, backup/restore, and firewall restrictions.
- Give employees clear notice of WorkWatch's purpose and obtain the required authorisation.
- This milestone does not capture screens, record activity, monitor departures, or hide itself.
