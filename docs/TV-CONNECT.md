# WorkWatch TV Connect

## Target hardware

- Device: Ematic AGT419
- Android version: 10
- Firmware version: 10.1.19
- Security patch shown by the device: 5 August 2022
- Kernel shown by the device: 4.9.180

These details were read from the user's device photos. The exact Android API level, available system features, and manufacturer restrictions must still be confirmed by the companion app at runtime.

## Goal

Add TV Connect as a section inside the existing WorkWatch dashboard and provide a companion Android TV APK for the AGT419. This is an extension of WorkWatch, not a separate Windows product.

## Delivery stages

### Stage 1 — Pairing and file transfer
- Discover the TV on the same trusted LAN where supported; also provide a manual address/code fallback.
- Pair using a short-lived one-time code displayed on the TV and confirmed in the WorkWatch dashboard.
- Transfer user-selected files over the trusted LAN with size limits, progress, cancellation, and clear destination information.
- Support common media/document files and APK files.
- For APKs, save the received file and launch Android's package installer. The user must review and approve installation on the TV; WorkWatch must never silently install an APK.
- Do not expose a public internet listener. Require authenticated pairing and encrypted transport for network use.

### Stage 2 — TV remote
- Provide directional navigation, select, back, home, and supported keyboard/text input.
- Require a paired TV and an explicit, visible active-control session on the TV.
- Include an obvious stop/revoke control on both sides.
- Use only Android-supported APIs and user-granted permissions. Do not hide an Accessibility service or enable ADB silently. If full pointer or keyboard injection is not supported by the device, clearly show the supported controls instead of promising unrestricted control.

### Stage 3 — Live TV screen
- Request screen capture through Android's system consent flow.
- Display a persistent/visible sharing state and a local stop control on the TV.
- Stream only during an explicitly approved session; do not record or persist frames.
- Test performance on the AGT419 before claiming a usable frame rate.

## Security and privacy requirements

- Pair only on a trusted local network.
- Use short-lived pairing codes, per-TV credentials, revocation, and authenticated requests.
- Do not embed administrator passwords or reusable server secrets in the APK.
- Keep the default WorkWatch server loopback-only. Remote use must go through the existing opt-in HTTPS LAN deployment; never add an internet-facing listener or recommend router port forwarding.
- Validate file names, file sizes, file types, and destination paths. Treat received files as untrusted.
- APK installation always requires the Android package installer and the user's approval.
- No covert control, hidden capture, unattended installation, recording, microphone/camera access, or bypass of Android permission prompts.

## Technical investigation required before implementation

- Confirm the Android SDK/API level and whether the AGT419 firmware exposes Android TV APIs required for discovery, foreground services, screen capture, and input/accessibility.
- Verify whether the installed Android build allows the companion APK to be installed from the user's chosen transfer path.
- Choose and pin an Android Gradle Plugin/JDK/SDK combination supported by CI.
- Decide how the AGT419 will trust the WorkWatch HTTPS certificate. Do not downgrade to unauthenticated HTTP as a workaround.
- Verify actual device behaviour on the AGT419; emulator and CI tests are not hardware tests.

## Acceptance checklist

- [ ] TV appears in WorkWatch only after explicit pairing.
- [ ] User can revoke the TV pairing from WorkWatch.
- [ ] PC can send a small test file and the TV can open it.
- [ ] PC can send an APK and Android displays its normal installation confirmation.
- [ ] TV displays a visible notice while remote control is active and can stop it.
- [ ] TV displays a visible notice while screen capture is active and can stop it.
- [ ] All network features work only through authenticated, encrypted, trusted-LAN connections.
- [ ] Build and automated tests pass.
- [ ] Physical AGT419 tests are completed and documented separately from CI results.
