# WorkWatch security and deployment readiness

WorkWatch is currently intended for local testing on the administrator's own Windows PC. The server binds to 127.0.0.1:5080. Do not expose it to the company network or the internet yet.

## Before enabling access from phones, Android TV, or other PCs

The administrator-account migration is being implemented against the [authentication migration plan](docs/ADMIN-AUTH-MIGRATION.md). The plan is not itself an implemented login system; keep network access disabled until its release gates pass.

- [ ] Deploy behind HTTPS with a valid certificate. Do not send administrator keys or device tokens over plain HTTP on a network.
- [ ] Replace the temporary shared administrator key with individual administrator accounts, strong password hashing, managed sessions, CSRF protection, and a documented recovery process before any network access.
- [ ] Add role-based permissions so only authorised administrators can register, view, or manage devices.
- [x] Add an audit log for device registration/management actions and failed administrator authentication. Never log passwords, administrator keys, bearer tokens, or full secret values. Successful administrator sign-in auditing remains part of the account migration.
- [x] Reject unexpected HTTP Host headers and browser requests with a cross-origin Origin header; send no-store cache directives for dashboard and API responses.
- [ ] Add and test CSRF protection and secure cookie/session settings as part of the administrator-account migration.
- [x] Provide an administrator-key protected device revocation action; revocation is soft-deleted, retained in the database, audited, and immediately invalidates its token.
- [x] Add administrator-protected one-time token replacement; the previous token is invalidated immediately and the rotation is audited. Review the client re-enrolment steps before using it.
- [ ] Restrict network access with firewall rules to approved devices and networks.
- [ ] Configure backups and test database restoration.
- [ ] Publish a clear employee notice describing what WorkWatch collects, why it is collected, who can see it, and how long records are retained.
- [ ] Confirm the deployment and monitoring policy with the organisation and applicable privacy/labour requirements before enrolling employee devices.
- [ ] Test with non-production devices before rollout.

## Current safeguards

- The server binds to localhost only and rejects unexpected Host headers (only `127.0.0.1` or `localhost` on the documented port are accepted).
- Requests carrying a browser `Origin` header must match the server origin; cross-origin browser requests are rejected.
- Dashboard HTML, assets, and API responses use `Cache-Control: no-store`.
- Device tokens are stored as SHA-256 hashes in the database.
- Administrator endpoints have a per-IP rate limit of 20 requests per minute.
- The client is visibly identified as WorkWatch and does not capture screens, record keystrokes, or track employee attendance.
- The dashboard keeps the administrator key in page memory and does not save it in browser storage.
- Administrators can revoke an authorised device from its dashboard tile/list; the record is retained, the action is audited, and the old token stops working.
- Administrators can rotate an authorised device token from its dashboard tile/list. The new token is shown once, the previous token is immediately invalidated, and the action is audited. The authorised user can enter the replacement token through the client's visible **Reconfigure this device...** tray-menu action.
- The server generates a fresh administrator key each time the local launcher starts. Treat that key as a password: do not paste it into chats, screenshots, tickets, or source control. Restart the local server to rotate it if it may have been exposed.

## Current limitations

- Administrator access still uses one temporary shared key, not individual accounts or managed sessions.
- Audit history currently displays the latest 100 events; a retention and export policy is still needed.
- Revoked-device records are retained and visible in the dashboard history section. Locking the dashboard clears the displayed history and any one-time device tokens.
- Administrator authentication is still based on one shared development key; individual accounts and managed sessions are not yet implemented.

## Not yet ready

The current shared-key authentication is a development-stage safeguard, not a production identity system. Host/Origin checks and rate limiting are additional safeguards; they do not replace individual authentication, HTTPS, authorisation, or audit logging. Phone and Android TV access must remain disabled until the deployment checklist above has been addressed and reviewed.
