# ClawMode

ClawMode is an unofficial Windows tray utility for the MSI Claw 8 AI+. Press the front-left MSI button to switch between Desktop and Gamepad modes without opening MSI Center M. On the tested device, the controller lights show blue in Desktop mode and green in Gamepad mode.

I built ClawMode because I found it frustrating to open MSI Center M just to switch controller modes. I wanted to press a button, switch modes, and get back to what I was doing.

## Download and run

1. Open [Releases](https://github.com/mirrkoh/clawmode/releases) and download `ClawMode-v0.1.0-win-x64.zip` from **Assets**.
2. Extract it to a folder you can write to and keep there. Run `ClawModeTray.exe` with no arguments. The tray icon may be under the Windows notification area's hidden icons.
3. Press and release the front-left MSI button, or double-click the tray icon. Right-click the icon to select a mode, check the current mode, show a touch button, or exit.

Starting the tray app leaves the current controller mode in place and syncs the lights. A normal switch is silent. The Windows build uses Italian menu labels. Choose **Esci** to exit cleanly and let the app attempt to restore the original lighting.

If the MSI button also opens MSI Center M, use the tray menu to switch modes. ClawMode leaves the vendor software and its Windows tasks alone. The vendor button handler may still respond independently.

### Start at sign-in (optional)

The portable ZIP runs on demand. For automatic startup, open **Task Scheduler** and create a task for your Windows user:

- Set the trigger to **At log on** for your user, with no delay.
- Set the action to **Start a program** and browse to your extracted `ClawModeTray.exe`. Set **Start in** to the folder containing it.
- Select **Run only when user is logged on**, leave **Run with highest privileges** unchecked, and allow the task to run on battery if desired.

To turn off automatic startup, disable the ClawMode task you created. To remove the portable app, exit it, remove that task if you created one, and delete the extracted folder.

## Compatibility and limits

- Tested on an MSI Claw 8 AI+ A2VM Polar Tempest Edition (board MS-1T52, Intel Core Ultra 7 258V), Windows 11 Home x64 build 26300, controller firmware 2.30. Requires Windows x64 and .NET Framework 4.x.
- The physical button was tested in both directions on that device. The scheduled task was started manually in an active session. Timing at the next real sign-in, in-game behavior, and recovery after sleep or reconnect remain unverified.
- RGB updates are restricted to the tested firmware and are written to controller RAM. The app checks the active profile before it writes and attempts a restore on normal exit. A forced exit can skip that restore.
- Windows HID APIs provide the controller interface. MSI Foundation Service was present during testing, so operation with that service stopped or absent remains unverified.
- The app stores diagnostic text files and lighting backups in its own folder. Keep these local if you report an issue, or review them for device details before sharing them.

### Hardware links

[Official MSI product specifications](https://www.msi.com/Handheld/Claw-8-AI-Plus-Polar-Tempest-Edition-A2VMX/Specification)

**Amazon affiliate links** · 🇮🇹 [Italy](https://link.amazon/B0eSy06Mt) · 🇬🇧 [UK](https://link.amazon/B07Tw74Hd) · 🇺🇸 [US](https://link.amazon/B0c2lx3Ip)

If you were already planning to buy one, a qualifying purchase through one of these links is an optional way to thank me for ClawMode. As an Amazon Associate I earn from qualifying purchases.

## Build from source

On Windows x64, run the build script in PowerShell from the project folder:

```powershell
.\build.ps1
```

The script uses the Windows .NET Framework C# compiler and generates `ClawModeTray.exe` and `ClawMode.exe`. The optional command-line utility accepts `status`, `toggle`, `desktop`, `gamepad`, and `stop`, among other diagnostic commands.

## Possible future updates

When I have time, I'd like to add screenshots, more settings, and more control over the lighting.

## License and references

ClawMode is released under the [MIT License](LICENSE). Implementation references include the [Handheld Companion MSI device notes and code](https://github.com/Valkirie/HandheldCompanion/tree/main/HandheldCompanion/Devices/MSI) and [ClawConfigurator hardware notes](https://github.com/Stev3FrencH/ClawConfigurator/blob/main/docs/hardware-notes.md). Those projects retain their own licenses. ClawMode is an independent project and is unaffiliated with MSI.
