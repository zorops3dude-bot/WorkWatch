# WorkWatch TV Connect Android app

This directory contains the first Android TV companion-app foundation for the Ematic AGT419 (Android 10).

## Current state

- Native Android application module is scaffolded.
- Leanback launcher entry point is present so the app can appear in the Android TV app launcher.
- The initial screen reports the model and Android release at runtime.
- Network permissions and network services are not enabled as a working feature yet.
- Pairing, file transfer, APK receiving, remote input, and screen sharing are not implemented in this initial foundation.

## Build

The GitHub Actions workflow `.github/workflows/tv-connect-android.yml` builds a debug APK and publishes it as the `WorkWatch-TV-Connect-debug` artifact when the workflow runs.

The build uses JDK 17, Gradle 8.9, Android Gradle Plugin 8.7.3, compile SDK 35, and minimum SDK 23. The app targets SDK 29 initially to match the Android 10 test target; target SDK and permission behaviour must be reviewed before a release build.

## Next implementation steps

1. Add authenticated TV pairing with one-time codes and revocation.
2. Add a bounded file-receive flow and Android's system document/package installer handoff.
3. Add explicitly approved remote-control support where the AGT419 firmware permits it.
4. Add Android MediaProjection screen capture with visible system consent and a persistent sharing indicator.

A successful CI build is not proof of compatibility with the physical AGT419. Install and test on the user's device before describing any feature as working.
