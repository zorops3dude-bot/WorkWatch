# WorkWatch Server — first milestone

This is the first working-code milestone: device registration and online/offline status only.

## Requirements

- Windows 10 or another supported .NET 8 development environment
- .NET 8 SDK

## Start locally

Open PowerShell in this folder and set a private admin key (at least 32 characters):

```powershell
$env:WorkWatch__AdminKey = "replace-this-with-a-long-random-secret"
dotnet restore
dotnet run
```

The API listens on `http://127.0.0.1:5080` and is deliberately bound to localhost only.

## API

- `GET /` — service health
- `POST /api/devices` — register a device; requires `X-WorkWatch-Admin-Key`
- `POST /api/heartbeat` — update last-seen time; requires that device's bearer token
- `GET /api/devices` — list devices and online status; requires `X-WorkWatch-Admin-Key`

Example registration body:

```json
{ "displayName": "Office Laptop 01" }
```

The response contains a device token exactly once. Treat it like a password; do not commit it or share it in screenshots.

A device is considered online when its last heartbeat was received within 45 seconds.

## Important deployment notes

- This first version is local-only. Do not expose it directly to the internet or company Wi-Fi.
- Before network access, put it behind HTTPS with a trusted certificate, restrict access with firewall rules, and configure secure secret storage.
- Give employees clear notice of WorkWatch's purpose and obtain the required authorisation.
- This milestone does not capture screens, record activity, monitor departures, or hide itself.
