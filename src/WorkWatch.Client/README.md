# WorkWatch Windows client — first milestone

The client displays a normal WorkWatch setup/status window and a clearly named WorkWatch icon in the Windows notification area (system tray). Once configured, it sends a heartbeat every 15 seconds while running. It does not capture screens, log keystrokes, or monitor attendance.

## Requirements

- Windows 10
- .NET 8 SDK

## First-time setup

1. Register the authorised laptop in the WorkWatch dashboard.
2. Copy the device token shown after registration. It is displayed only once.
3. Build and launch the WorkWatch client. On first launch, a visible setup window asks for:
   - Server URL
   - Device token
4. Save the settings. WorkWatch stores them in:
   `%AppData%\WorkWatch\client.json`

The device token is protected with Windows DPAPI for the current Windows user before it is written to the settings file. It can be decrypted only in that user's Windows profile on that computer. Older development settings containing a plain-text token are migrated to DPAPI protection when opened.

Use `http://127.0.0.1:5080/` only when testing the server on the same PC. For another laptop, first deploy the server behind trusted HTTPS; then enter its `https://` URL. The client rejects plain HTTP URLs on other hosts.

The device token is a credential. Do not share it, include it in screenshots, or commit the configuration file to GitHub. DPAPI protects the saved token at rest; it does not replace HTTPS, device access controls, or token revocation.

## Build and run

From this folder:

```powershell
dotnet build
dotnet run
```

The WorkWatch window and system-tray icon remain visible while the client runs. Use the tray menu to open the status window, check the connection, reconfigure the server URL or device token, or exit.

To replace a rotated token, right-click the WorkWatch tray icon, choose **Reconfigure this device...**, paste the new one-time token, and save. The client protects the updated token with Windows DPAPI.

This prototype does not install itself, start with Windows, or include remote screen viewing. Those features require separate review and explicit, visible user controls.
