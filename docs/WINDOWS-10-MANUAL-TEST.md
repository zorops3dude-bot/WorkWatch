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

## Employee-approved screen-sharing test

Run this only on a test PC you own or are authorised to administer. Keep the server on localhost for this first test.

1. Start the server and sign in to the dashboard as Administrator.
2. Register a test device and connect the WorkWatch client to `http://127.0.0.1:5080`.
3. On the dashboard, choose **Request screen view** for the online test device.
4. On the laptop, confirm the WorkWatch approval prompt clearly identifies the request. Choose **No** and verify that no screen image appears.
5. Request again and choose **Yes**. Confirm the visible always-on-top indicator says screen sharing is active and view-only.
6. Confirm the dashboard displays the test PC's screen. Check that the image updates while the session remains active.
7. Stop sharing from the laptop indicator. Confirm the dashboard stops displaying frames and returns to the request state.
8. Repeat the approval test, then use the dashboard's **Stop viewing** control. Confirm the laptop indicator closes and screen capture stops.
9. Repeat once more and close the indicator with its window close button. Confirm this also stops sharing.
10. Confirm a declined or stopped session cannot send additional frames.

The local test verifies consent, capture, display, and stop controls on one PC. It does **not** verify HTTPS LAN access or Android TV compatibility.

## Android TV and second-PC test

Only after the local screen-sharing test passes, follow [TV viewer setup](TV-VIEWER.md) and the HTTPS LAN setup in the README. Use a test laptop and the company TV box only with IT approval. Verify certificate trust, employee approval, live display, full-screen mode, and stopping from both the laptop and TV. Do not bypass certificate warnings or open the server to Public networks or the internet.

## Security and recovery

- Confirm the dashboard signs out when **Lock / sign out** is selected and clears any displayed one-time device token.
- Do not wait 15 minutes for the inactivity test during the first pass; it can be checked separately.
- Do not run `Reset-WorkWatch-Administrator.ps1` against a database containing accounts you need. Recovery clears all administrator accounts and sessions, while preserving device and audit history.
- Keep the server window open during use. Press Ctrl+C to stop it.
- Do not expose the server to company Wi-Fi, the internet, phones, TVs, or other PCs yet.

## Report results

Record any error text, the step where it happened, and whether the client or server was running. Do not share administrator passwords, setup secrets, or device tokens in screenshots or messages.
