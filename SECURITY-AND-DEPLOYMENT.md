# WorkWatch security and deployment readiness

WorkWatch is currently intended for local testing on the administrator's own Windows PC. The server binds to 127.0.0.1:5080. Do not expose it to the company network or the internet yet.

## Before enabling access from phones, Android TV, or other PCs

Individual administrator accounts and browser sessions have now been integrated for local use. See the [authentication migration plan](docs/ADMIN-AUTH-MIGRATION.md) for implementation details and remaining release gates. Keep network access disabled until HTTPS, recovery, deployment controls, and manual testing are complete.

- [ ] Deploy behind HTTPS with a valid certificate. Do not send administrator keys or device tokens over plain HTTP on a network.
- [x] Replace the temporary shared administrator key with individual administrator accounts, PBKDF2-SHA256 password hashing, managed sessions, and CSRF protection for local dashboard use.
- [x] Provide an explicit local-console administrator recovery command that clears accounts/sessions while preserving device and audit history. Manual recovery testing remains a release gate.
- [x] Enforce Administrator/ReadOnly role checks on dashboard API routes. First-run bootstrap currently creates an Administrator; account management and ReadOnly provisioning remain future work.
- [x] Audit administrator account creation, successful/failed sign-ins, sign-outs, device registration, token rotation, and revocation. Never log passwords, setup secrets, session tokens, or device bearer tokens.
- [x] Reject unexpected HTTP Host headers and browser requests with a cross-origin Origin header; send no-store cache directives for dashboard and API responses.
- [x] Add CSRF token validation, same-origin checks, HttpOnly session cookies, SameSite=Strict, and server-side session revocation. Secure cookies are enabled when HTTPS is used; local HTTP is not suitable for network deployment.
- [x] Provide a session-protected device revocation action; revocation is soft-deleted, retained in the database, audited, and immediately invalidates its token.
- [x] Add session-protected one-time token replacement; the previous token is invalidated immediately and the rotation is audited. Review the client re-enrolment steps before using it.
- [ ] Restrict network access with firewall rules to approved devices and networks.
- [x] Provide a verified offline SQLite backup command and packaged PowerShell launcher; restore testing and a documented recovery drill remain outstanding.
- [ ] Publish a clear employee notice describing what WorkWatch collects, why it is collected, who can see it, and how long records are retained.
- [ ] Confirm the deployment and monitoring policy with the organisation and applicable privacy/labour requirements before enrolling employee devices.
- [ ] Test with non-production devices before rollout.

## Current safeguards

- The server binds to localhost only and rejects unexpected Host headers (only `127.0.0.1` or `localhost` on the documented port are accepted).
- Requests carrying a browser `Origin` header must match the server origin; cross-origin browser requests are rejected.
- Dashboard HTML, assets, and API responses use `Cache-Control: no-store`.
- Device tokens are stored as SHA-256 hashes in the database.
- Dashboard management endpoints have a per-IP limit of 60 requests per minute; first-run setup and login have a separate 10-requests-per-minute limit.
- The client is visibly identified as WorkWatch. Screen viewing is view-only, starts only after the laptop user explicitly approves each request, shows an always-on stop indicator, and keeps only the latest frame in server memory. It does not record sessions, record keystrokes, or track employee attendance.
- The default server launcher binds to loopback only. An optional LAN launcher binds to HTTPS only when a PFX certificate, password, and explicit host allowlist are supplied. It does not create firewall rules; administrators must restrict TCP 5080 to approved Domain/Private networks and trust the certificate only on authorised client PCs.
- Administrator passwords and session tokens are not saved in browser storage. Session cookies are HttpOnly and CSRF tokens are held only as needed for requests.
- Administrators can revoke an authorised device from its dashboard tile/list; the record is retained, the action is audited, and the old token stops working.
- Administrators can rotate an authorised device token from its dashboard tile/list. The new token is shown once, the previous token is immediately invalidated, and the action is audited. The authorised user can enter the replacement token through the client's visible **Reconfigure this device...** tray-menu action.
- The server generates a one-time setup secret only when no administrator account exists. It is printed in the local server console and consumed when the first account is created.

## Current limitations

- Local administrator recovery is available through `Reset-WorkWatch-Administrator.ps1`; it requires the normal server to be stopped and explicit console confirmation. Manual Windows 10 recovery testing remains outstanding.
- Audit history currently displays the latest 100 events; a retention and export policy is still needed.
- Revoked-device records are retained and visible in the dashboard history section. Locking the dashboard clears the displayed history and any one-time device tokens.
- Administrator account management is implemented in the dashboard. Password reset/change and account re-enablement are not yet available; local administrator recovery remains the recovery path.
- Screen sharing has an employee-approval prompt and a visible stop control. The LAN HTTPS certificate-trust process and full multi-PC flow still require manual Windows 10 and organisation-network testing.

## Not yet ready

The current account/session and screen-sharing implementation is an initial milestone, not a production identity system. LAN access is opt-in and requires certificate trust on every participating PC, a restricted firewall rule, and organisational review. Manual Windows 10 testing of the complete multi-PC screen-sharing flow remains outstanding. Database restore testing, firewall policy, and employee notice are still outstanding. Host/Origin checks, CSRF protection, and rate limiting do not replace HTTPS or organisational review. Phone and Android TV access must remain disabled until the deployment checklist above has been addressed and reviewed.
