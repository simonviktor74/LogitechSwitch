# LogiSwitch

An open source alternative to Logitech Flow's "switch both" behaviour: when you press an
Easy-Switch key on the keyboard, the mouse follows to the same channel.

Status: **prototype** (command line, Windows, .NET 10). Tested with an MX Keys (gen 1) and an
MX Master 2S on Unifying receivers.

## How it works

Logitech devices speak HID++ 2.0. Two features matter:

| Feature | ID | Used for |
|---|---|---|
| CHANGE_HOST | `0x1814` | `getHostInfo` (fn 0) and `setCurrentHost` (fn 1, 0-based channel) |
| REPROG_CONTROLS_V4 | `0x1B04` | divert the Easy-Switch keys (CIDs `0x00D1`, `0x00D2`, `0x00D3`) |

The keyboard does **not** announce which channel was pressed before it leaves. So instead of
watching it leave, `follow` *diverts* the three Easy-Switch keys. A diverted key no longer
switches the keyboard; it sends a HID++ notification to this PC instead. The app then:

1. gives the keys back to the keyboard (so they work normally on the other computer),
2. sends `setCurrentHost(n)` to the mouse,
3. sends `setCurrentHost(n)` to the keyboard.

When the keyboard comes back to this PC, the app diverts the keys again. Pair both devices to
the same channel number on every computer (e.g. PC = 3, laptop A = 1, laptop B = 2).

## Solution layout

```
LogiSwitch.slnx                  open in Visual Studio 2022 (17.13+) or Rider
Directory.Build.props            shared settings (net10.0, nullable, version)
Directory.Packages.props         central NuGet versions

LogiSwitch.Core/                 class library
  Transport/                     HidppEndpoint: opens the receiver / Bluetooth HID++ collections
  Protocol/                      Feature and control IDs, notification parsing, HidppException
  Devices/                       HidppDevice, DeviceSession (discovery), ReprogControl, DeviceKind
  Switching/                     EasySwitchFollower: the "mouse follows keyboard" logic

LogiSwitch.Cli/                  console app (logiswitch.exe)
  Commands/                      ICommand and one class per command
  Common/                        console helpers
  Properties/launchSettings.json Visual Studio debug profiles (list, follow, watch, ...)

LogiSwitch.Core.Tests/           xUnit tests, same folders as the library
```

## Build and test

```powershell
dotnet build
dotnet test
```

## Usage

```powershell
dotnet run --project LogiSwitch.Cli -- list                # devices, features, channels, divertable keys
dotnet run --project LogiSwitch.Cli -- watch               # log raw HID++ traffic
dotnet run --project LogiSwitch.Cli -- divert-test         # divert + restore the Easy-Switch keys
dotnet run --project LogiSwitch.Cli -- follow --dry-run    # print Easy-Switch presses, switch nothing
dotnet run --project LogiSwitch.Cli -- follow              # the real thing
dotnet run --project LogiSwitch.Cli -- switch mouse 2      # send the mouse to channel 2
dotnet run --project LogiSwitch.Cli -- restore             # give the Easy-Switch keys back if the app was killed
```

Set `LOGISWITCH_DEBUG=1` to print every HID++ report sent and received.

If the app is killed while `follow` runs, the Easy-Switch keys stay diverted (they do nothing)
until you run `restore` or switch the keyboard off and on.

## Credits

Protocol details from [Solaar](https://github.com/pwr-Solaar/Solaar) and
[logitech-flow-kvm](https://github.com/coddingtonbear/logitech-flow-kvm).
Not affiliated with Logitech.

## License

MIT
