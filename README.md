# WorkWatch

WorkWatch is a transparent workforce device-status and support dashboard for company-owned Windows 10 laptops.

## Project status

This repository is at the initial planning/scaffolding stage. No installer or functioning monitoring client has been built yet.

## Agreed scope

- Windows 10 laptop client with automatic startup and reconnect.
- Clearly named **WorkWatch** system-tray icon; it must not impersonate a Windows/USB system icon or conceal its purpose.
- Lightweight device heartbeat and online/offline status.
- Last-seen timestamps and basic device health.
- Windows sign-in, sign-out, lock and unlock events, subject to workplace notice and applicable policy.
- Admin dashboard for Windows PC, Android phone and Android TV browser.
- TV Smart Layout: large tiles for online devices, smaller status list for offline devices, recently disconnected devices highlighted, and selectable/enlargeable tiles.
- Notifications for device connect/disconnect/restart and configured status events.
- Remote screen viewing only for authorised support sessions, with a clear on-device indicator and appropriate employee notice.
- Secure admin authentication, device registration, encrypted transport, access controls and audit logs.

## Explicit exclusions

- No covert or hidden surveillance.
- No disguising the client as a USB/removable-device indicator or another system process.
- No hidden screen recording or stealth capture.
- No tracking employee departures from Wi-Fi/network disconnections. Network loss is only a device-connectivity status.
- No bypassing employee awareness, device security, or operating-system controls.

## Planned architecture

- **Windows client:** C#/.NET for Windows 10, running as a visible, documented application with a system-tray indicator.
- **Backend:** ASP.NET Core API with authenticated device registration and heartbeat endpoints.
- **Storage:** SQLite for the first local deployment; credentials and secrets must not be committed to source control.
- **Dashboard:** responsive web UI usable from desktop, Android phone and Android TV browser.
- **Live support view:** a separately authorised, visibly indicated session; no background recording.

## Development milestones

1. Repository structure, architecture notes and security/privacy requirements.
2. Backend authentication, device registration and heartbeat/status API.
3. Windows 10 client with tray indicator, startup option, heartbeat and reconnect.
4. Desktop/mobile dashboard and device list.
5. Android TV Smart Layout.
6. Notifications, event reporting and audit trail.
7. Optional authorised live-support viewing, designed and reviewed separately.
8. Build, test and installation documentation.

## Responsible deployment

Deploy only to devices the organisation owns or is authorised to manage. Provide clear employee notice describing what is collected, when live viewing can occur, who can access it, retention periods and how to contact the administrator. Configure collection to be proportionate to the stated business purpose and comply with applicable workplace and privacy requirements.

## Initial build target

The first working milestone is a local development backend plus a Windows 10 test client that visibly identifies itself as WorkWatch and reports only device connectivity/status. Screen viewing is not part of the initial milestone.
