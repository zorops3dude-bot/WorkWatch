# WorkWatch TV Connect Android app

This directory contains the first Android TV companion-app foundation for the Ematic AGT419 (Android 10).

## Current state

- Native Android application module is scaffolded.
- Leanback launcher entry point is present so the app can appear in the Android TV app launcher.
- The initial screen reports the model and Android release at runtime.
- Administrator-issued, eight-digit, single-use pairing codes are implemented in the WorkWatch server. Codes expire after five minutes.
- The TV companion has an HTTPS pairing form and stores its returned device token encrypted with Android Keystore.
- Once paired, the app sends a heartbeat every 20 seconds while the app remains open, so the TV can appear in the WorkWatch device list.
- File transfer, APK receiving, remote input, and screen sharing are not implemented yet.

## Build

The GitHub Actions workflow `.github/workflows/tv-connect-android.yml` builds a debug APK and publishes it as the `WorkWatch-TV-Connect-debug` artifact when the workflow runs.

The build uses JDK 17, Gradle 8.9, Android Gradle Plugin 8.7.3, compile SDK 35, and minimum SDK 23. The app targets SDK 29 initially to match the Android 10 test target; target SDK and permission behaviour must be reviewed before a release build.

## Next implementation steps

1. Add authenticated TV pairing with one-time codes and revocation.
2. Add a bounded file-receive flow and Android's system document/package installer handoff.
3. Add explicitly approved remote-control support where the AGT419 firmware permits it.
4. Add Android MediaProjection screen capture with visible system consent and a persistent sharing indicator.

## Pairing protocol (first milestone)

1. An Administrator signs into WorkWatch and selects **Generate TV pairing code** in the TV Connect panel.
2. The code is valid for five minutes and can be redeemed once.
3. On the TV, open WorkWatch TV Connect, enter the WorkWatch HTTPS LAN address and the code, then select Pair.
4. The server creates a normal WorkWatch device record for the TV and returns a random bearer token once.
5. The TV companion encrypts that token with an Android Keystore AES-GCM key and sends an authenticated heartbeat every 20 seconds while the app is open.

The default WorkWatch server binds to loopback only. The TV cannot connect until an Administrator deliberately enables the documented trusted HTTPS LAN mode and the TV trusts the configured certificate. Do not use plain HTTP, router port forwarding, or an internet-facing listener as a workaround.

A successful CI build is not proof of compatibility with the physical AGT419. Install and test on the user's device before describing any feature as working.
