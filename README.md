# Bluetooth Battery Tray

A small Windows tray app that shows the battery percentage of your connected Bluetooth devices, and of Logitech devices on a USB receiver, next to the clock.

- The tray icon is the battery number. It turns red when the battery is low.
- Click or right-click the icon to choose which devices are shown, or to open Settings.
- Choose one of two icon styles in Settings: **one icon per device**, or **one icon with the lowest battery** that lists every shown device as soon as you point at it.
- An optional mini bar floats near the taskbar with all shown devices. Turn it on in Settings, drag it where you want it, and right-click it for the menu. It hides while a full screen app is running.
- Settings also covers the refresh interval, low battery notifications, and **Start with Windows and keep it running**.

## Keeping it running

With **Start with Windows and keep it running** on, the app starts when you sign in. A scheduled task named `BluetoothBatteryTray` also checks every 5 minutes and starts the app again if it has stopped, for example after a crash or if another program closed it. When the app is already running, the check ends right away.

Choose **Exit** from the menu to close the app and keep it closed. It starts again the next time you sign in, or when you open it yourself. To turn all of this off, untick the option in Settings.

To turn it on without opening Settings, run `.\dist\BluetoothBatteryTray.exe --enable-startup`.

If you move the app to another folder, turn the option off and on again so Windows finds it in the new place.

## Build and run

Nothing needs installing. The build uses the C# compiler that is included with Windows (.NET Framework 4.x).

```powershell
.\build.cmd
.\dist\BluetoothBatteryTray.exe
```

Windows 11 puts new tray icons behind the `^` arrow. To keep the icon visible, drag it from there onto the taskbar, or use the link in Settings.

## If Windows blocks the app (Smart App Control)

You may see "An Application Control policy has blocked this file", or a message that Smart App Control blocked the app. The app is not code signed, and Smart App Control blocks unsigned apps it does not recognize. It judges every build separately, so one build can run and the next one can be blocked.

Windows has no exception for a single app. If your build is blocked, Smart App Control has to be off for the app to run, including when it starts with Windows:

1. Open **Windows Security > App & browser control > Smart App Control settings**.
2. Select **Off**.

**Know the risks before you turn it off:**

- It turns off for the whole PC, not just for this app. Windows stops blocking other unknown or unsigned apps too, including harmful ones.
- Microsoft Defender Antivirus and SmartScreen are separate features and stay on, but you lose a layer that blocks unknown apps before they run.
- You may not be able to turn it back on easily. Recent Windows 11 updates allow it, but older versions need Windows to be reset or reinstalled.
- If you turn it back on, it may block this app again.

Only turn it off if you accept this. Read the source and build the app yourself instead of running a copy from someone else. If Smart App Control is already off, or your build runs, you do not need to change anything.

## Which devices work

**Bluetooth devices:** the app shows the battery level that Windows itself reports, the same one as in **Settings > Bluetooth & devices**. Bluetooth LE devices with the standard battery service and most hands-free headsets report one. Devices that only share it through the maker's own app appear as "battery not reported".

**Logitech devices on a USB receiver:** Windows does not know these levels, so the app asks the device directly using Logitech's HID++ 2.0 protocol. Tested with a G502 LIGHTSPEED on a Lightspeed receiver. Other Lightspeed, Unifying and Bolt devices that support HID++ 2.0 should work too. Some mice report only a voltage, so their percentage is an estimate and can differ a little from G HUB. A mouse that lies still goes to sleep and cannot answer, so it may only show up once you move it. After that it keeps its last known level for 12 hours. If you pair another device to the receiver, restart the app.

Wireless receivers from other brands are not supported, because each brand uses its own protocol.

## Power use

The app sleeps between refreshes (every 60 seconds by default) and only redraws when a level changes. It asks Logitech devices every 5 minutes, or at each refresh until a new one has answered.

## Command line options

| Option | Effect |
| --- | --- |
| `--list` | Print the detected devices and exit. Pipe the output to see it: `.\dist\BluetoothBatteryTray.exe --list \| Out-String` |
| `--settings` | Open the Settings window at launch |
| `--demo` | Use made-up devices instead of real ones |
| `--config <file>` | Use a different settings file |
| `--enable-startup` | Turn on Start with Windows and keep it running, then exit |

Settings are stored in `%APPDATA%\BluetoothBatteryTray\settings.json`.
