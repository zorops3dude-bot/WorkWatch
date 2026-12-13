# WorkWatch security and deployment readiness

WorkWatch is currently intended for local testing on the administrator's own Windows PC. The server binds to 127.0.0.1:5080. Do not expose it to the company network or the internet yet.

## Before enabling access from phones, Android TV, or other PCs

- [ ] Deploy behind HTTPS with a valid certificate. Do not send administrator keys or device tokens over plain HTTP on a network.
- [ ] Replace the shared administrator key with individual administrator accounts, strong password hashing, secure sessions, and a recovery process.
- [ ] Add role-based permissions so only authorised administrators can register, view, or manage devices.
- [ ] Add an audit log for administrator sign-ins and device registration/management actions. Never log passwords, administrator keys, bearer tokens, or full secret values.
- [x] Provide an administrator-key protected device revocation action; revoking deletes the device record and immediately invalidates its token.
- [ ] Add a safe token replacement/re-enrolment workflow and review credential lifecycle controls.
- [ ] Restrict network access with firewall rules to approved devices and networks.
- [ ] Configure backups and test database restoration.
- [ ] Publish a clear employee notice describing what WorkWatch collects, why it is collected, who can see it, and how long records are retained.
- [ ] Confirm the deployment and monitoring policy with the organisation and applicable privacy/labour requirements before enrolling employee devices.
- [ ] Test with non-production devices before rollout.

## Current safeguards

- The server binds to localhost only.
- Device tokens are stored as SHA-256 hashes in the database.
- Administrator endpoints have a per-IP rate limit of 20 requests per minute.
- The client is visibly identified as WorkWatch and does not capture screens, record keystrokes, or track employee attendance.
- The dashboard keeps the administrator key in page memory and does not save it in browser storage.
- Administrators can revoke an authorised device from its dashboard tile/list; the action is audited and the old token stops working.

## Not yet ready

The current shared-key authentication is a development-stage safeguard, not a production identity system. Rate limiting does not replace authentication, HTTPS, authorisation, or audit logging. Phone and Android TV access must remain disabled until the deployment checklist above has been addressed and reviewed.
