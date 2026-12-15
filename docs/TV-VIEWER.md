# WorkWatch TV Viewer

The TV viewer is a browser-based, large-screen view for approved WorkWatch screen-sharing sessions.

## Requirements

- WorkWatch server running in explicit HTTPS LAN mode.
- TV box and authorised Windows laptops on the trusted company LAN.
- The TV browser trusts the WorkWatch server certificate.
- An Administrator WorkWatch account.
- The WorkWatch client installed and connected on each laptop.

## Open on the TV

1. Open the browser on the Android TV box.
2. Browse to `https://SERVERNAME:5080/tv.html` (replace SERVERNAME with the configured server name).
3. Sign in with a WorkWatch Administrator account.
4. Select an online laptop and choose **Request screen view**.
5. The employee must approve the request on that laptop before the live view appears.
6. Use **Enter full screen** for the TV display. Use **Stop viewing** to end a session.

The TV viewer refreshes the device list automatically and can display more than one approved laptop session at a time. Keep the TV browser open while viewing.

## Important

- Do not bypass certificate warnings. Install and trust the WorkWatch certificate on the TV if the Android TV browser supports certificate installation; otherwise use a supported managed browser/device approved by company IT.
- Do not expose the server to the public internet or a Public network profile.
- Screen viewing is view-only, requires employee approval for every session, displays an active-sharing indicator on the laptop, and is not recorded.
- Sign out or stop each session when finished. The employee can also stop sharing from their laptop.
- The TV viewer is served by the same WorkWatch server and uses the same Administrator session controls as the dashboard.
