# Bluetooth Battery Tray

A small Windows tray app that shows the battery percentage of your connected Bluetooth devices next to the clock.

- The tray icon is the battery number. It turns red when the battery is low.
- Click or right-click the icon to choose which devices are shown, or to open Settings.
- Settings covers one icon per device or a single icon with the lowest battery, the refresh interval, low battery notifications, and starting with Windows.

## Build and run

Nothing needs installing. The build uses the C# compiler that is included with Windows (.NET Framework 4.x).

```powershell
.\build.cmd
.\dist\BluetoothBatteryTray.exe
```

Windows 11 puts new tray icons behind the `^` arrow. To keep the icon visible, drag it from there onto the taskbar, or use the link in Settings.

## Which devices work

The app shows the battery level that Windows itself reports, the same one as in **Settings > Bluetooth & devices**. Bluetooth LE devices with the standard battery service and most hands-free headsets report one. Devices that only share it through the maker's own app appear as "battery not reported".

## Command line options

| Option | Effect |
| --- | --- |
| `--list` | Print the detected devices and exit. Pipe the output to see it: `.\dist\BluetoothBatteryTray.exe --list \| Out-String` |
| `--settings` | Open the Settings window at launch |
| `--demo` | Use made-up devices instead of real ones |
| `--config <file>` | Use a different settings file |

Settings are stored in `%APPDATA%\BluetoothBatteryTray\settings.json`.
