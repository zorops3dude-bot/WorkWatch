# Administrator authentication migration plan

## Goal

Replace the temporary shared administrator key with individual administrator accounts and revocable server-side sessions. This is a prerequisite for any LAN, phone, or Android TV access. The server must remain bound to 127.0.0.1:5080 throughout this migration.

## Current implementation status

The first integrated administrator-authentication milestone is now implemented in the server and dashboard:

- `AdminPasswordHasher`: versioned PBKDF2-SHA256 password records with unique random salts and fixed-time verification.
- `AdminSessionTokens` and `AdminSessionStore`: high-entropy opaque tokens, SHA-256 token-hash persistence, 12-hour absolute expiry, and server-side revocation.
- `AdminAccountStore`: one-time first-administrator creation, normalised usernames, credential verification, and disabled-account lookup.
- The server generates a one-time setup secret at startup when no administrator exists and prints it to the local console. The setup endpoint is same-origin protected and setup closes after the first account is created.
- Login, session inspection, and logout endpoints issue and revoke HttpOnly session cookies. The CSRF cookie/header pair and strict Origin validation protect state-changing requests.
- A server middleware now requires an active session for all device-management, history, and audit routes. Mutations require an Administrator role and CSRF validation; ReadOnly accounts can only use GET routes.
- The dashboard now provides first-run setup, login, 15-minute inactivity sign-out, and logout. It does not store passwords or session tokens in browser storage.
- The legacy `X-WorkWatch-Admin-Key` header no longer authorises administrator routes.

The server remains bound to `127.0.0.1:5080`. This milestone is not ready for LAN, phone, or TV access. Automated CI and manual clean-Windows testing remain release gates.

## Compatibility and data preservation

- Preserve the existing Devices and AuditEvents tables and all registered-device, last-seen, revoked-device, and audit history.
- Do not change device bearer-token semantics as part of the administrator login migration.
- Do not silently convert the current temporary administrator key into a password or persist it as an account credential.
- Existing dashboard clients must fail closed after the migration; the old X-WorkWatch-Admin-Key header must no longer authorise administrator routes.
- Provide an explicit local-console recovery path that clears administrator accounts and sessions while preserving device and audit history. The packaged `Reset-WorkWatch-Administrator.ps1` invokes the server's `--reset-admin` mode and requires typed confirmation.

## Account bootstrap

- First-run setup is available only through an explicit local operator action while the server is bound to loopback.
- Generate a one-time setup secret using a cryptographically secure random generator; display it only in the local server console and never include it in application logs or API responses.
- The setup flow creates the first administrator account and consumes the setup secret atomically. Once an administrator exists, setup is permanently closed unless an explicit local recovery procedure is performed.
- Do not provide public self-registration or a default username/password.

## Credential storage

- Store a normalised administrator username, a unique account ID, password hash, salt, password-hash algorithm/version, role, creation timestamp, and disabled status.
- Use .NET PBKDF2 with a random per-account salt, SHA-256 or stronger supported PRF, and a work factor chosen from current platform guidance and measured on the supported Windows hardware. Store the work factor so it can be upgraded.
- Never store or return plaintext passwords, setup secrets, session tokens, or password hashes in API responses or audit events.
- Enforce sensible username and password length limits and generic login failure messages.

## Sessions and browser protections

- Generate high-entropy opaque session tokens; store only a cryptographic hash of each token in SQLite.
- Issue cookies with HttpOnly, SameSite=Strict, Path=/, and Secure when served over HTTPS. Because the current prototype is HTTP loopback only, do not treat its cookie configuration as production-ready or enable LAN access.
- Rotate the session identifier after login and privilege changes. Enforce idle and absolute expiry. Revoke sessions on logout and when an account is disabled or its password is changed.
- Require a synchroniser/double-submit CSRF token on every state-changing administrator request. Validate Origin and reject missing/invalid CSRF tokens on mutations.
- Keep the existing Host validation, no-store headers, CSP, request-size limit, and rate limiting. Add separate login and setup throttles.
- Apply authentication and role authorisation to every administrator API endpoint, including device listing, registration, rotation, revocation, history, and audit. Health and device heartbeat remain separate narrowly scoped endpoints.
- Clear dashboard data and stop polling on logout, session expiry, or failed authentication.

## Roles and audit

- Start with explicit Administrator and ReadOnly roles. Only Administrator can register, rotate, revoke, or manage accounts. ReadOnly can view permitted device status and audit data.
- Record successful and failed sign-ins, sign-outs, account creation, account disablement, password changes, and session revocation without recording secrets.
- Keep audit access restricted. Define retention and backup/restore procedures before deployment.

## Required automated tests

1. First-run setup succeeds once, rejects invalid setup secrets, and cannot be repeated.
2. No account can be created through public self-registration.
3. Password hashes use unique salts; plaintext passwords never appear in the database or logs.
4. Valid login issues an opaque session cookie with the required flags; invalid login returns a generic failure.
5. Login throttling activates and does not disclose whether a username exists.
6. Unauthenticated requests to every administrator endpoint are rejected.
7. Missing/invalid CSRF tokens reject every state-changing administrator request; valid tokens succeed.
8. SameSite and Origin checks reject cross-site browser requests.
9. Logout revokes the session; expired, revoked, and disabled-account sessions stop working.
10. ReadOnly cannot register, rotate, revoke, or manage accounts.
11. Legacy X-WorkWatch-Admin-Key authentication is rejected.
12. Existing device records, device heartbeat, revocation, rotation, and audit history survive migration.
13. Audit records contain event metadata only, never passwords, setup secrets, session tokens, or device tokens.

## Release gates

- CI build and all automated security/API smoke tests pass.
- Review the complete diff and migration behavior before packaging.
- Manually test first-run setup, login, refresh, idle lock, logout, and the local recovery script on a clean Windows 10 test profile.
- Keep the server loopback-only until HTTPS, account/session security, role checks, CSRF, firewall policy, backups, employee notice, and organisational/privacy review are complete.
- Remote support viewing is a separate feature and must require explicit on-device approval, a visible active indicator, and an immediate stop control. It is not part of this authentication migration.
