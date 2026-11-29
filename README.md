# OlympusPlusPlugin

The server side of [OlympusPlus](https://github.com/Jacob-Lucado/OlympusPlus) for PlusEMU. OlympusPlus is the Olympus interface ported to PlusEMU; this plugin adds what that interface needs from the emulator and PlusEMU does not have on its own.

It needs a PlusEMU build with plugin packets (`[PacketId]`, the 12000-12999 range) and `IRoomEntryListener`.

## Features

- Room surface style: floor and wall opacity and tint, and the colour behind the room.
- Room ambient: colour grading for a room, fixed or as a day cycle.
- Builders Tool furni style: opacity, size, offset and tint, for one furni or the whole room.
- Hotel view landing page: artwork, the viewer's avatar, five promo boxes, community goals with votes and rewards, and the Hall of Fame.

More features follow.

## Build

```
dotnet build src -c Release -p:PlusEmuDir=/path/to/EMU
```

`PlusEmuDir` defaults to `../EMU` next to this folder.

## Install

Copy `src/bin/Release/plugin/OlympusPlus` into the emulator's `plugins` folder, so it holds `plugins/OlympusPlus/OlympusPlus.dll`, then restart the emulator. The plugin creates its tables on start.

## Settings

| Key in `server_settings` | Default | Use |
| --- | --- | --- |
| `olympus.hotel.timezone` | `America/New_York` | The time zone day cycles run on. |

## Permissions

PlusEMU only knows its own permission keys, so each staff tool uses the closest one:

| Tool | Key |
| --- | --- |
| Edit the hotel view landing page | `command.update_promotions` |

## Packets

`protocol/olympus-packets.json` lists every packet id. The client keeps the same table. After a change, copy the table here and run `python3 protocol/generate.py`.

## License

GPL-3.0, like PlusEMU and Olympus.
