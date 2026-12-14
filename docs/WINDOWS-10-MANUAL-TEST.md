# WorkWatch Windows 10 manual test

This checklist is for a local test on the server PC. The server remains bound to loopback; this does not test or enable LAN access.

## Before testing

- Use a test device you own or are authorised to administer.
- Download the server and client artifacts from the same successful GitHub Actions run.
- Extract both packages into separate folders.
- Do not use employee devices for the first test.

## Server and administrator login

1. Run `Start-WorkWatch-Server.ps1` from the server package.
2. On a fresh database, copy the one-time setup secret from the PowerShell console into the dashboard at `http://127.0.0.1:5080`.
3. Create an administrator username and a password of at least 12 characters.
4. Confirm the dashboard opens and shows the signed-in account.
5. Refresh the browser and confirm the session is still valid.
6. Use **Lock / sign out**, then sign in again.
7. Confirm that a wrong password is rejected.

## Device connectivity

1. In the dashboard, register a test device named `Windows 10 Test Device`.
2. Copy its one-time device token.
3. Run the WorkWatch client on the same PC and enter the server URL `http://127.0.0.1:5080` and the token in its visible setup window.
4. Confirm the client shows its connected state and the dashboard marks the device online after its heartbeat.
5. Close the client and wait at least 45 seconds. Confirm the dashboard marks it offline.
6. Reopen the client and confirm it returns online.
7. Rotate the device token from the dashboard. Use the client's visible **Reconfigure this device...** action to enter the replacement token.
8. Confirm the client reconnects with the new token.
9. Revoke the test device and confirm its old token can no longer check in and its record remains in revoked-device history.

## Security and recovery

- Confirm the dashboard signs out when **Lock / sign out** is selected and clears any displayed one-time device token.
- Do not wait 15 minutes for the inactivity test during the first pass; it can be checked separately.
- Do not run `Reset-WorkWatch-Administrator.ps1` against a database containing accounts you need. Recovery clears all administrator accounts and sessions, while preserving device and audit history.
- Keep the server window open during use. Press Ctrl+C to stop it.
- Do not expose the server to company Wi-Fi, the internet, phones, TVs, or other PCs yet.

## Report results

Record any error text, the step where it happened, and whether the client or server was running. Do not share administrator passwords, setup secrets, or device tokens in screenshots or messages.
