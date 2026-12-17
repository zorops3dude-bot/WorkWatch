# WorkWatch TV Connect Android app

This is the Android TV companion module in the WorkWatch repository. The initial target device is the Ematic AGT419. The companion app is a separate Android installation, managed through the WorkWatch PC dashboard.

## Implemented in code

- Android TV Leanback launcher entry point and pairing screen.
- Administrator-issued, eight-digit, single-use pairing codes; each code expires after five minutes.
- HTTPS-only pairing. The TV token is encrypted using Android Keystore AES-GCM.
- Authenticated heartbeat and transfer polling every 20 seconds while the app is open. There is no always-on background service yet.
- PC-to-TV transfer queue with a 100 MB per-file limit, at most 10 pending files per TV, and a 24-hour expiry.
- Received files are downloaded into the app's private external-files Downloads directory and presented in the app.
- The app hands ordinary files to Android's file-opening intent. APKs are handed to Android's package installer; the user must complete Android's normal confirmation. WorkWatch does not silently install APKs.
- Server transfer metadata is currently held in memory; queued file bytes are stored under the server's private data directory. A server restart clears the in-memory queue metadata, so do not treat the first transfer milestone as durable storage.

## Not implemented yet

- Authenticated PC-to-TV control sessions and the PC touchpad/navigation interface. The Android accessibility bridge and explicit permission screen are now present, but no remote commands are sent yet.
- Background heartbeats when the companion app is closed.
- Physical-device compatibility testing on the AGT419.

These are separate milestones. A successful CI build proves compilation and automated checks only; it does not prove that pairing, file opening, APK handling, or remote features work on the physical TV.

## Build

The GitHub Actions workflow `.github/workflows/tv-connect-android.yml` builds a debug APK and uploads it as `WorkWatch-TV-Connect-debug`.

The build uses JDK 17, Gradle 8.9, Android Gradle Plugin 8.7.3, compile SDK 35, and minimum SDK 23. The app currently targets SDK 29. Target SDK, permissions, and Android TV firmware compatibility must be reviewed before a release build.

## Pairing and network requirements

1. An Administrator signs in to WorkWatch and generates a one-time TV pairing code.
2. On the TV, open WorkWatch TV Connect and select **Scan local network**. Choose the WorkWatch PC it finds, or enter its HTTPS LAN address manually. Then enter the one-time code.
3. The server redeems the code once, creates a TV device record, and returns a random bearer token.
4. The companion encrypts the token with Android Keystore and sends authenticated heartbeats while it remains open.

The default WorkWatch server binds to loopback only. The TV cannot connect until an Administrator deliberately enables the documented trusted HTTPS LAN mode and the TV trusts the configured certificate. Do not use plain HTTP, router port forwarding, or an internet-facing listener as a workaround.

## Automatic server discovery

When the WorkWatch PC is started using the explicit HTTPS LAN launcher, it listens for a small UDP discovery request on port 5081. The TV app's **Scan local network** button broadcasts that request and lists responding WorkWatch servers. Selecting one fills in its HTTPS address; the user still enters the one-time pairing code.

Discovery returns only the server's HTTPS URL and display name. It does not provide authentication or bypass certificate checks. Pairing, heartbeats, and file transfers continue over HTTPS using the Android platform trust store. Discovery is disabled for the default loopback-only server and for LAN configurations without a non-loopback host name. The LAN launcher adds a UDP 5081 firewall rule limited to the local subnet on Domain/Private profiles.

## TV control permission foundation\n\nThe companion app now includes an Android AccessibilityService declaration and an explicit button that opens Android Accessibility settings. The TV owner must enable it manually. The service contains local helpers for tap, swipe, Back, Home, and text entry into a focused editable field. It does not collect accessibility events or transmit commands. There is not yet a server-side control session, command queue, or PC touchpad UI, so enabling the permission alone does not make remote control available.\n\nA real mouse pointer is not guaranteed by Android TV. The intended first control interface is a touchpad plus Back/Home and text entry, with each control session explicitly approved on the TV and revocable.\n\n## File transfer

An Administrator selects a paired TV in the PC dashboard, chooses a file, and sends it to the TV. The companion polls for queued transfers while open, downloads each file, and acknowledges it. The server deletes the file after acknowledgement or expiry. Acknowledgement currently happens after download; if opening the file fails afterward, send it again from the PC.

Files are limited to 100 MB each, with no more than 10 pending transfers per TV. The TV must be paired and the companion app must be open and connected. APK installation always requires the Android system installer and the user's confirmation.
