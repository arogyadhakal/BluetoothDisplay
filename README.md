# Bluetooth Battery Tray

A small Windows tray app that shows the battery percentage of your connected Bluetooth devices, and of Logitech devices on a USB receiver, next to the clock.

- The tray icon is the battery number. It turns red when the battery is low.
- Click or right-click the icon to choose which devices are shown, or to open Settings.
- Choose one of two icon styles in Settings: **one icon per device**, or **one icon with the lowest battery** that lists every shown device as soon as you point at it.
- An optional mini bar floats near the taskbar with all shown devices. Turn it on in Settings, drag it where you want it, and right-click it for the menu. It hides while a full screen app is running.
- Settings also covers the refresh interval, low battery notifications, and starting with Windows.

## Build and run

Nothing needs installing. The build uses the C# compiler that is included with Windows (.NET Framework 4.x).

```powershell
.\build.cmd
.\dist\BluetoothBatteryTray.exe
```

Windows 11 puts new tray icons behind the `^` arrow. To keep the icon visible, drag it from there onto the taskbar, or use the link in Settings.

The app is not code signed, so Windows may block a build when Smart App Control is on (**Windows Security > App & browser control**). Windows has no exception for a single app.

## Which devices work

**Bluetooth devices:** the app shows the battery level that Windows itself reports, the same one as in **Settings > Bluetooth & devices**. Bluetooth LE devices with the standard battery service and most hands-free headsets report one. Devices that only share it through the maker's own app appear as "battery not reported".

**Logitech devices on a USB receiver:** Windows does not know these levels, so the app asks the device directly using Logitech's HID++ 2.0 protocol. Tested with a G502 LIGHTSPEED on a Lightspeed receiver. Other Lightspeed, Unifying and Bolt devices that support HID++ 2.0 should work too. Some mice report only a voltage, so their percentage is an estimate and can differ a little from G HUB. A sleeping mouse keeps its last known level for 30 minutes.

Wireless receivers from other brands are not supported, because each brand uses its own protocol.

## Power use

The app sleeps between refreshes (every 60 seconds by default) and only redraws when a level changes. It asks Logitech devices every 5 minutes, or at each refresh while one is not answering.

## Command line options

| Option | Effect |
| --- | --- |
| `--list` | Print the detected devices and exit. Pipe the output to see it: `.\dist\BluetoothBatteryTray.exe --list \| Out-String` |
| `--settings` | Open the Settings window at launch |
| `--demo` | Use made-up devices instead of real ones |
| `--config <file>` | Use a different settings file |

Settings are stored in `%APPDATA%\BluetoothBatteryTray\settings.json`.
