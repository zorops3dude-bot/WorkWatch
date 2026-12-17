# WorkWatch TV Connect Android app

This is the Android TV companion module in the WorkWatch repository. The initial target device is the Ematic AGT419. The companion app is a separate Android installation managed through the WorkWatch PC dashboard.

## Implemented in code

- Android TV Leanback launcher entry point and pairing screen.
- Administrator-issued, eight-digit, single-use pairing codes; each code expires after five minutes.
- HTTPS-only pairing. The TV token is encrypted using Android Keystore AES-GCM.
- Automatic local-network server discovery over UDP port 5081 when the PC is deliberately running the trusted HTTPS LAN mode.
- Authenticated heartbeat, transfer polling, screen-share request polling, and remote-control request polling every 20 seconds while the companion app is open.
- PC-to-TV file transfer queue with a 100 MB per-file limit, at most 10 pending files per TV, and a 24-hour expiry.
- Received files are downloaded into the app's private external-files Downloads directory and presented in the app.
- Ordinary files are handed to Android's file-opening intent. APKs are handed to Android's package installer; the user must complete Android's normal confirmation. WorkWatch does not silently install APKs.
- TV screen sharing using Android MediaProjection after two approvals: the TV owner's in-app approval and Android's system screen-capture approval. The app displays an ongoing foreground notification while sharing. Frames are downscaled, sent over the paired HTTPS connection, and are not saved to disk.
- PC-to-TV remote control using a temporary server-authorised session. The TV owner must approve each request on the TV. Android Accessibility permission must also be enabled manually. The PC viewer provides a touchpad (tap/swipe), Back, Home, and text entry into a focused editable field. The TV owner can stop control from the companion app; the PC administrator can also stop the session.
- Remote-control commands are allowlisted, device-scoped, short-lived, and acknowledged after Android reports successful execution. Commands are not intended to provide a general-purpose remote shell or arbitrary app access.
- Server transfer metadata, screen-share sessions, and remote-control sessions are currently held in memory. A server restart clears those in-memory queues/sessions; queued transfer files may remain orphaned in the private transfer directory until cleaned up. Do not treat this milestone as durable storage.

## Not implemented / not yet verified

- Background heartbeat, transfer polling, or control polling when the companion app is closed. Keep the app open for pairing status, transfers, and remote-control request handling.
- A guaranteed physical mouse pointer. Android TV devices differ; the supported initial interaction is touchpad gestures plus Back/Home and focused text entry.
- Physical-device compatibility testing on the Ematic AGT419. Screen capture, accessibility gestures, APK handling, discovery, and remote control still need to be tested on the actual TV firmware.
- Production release signing, a release APK, and a formal upgrade/migration path.

A successful CI build proves compilation and automated checks only. It does not prove that pairing, file opening, screen capture, or remote control work on the physical TV.

## Build

The GitHub Actions workflow `.github/workflows/tv-connect-android.yml` builds a debug APK and uploads it as `WorkWatch-TV-Connect-debug`.

The build uses JDK 17, Gradle 8.9, Android Gradle Plugin 8.7.3, compile SDK 35, and minimum SDK 23. The app currently targets SDK 29. Target SDK, permissions, and Android TV firmware compatibility must be reviewed before a release build.

## Pairing and network requirements

1. An Administrator signs in to the WorkWatch PC dashboard and generates a one-time TV pairing code.
2. Start WorkWatch using the explicit trusted HTTPS LAN launcher. The default server binds to loopback only.
3. On the TV, open WorkWatch TV Connect and select **Scan local network**. Choose the WorkWatch PC it finds, or enter its HTTPS LAN address manually.
4. Enter the one-time eight-digit code shown on the PC dashboard.
5. The server redeems the code once, creates a TV device record, and returns a random bearer token.
6. The companion encrypts the token with Android Keystore and sends authenticated heartbeats while it remains open.

The TV must trust the configured HTTPS certificate. Do not use plain HTTP, router port forwarding, or an internet-facing listener as a workaround.

## Automatic server discovery

When the WorkWatch PC is started using the explicit HTTPS LAN launcher, it listens for a small UDP discovery request on port 5081. The TV app's **Scan local network** button broadcasts that request and lists responding WorkWatch servers. Selecting one fills in its HTTPS address; the user still enters the one-time pairing code.

Discovery returns only the server's HTTPS URL and display name. It does not provide authentication or bypass certificate checks. Pairing, heartbeats, screen sharing, control commands, and file transfers continue over HTTPS using the Android platform trust store. Discovery is disabled for the default loopback-only server and for LAN configurations without a usable non-loopback host name. The LAN launcher adds a UDP 5081 firewall rule limited to the local subnet on Domain/Private profiles.

## Screen sharing

1. An Administrator requests a screen view from the WorkWatch PC viewer.
2. The TV companion displays a request. The TV owner must choose **Continue**.
3. Android displays its own screen-capture permission prompt. The TV owner must approve that too.
4. Only then does the companion start its foreground capture service and send downscaled JPEG frames over HTTPS.
5. The PC viewer can stop the session. The TV owner can stop sharing by closing the companion app or using Android's active screen-sharing controls.

The capture target is approximately one frame per second and no more than 1280 pixels on the longest edge. Frames are held temporarily in server memory for live viewing and are not written to disk by the screen-share pipeline. Sessions expire server-side. Android may vary in its MediaProjection behaviour across firmware versions.

## Remote control

1. On the TV, the owner manually enables **WorkWatch Remote Control** in Android Accessibility settings. This permission is separate from pairing and screen sharing.
2. An Administrator requests control from the WorkWatch PC TV viewer.
3. The TV displays an approval prompt naming the requested actions. The owner chooses **Allow control** or **Decline**.
4. After approval, the PC touchpad supports tap and swipe gestures. Back, Home, and text entry into the currently focused editable field are also available.
5. The TV owner can press **Stop remote control** in the companion app. The PC administrator can stop the session from the viewer. Sessions are temporary and expire server-side.

The Accessibility service does not collect or transmit accessibility event contents. Android's accessibility and gesture support varies by device and application, so successful command delivery does not guarantee every app or screen will respond as expected. A hardware-style mouse pointer is not guaranteed.

## File transfer

An Administrator selects a paired TV in the PC dashboard, chooses a file, and sends it to the TV. The companion polls for queued transfers while open, downloads each file, and acknowledges it. The server deletes the file after acknowledgement or expiry. Acknowledgement currently happens after download; if opening the file fails afterward, send it again from the PC.

Files are limited to 100 MB each, with no more than 10 pending transfers per TV. The TV must be paired and the companion app must be open and connected. APK installation always requires the Android system installer and the user's confirmation.
