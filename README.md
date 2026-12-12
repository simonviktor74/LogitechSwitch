# LogiSwitch

**Press Easy-Switch on your Logitech keyboard, and your mouse follows.**

Logitech's MX keyboards and mice can each be paired with three computers, but every device switches
on its own. Change the keyboard to your laptop and the mouse stays behind on the PC. Logitech Flow
tries to solve this with a network connection between computers and cursor-at-the-edge switching.
LogiSwitch takes a simpler route: it listens to the keyboard's Easy-Switch keys and sends the mouse
to the same channel. No network, no server, no Logitech account.

> **Status: early (v0.1.0).** Windows only. Tray app and command line tool. Works between a desktop (USB receiver)
> and laptops (Bluetooth). See the [Roadmap](#roadmap).

## Supported devices

Any Logitech device that supports the HID++ 2.0 `CHANGE_HOST` feature should work as the mouse.
The keyboard must also let its Easy-Switch keys be *diverted* (see [How it works](#how-it-works)).
Run `list` to check your own devices.

| Device | Connection | Status |
|---|---|---|
| MX Keys (1st gen) + MX Master 2S | Unifying receiver (each on its own) | Mouse follows the keyboard |
| MX Keys (1st gen) + MX Master 2S | Bluetooth (Windows laptop) | Mouse follows the keyboard |
| Bolt receivers | | Expected to work, not tested yet |

Tested on Windows 11 with .NET 10. Reports for other devices are very welcome.

## How it works

Logitech devices speak a vendor protocol called HID++ 2.0. LogiSwitch uses two of its features:

| Feature | ID | Used for |
|---|---|---|
| `CHANGE_HOST` | `0x1814` | read the current channel, and tell a device to jump to channel 1, 2 or 3 |
| `REPROG_CONTROLS_V4` | `0x1B04` | *divert* the Easy-Switch keys (control IDs `0x00D1`, `0x00D2`, `0x00D3`) |

The keyboard does **not** say which channel you picked before it disconnects. So instead of
watching it leave, LogiSwitch *diverts* the three Easy-Switch keys. A diverted key no longer
switches the keyboard. It sends a message to the app instead. When you press Easy-Switch *n*, the app:

1. gives the keys back to the keyboard, so they work normally on the other computer,
2. sends `CHANGE_HOST(n)` to the mouse,
3. sends `CHANGE_HOST(n)` to the keyboard.

When the keyboard comes back to this computer, the app diverts the keys again.

**Setup tip:** pair the keyboard and mouse to the **same channel number** on every computer,
for example laptop A = 1, laptop B = 2, PC = 3, and run LogiSwitch on **every** computer. The
computer you leave is the one that sends the mouse along, so each one needs the app for switching away from it.

## Do I need Logi Options+?

No. LogiSwitch talks to the devices directly and does not use Logi Options+, Logitech Flow or a
Logitech account. You can uninstall Options+ if you only used it for Flow.

LogiSwitch has been tested both with Options+ uninstalled and with it running. If you keep Options+,
**turn Flow off** in it, so the two don't both try to move the mouse.
If the Easy-Switch keys behave oddly while both are running, please open an issue.

## Download

Get the latest zip from [Releases](https://github.com/simonviktor74/LogitechSwitch/releases). It has:

- `LogiSwitch.exe`, the tray app. This is the one you want.
- `logiswitch-cli.exe`, the command line tool (for `list`, `restore` and troubleshooting).

Both are single files for 64-bit Windows 10/11 and need nothing else installed. Unzip them anywhere,
for example `%LOCALAPPDATA%\Programs\LogiSwitch`, start `LogiSwitch.exe`, and tick **Start with
Windows** in its menu. Do the same on every computer.

The exes are not code-signed, so Windows SmartScreen may say "Windows protected your PC" the first
time. Click **More info**, then **Run anyway**. If you'd rather not, build it yourself (below).

## Building from source

Requirements: Windows 10/11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
git clone https://github.com/simonviktor74/LogitechSwitch.git
cd LogitechSwitch
dotnet build
```

### Tray app

```powershell
dotnet run --project LogiSwitch.Tray
```

The tray icon shows this computer's channel number: **blue** while it is following the keyboard,
**grey** while paused or while the keyboard is on another computer. Its menu has:

- the status, and the keyboard and mouse it found
- **Pause / Resume**: pausing gives the Easy-Switch keys back to the keyboard
- **Recent activity** and **Open log file** (`%LOCALAPPDATA%\LogiSwitch\logiswitch.log`)
- **Start with Windows** (per-user, no admin rights)
- **Exit**, which gives the keys back first

To get a single exe for the other computers (this is how the release is built):

```powershell
dotnet publish LogiSwitch.Tray -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o publish
```

Copy `publish\LogiSwitch.exe` to each computer. It does not need .NET installed (about 50 MB).
For a small exe (under 1 MB) on computers that have the
[.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0), use `--no-self-contained` instead.

### Command line

```powershell
dotnet run --project LogiSwitch.Cli -- list                # devices, features, channels, divertable keys
dotnet run --project LogiSwitch.Cli -- follow --dry-run    # print Easy-Switch presses, switch nothing
dotnet run --project LogiSwitch.Cli -- follow              # make the mouse follow the keyboard
dotnet run --project LogiSwitch.Cli -- switch mouse 2      # send the mouse to channel 2
dotnet run --project LogiSwitch.Cli -- watch               # log raw HID++ traffic
dotnet run --project LogiSwitch.Cli -- divert-test         # divert, then restore the Easy-Switch keys
dotnet run --project LogiSwitch.Cli -- restore             # give the Easy-Switch keys back to the keyboard
```

With the release zip, use `logiswitch-cli list`, `logiswitch-cli restore` and so on instead of `dotnet run ...`.

Set the environment variable `LOGISWITCH_DEBUG=1` to print every HID++ report sent and received.

In Visual Studio, pick a launch profile (`list`, `follow (dry run)`, `follow`, `watch`, `restore`)
from the Start button.

### Safety notes

- While the tray app or `follow` runs, the Easy-Switch keys are diverted. If the app is killed
  (Task Manager, crash) instead of exited, the keys **stay diverted** and do nothing. Start the app
  again, run `logiswitch-cli restore`, or switch the keyboard off and on to get them back.
- Diversion is not persistent: a power cycle of the keyboard always restores the normal behaviour.
- `switch` really moves the device away from this computer. Make sure you can reach it on the other one.

### Bluetooth notes

- When the keyboard comes back to a Bluetooth computer, its connection often drops and returns once
  more within a second or two. LogiSwitch checks for it every 2 seconds and retries until the
  Easy-Switch keys are taken over again. The "Recent activity" menu and the log file
  (`%LOCALAPPDATA%\LogiSwitch\logiswitch.log`) show each step.
- Switching away from a Bluetooth computer can take a moment, because both devices are told to
  leave over the same radio. Switching from a receiver (USB) computer is close to instant.
- A Bluetooth mouse that is on another computer is looked for every 10 seconds, and again on every
  Easy-Switch press.

### Debugging: IOException in HidSharp.dll

Older builds showed `Exception thrown: 'System.IO.IOException' in HidSharp.dll` in Visual Studio's
Output window on every switch away from a Bluetooth computer. HidSharp's `Read` throws that when the
device disappears in the middle of a read. On Windows LogiSwitch now reads the HID++ collections with
plain Win32 calls on a handle of its own (writes still go through HidSharp), so a leaving device just
ends the read with Windows error 1167 (device not connected), which the log shows as
`keyboard connection closed (Windows error 1167)`.

## Solution layout

```
LogiSwitch.slnx                  open in Visual Studio 2022 (17.13+) or Rider
Directory.Build.props            shared settings (net10.0, nullable, version)
Directory.Packages.props         central NuGet versions

LogiSwitch.Core/                 class library
  Transport/                     HidppEndpoint: opens the receiver / Bluetooth HID++ collections
  Protocol/                      feature and control IDs, notification parsing, HidppException
  Devices/                       HidppDevice, DeviceSession (discovery), ReprogControl, DeviceKind
  Switching/                     EasySwitchFollower ("mouse follows keyboard"), FollowSupervisor (reconnects)

LogiSwitch.Cli/                  console app (logiswitch-cli.exe)
  Commands/                      ICommand and one class per command
  Common/                        console helpers
  Properties/launchSettings.json Visual Studio launch profiles

LogiSwitch.Tray/                 tray app (LogiSwitch.exe, Windows Forms)
  Tray/                          TrayApplicationContext (menu, status), TrayIconRenderer
  Startup/                       IAutostartService, RegistryAutostartService
  Common/                        ActivityLog

LogiSwitch.Core.Tests/           xUnit tests, same folders as the library
```

```powershell
dotnet build
dotnet test
```

## Roadmap

- [x] HID++ discovery over Unifying receivers
- [x] Switch a device's channel (`CHANGE_HOST`)
- [x] Divert Easy-Switch keys and make the mouse follow
- [x] Mouse follows the keyboard between a PC (receiver) and a laptop (Bluetooth)
- [x] Windows tray app with autostart
- [x] Laptop (Bluetooth) and PC (receiver) tested together
- [ ] Confirm with all three computers
- [x] Release with ready-to-run exes on GitHub
- [ ] Installer, code signing
- [ ] Both directions: switching the mouse moves the keyboard too
- [x] Bluetooth: Easy-Switch keys detected on a laptop (dry run)
- [x] Bluetooth: open the devices again when the keyboard comes back
- [ ] Bolt receiver testing
- [ ] Linux and macOS

## Contributing

Issues and pull requests are welcome. If your device does not work, please open an issue with the
output of `list` (and `watch`, if you can) attached.

## Credits

Protocol details were learned from [Solaar](https://github.com/pwr-Solaar/Solaar) and
[logitech-flow-kvm](https://github.com/coddingtonbear/logitech-flow-kvm).
Device access uses [HidSharp](https://software.seekye.com/hidsharp) (Apache 2.0).

LogiSwitch is an independent project. It is not affiliated with or endorsed by Logitech.
Logitech, MX Keys, MX Master, Unifying, Bolt and Flow are trademarks of Logitech.

## License

[MIT](LICENSE)
