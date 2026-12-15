# WorkWatch

WorkWatch is a transparent device-connectivity dashboard for authorised company-owned Windows 10 laptops.

## Current status

The first working development milestone is implemented in the repository:

- ASP.NET Core server with SQLite storage.
- Individual administrator accounts with PBKDF2-SHA256 password hashing, one-time first-run setup, and revocable server-side sessions.
- Session-protected device registration, listing, rotation, revocation, device history, and audit endpoints; state-changing requests require CSRF validation.
- Random per-device bearer tokens; only SHA-256 token hashes are stored.
- Windows client with a visible setup window, normal application window, and clearly named WorkWatch system-tray icon.
- Device heartbeat every 15 seconds and online/offline status based on a 45-second threshold.
- Responsive dashboard with device registration, online tiles, offline list, recently disconnected highlighting, expandable device tiles, device revocation, one-time device-token rotation, and administrator audit events.
- GitHub Actions builds and publishes self-contained Windows x64 server and client packages.
- Server API smoke tests run in CI.
- Employee-approved, view-only screen sharing with an always-visible laptop indicator, user/admin stop controls, and no recording.
- Dedicated Android TV browser viewer at `/tv.html`, with multi-device session tiles and full-screen mode.
- First-run setup secret is generated at server startup and displayed in the local server console only when no administrator exists. The secret is consumed once to create the first account.

This is a development prototype. CI builds and automated smoke tests do not mean it has been installed or tested on actual company laptops, phones, or an Android TV box. Use the [Windows 10 manual test checklist](docs/WINDOWS-10-MANUAL-TEST.md) before treating the local package as ready for use.

## Current limitations

- The server binds to `127.0.0.1:5080` and is local-PC only.
- Remote access requires the explicit HTTPS LAN deployment described below; localhost mode remains local-PC only.
- Administrator login is now based on individual accounts and browser sessions. The old shared administrator-key header no longer grants access.
- The client does not install itself, start automatically with Windows, or run as a Windows service.
- Screen viewing is supported only during an explicitly approved, visibly indicated, view-only session. There is no screen recording, keystroke logging, employee attendance tracking, or departure inference.
- Device revocation and one-time token rotation are implemented; replaced and revoked tokens are rejected immediately.
- The client tray menu includes **Reconfigure this device...** so an authorised user can update the server URL or replacement token without manually deleting its settings file. The saved token remains protected with Windows DPAPI.

## Agreed scope and privacy boundaries

- Device connectivity and last-seen status for authorised devices.
- A clearly named WorkWatch system-tray icon; it must not impersonate a Windows/USB system icon or conceal its purpose.
- Dashboard for desktop plus a dedicated Android TV browser viewer, both requiring secure network deployment for remote access.
- Remote support viewing only after the employee approves each session; the employee and administrator can stop it.
- Online devices shown as larger tiles; offline devices shown compactly; recent disconnects highlighted; tiles can be expanded.
- Employee notice describing collected data, purpose, access, and retention.
- No covert or hidden surveillance.
- No disguised client, hidden screen capture, or stealth recording.
- No tracking employee departures from Wi-Fi/network disconnections. Network loss is only device-connectivity status.
- Remote support viewing is separately authorised for every session, visibly indicated on the device, view-only, and not recorded.

## Architecture

- **Windows client:** C#/.NET 8 Windows Forms.
- **Backend:** ASP.NET Core .NET 8.
- **Storage:** SQLite.
- **Dashboard:** responsive HTML/CSS/JavaScript served by the backend.
- **CI:** GitHub Actions on Windows runners, publishing self-contained x64 packages.

## Build downloads

Open the repository's [GitHub Actions](https://github.com/zorops3dude-bot/WorkWatch/actions), select the latest successful **Build WorkWatch** run, and download the artifacts:

- `WorkWatch-Server-win-x64`
- `WorkWatch-Client-win-x64`

Artifacts are temporary CI downloads and expire after 14 days. They are not signed installers. Only use packages from a successful run of this repository.

### Start the packaged local server

1. Extract `WorkWatch-Server-win-x64` into a folder on the server PC.
2. Right-click `Start-WorkWatch-Server.ps1` and run it with PowerShell, or open PowerShell in that folder and run:
   ```powershell
   Set-ExecutionPolicy -Scope Process Bypass
   .\Start-WorkWatch-Server.ps1
   ```
3. On the first run, copy the one-time setup secret shown in that PowerShell window into the dashboard at `http://127.0.0.1:5080`, then create an administrator username and password (at least 12 characters). On later runs, sign in with that account.

When upgrading from an older shared-key build, existing registered devices and audit history are preserved. The old shared key is not converted into an account; create a new administrator with the one-time setup secret.
4. Keep the PowerShell window open while using WorkWatch. Press Ctrl+C to stop it.

