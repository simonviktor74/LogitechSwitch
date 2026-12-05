# LogiSwitch

**Press Easy-Switch on your Logitech keyboard, and your mouse follows.**

Logitech's MX keyboards and mice can each be paired with three computers, but every device switches
on its own. Change the keyboard to your laptop and the mouse stays behind on the PC. Logitech Flow
tries to solve this with a network connection between computers and cursor-at-the-edge switching.
LogiSwitch takes a simpler route: it listens to the keyboard's Easy-Switch keys and sends the mouse
to the same channel. No network, no server, no Logitech account.

> **Status: early prototype.** Command line only, Windows only. A tray app is next (see [Roadmap](#roadmap)).

## Supported devices

Any Logitech device that supports the HID++ 2.0 `CHANGE_HOST` feature should work as the mouse.
The keyboard must also let its Easy-Switch keys be *diverted* (see [How it works](#how-it-works)).
Run `list` to check your own devices.

| Device | Connection | Status |
|---|---|---|
| MX Keys (1st gen) | Unifying receiver | Detected, Easy-Switch keys divertable |
| MX Master 2S | Unifying receiver | Detected, `CHANGE_HOST` supported |
| MX Keys, MX Master 2S | Bluetooth (Windows laptop) | Easy-Switch keys detected |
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
for example PC = 1, laptop A = 2, laptop B = 3.

## Getting started

Requirements: Windows 10/11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
git clone https://github.com/simonviktor74/LogitechSwitch.git
cd LogitechSwitch
dotnet build
dotnet run --project LogiSwitch.Cli -- list
```

### Commands

```powershell
dotnet run --project LogiSwitch.Cli -- list                # devices, features, channels, divertable keys
dotnet run --project LogiSwitch.Cli -- follow --dry-run    # print Easy-Switch presses, switch nothing
dotnet run --project LogiSwitch.Cli -- follow              # make the mouse follow the keyboard
dotnet run --project LogiSwitch.Cli -- switch mouse 2      # send the mouse to channel 2
dotnet run --project LogiSwitch.Cli -- watch               # log raw HID++ traffic
dotnet run --project LogiSwitch.Cli -- divert-test         # divert, then restore the Easy-Switch keys
dotnet run --project LogiSwitch.Cli -- restore             # give the Easy-Switch keys back to the keyboard
```

Set the environment variable `LOGISWITCH_DEBUG=1` to print every HID++ report sent and received.

In Visual Studio, pick a launch profile (`list`, `follow (dry run)`, `follow`, `watch`, `restore`)
from the Start button.

### Safety notes

- While `follow` runs, the Easy-Switch keys are diverted. If the app is killed instead of stopped
  with Ctrl+C, the keys **stay diverted** and do nothing. Run `restore`, or switch the keyboard
  off and on, to get them back.
- Diversion is not persistent: a power cycle of the keyboard always restores the normal behaviour.
- `switch` really moves the device away from this computer. Make sure you can reach it on the other one.
- Logi Options+ can run at the same time. If it fights over the keys, close it while testing.

## Solution layout

```
LogiSwitch.slnx                  open in Visual Studio 2022 (17.13+) or Rider
Directory.Build.props            shared settings (net10.0, nullable, version)
Directory.Packages.props         central NuGet versions

LogiSwitch.Core/                 class library
  Transport/                     HidppEndpoint: opens the receiver / Bluetooth HID++ collections
  Protocol/                      feature and control IDs, notification parsing, HidppException
  Devices/                       HidppDevice, DeviceSession (discovery), ReprogControl, DeviceKind
  Switching/                     EasySwitchFollower: the "mouse follows keyboard" logic

LogiSwitch.Cli/                  console app (logiswitch.exe)
  Commands/                      ICommand and one class per command
  Common/                        console helpers
  Properties/launchSettings.json Visual Studio launch profiles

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
- [ ] Confirm end-to-end on real hardware across three computers
- [ ] Windows tray app with autostart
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
