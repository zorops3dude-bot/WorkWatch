# WorkWatch Windows client — first milestone

The client displays a normal WorkWatch window and a clearly named WorkWatch icon in the Windows notification area (system tray). It sends a heartbeat every 15 seconds while running. It does not capture the screen, log keystrokes, or monitor attendance.

## Requirements

- Windows 10
- .NET 8 SDK

## Configure

1. Register the laptop with the server using `POST /api/devices`.
2. Copy the returned device token.
3. Create this file:

   `%AppData%\WorkWatch\client.json`

4. Add the following JSON, replacing the example values:

```json
{
  "serverUrl": "http://127.0.0.1:5080/",
  "deviceToken": "paste-the-device-token-here"
}
```

Use localhost only for testing on the same PC. For a client on another laptop, the server must first be deployed behind trusted HTTPS and the URL must begin with `https://`.

## Build and run

From this folder:

```powershell
dotnet build
dotnet run
```

The WorkWatch window and system-tray icon remain visible while the client runs. Use the tray menu to open the status window, check the connection, or exit.

This prototype does not yet install itself, start with Windows, or include remote screen viewing. Those features require separate review and explicit, visible user controls.