If you lose the administrator password, stop the server and run `Reset-WorkWatch-Administrator.ps1` from the same extracted folder. Confirm by typing `RESET ADMIN`. This clears administrator accounts and sessions but preserves registered devices and audit history. Start the server again and use the new one-time setup secret to create an administrator.

To create a verified offline database backup, stop the server and run `Backup-WorkWatch-Database.ps1` from the extracted folder. The backup is saved under `%LOCALAPPDATA%\\WorkWatch\\Backups`. The command refuses to run while the server is active, never overwrites an existing backup, and checks SQLite integrity before reporting success. Backups contain administrator credentials (password hashes), device records, and audit history; keep them access-controlled and store a second copy in an approved secure location.

The packaged launcher stores the SQLite database under `%LOCALAPPDATA%\WorkWatch`. The server generates a one-time setup secret only when no administrator account exists. It still listens only on localhost; this package does not enable phone, Android TV, or other-PC access.

## Android TV viewer

The dedicated TV page is available at `https://SERVERNAME:5080/tv.html` after enabling HTTPS LAN mode. Sign in with an Administrator account, choose an online laptop, and request a screen view. The employee must approve on their laptop before the live view appears. See [TV viewer setup](docs/TV-VIEWER.md).

## Local development

Requirements: Windows 10 and .NET 8 SDK.

From the repository root, run:

```powershell
Set-ExecutionPolicy -Scope Process Bypass
.\scripts\Start-WorkWatch-Local.ps1
```

On first run, the server prints a one-time setup secret in the PowerShell window. Open `http://127.0.0.1:5080` on the same PC and use it to create an administrator account. On later runs, sign in with that account. Keep PowerShell open while using the dashboard; Ctrl+C stops the server.

For the client, register an authorised test device in the dashboard. Copy its one-time device token, launch the client executable, and enter the local server URL and token in its visible setup window.

## Optional HTTPS access from authorised LAN devices

The default launcher remains local-only. To enable access from authorised laptops on a trusted company LAN:

1. On the server PC, open PowerShell as Administrator and run `New-WorkWatch-LanCertificate.ps1`. Choose a strong PFX password and provide the server DNS name and LAN IP address if needed.
2. Copy the generated `WorkWatch-Server-Trust.cer` to each authorised client PC. As Administrator on each client, run `Import-Certificate -FilePath .\\WorkWatch-Server-Trust.cer -CertStoreLocation Cert:\\LocalMachine\\Root`. This explicitly trusts the server certificate on that PC.
3. On the server PC, create an inbound firewall rule for TCP 5080 restricted to the **Domain** and **Private** profiles and the local subnet only: `New-NetFirewallRule -DisplayName "WorkWatch HTTPS" -Direction Inbound -Protocol TCP -LocalPort 5080 -Action Allow -Profile Domain,Private -RemoteAddress LocalSubnet`. Do not create a Public-profile or internet-facing rule.
4. Run PowerShell as Administrator and start `Start-WorkWatch-LAN.ps1` from the server package. It prompts for the PFX password and starts WorkWatch over HTTPS. Keep its PowerShell window open.
5. On each authorised laptop, configure the WorkWatch client with `https://SERVER-NAME:5080/` or the LAN IP address included in the certificate.

LAN mode is opt-in. Without the certificate settings, WorkWatch binds only to loopback. Never forward port 5080 from a router or expose it to the public internet. Complete the security and deployment checklist and obtain organisational approval before using company devices.

## Screen viewing

An Administrator can request a live view from an online registered device. The laptop user must approve the request on that laptop. If approved, the client shows an always-on sharing indicator and a Stop button. The feature is view-only, does not provide remote keyboard or mouse control, and sends only the latest frame; frames are held in server memory and are discarded when the session ends. Screen viewing requires the optional HTTPS LAN setup when the viewer and device are on different PCs.

## Security before network deployment

Do not expose WorkWatch to the public internet. Before enabling LAN access, complete the [security and deployment checklist](SECURITY-AND-DEPLOYMENT.md), including certificate trust, restricted firewall rules, individual administrator authentication, role-based access, secure token storage and revocation, backups, audit-log protection, and employee notice/authorisation.

Administrators can create separate Administrator and ReadOnly accounts and disable accounts. ReadOnly accounts can view device status and audit history but cannot change devices or accounts. Disabling another account revokes its active sessions; the currently signed-in account cannot disable itself, and the last active Administrator cannot be disabled. Account creation and disabling are recorded in the audit log.

The audit log records administrator account creation and disabling, sign-ins, failed sign-ins, sign-outs, device registrations, token rotations, revocations, and screen-sharing requests, approvals, declines, and stops. It is an initial operational audit trail, not tamper-proof or production-grade logging.
