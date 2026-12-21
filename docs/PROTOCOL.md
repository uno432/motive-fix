# MV7+ control protocol

Everything here was worked out by observing the official MOTIV Mix app talking to an MV7+ (firmware 1.6.0.1),
then confirmed by writing values and checking the official app's UI. Corrections and additions are welcome.

## Transport

| | |
|---|---|
| USB ID | VID `0x14ED` (Shure), PID `0x1019` (MV7+) |
| Interface | `MI_00` is HID. `MI_01` is standard USB Audio Class 2.0 and is not used here. |
| Collection | the HID top-level collection with **usage page `0xFF01`** (`Col01`) |
| Reports | 64-byte input/output reports, report ID `0x01`, sent with plain `WriteFile`/`ReadFile` |

No admin rights or special drivers are needed: Windows' built-in HID driver handles it.

## Frame layout

```
offset  0    1    2  3   4     5     6     7     8     9     10    11   12..15   16..      last 2
       +----+----+-----+-----+-----+-----+-----+-----+-----+-----+----------+--------+---------+
       | 01 | n  |11 22| seq |flag | 08  | len | 70  | len | op  | 02 |  addr    | value  | crc16   |
       +----+----+-----+-----+-----+-----+-----+-----+-----+-----+----------+--------+---------+
        rid  body length (from 11 22 through the CRC)
```

| Field | Meaning |
|---|---|
| `01` | HID report ID |
| `n` | number of body bytes, counted from `11 22` through the CRC |
| `11 22` | magic |
| `seq` | sequence number; any value, incremented per message |
| `flag` | `03` for requests (get), `00` for sets |
| `08 len 70 len` | header; `len` = number of bytes from `op` through the CRC |
| `op` | operation (see below) |
| `02` | constant |
| `addr` | 4-byte big-endian setting address |
| `value` | setting value (empty for a get) |
| `crc16` | **CRC-16/ARC** (poly `0x8005` reflected, init `0`, xorout `0`) over the body from `11 22` up to the end of the value, stored **big-endian** |

The rest of the 64-byte report is zero padding.

### Operations

| op | Direction | Meaning |
|---|---|---|
| `01` | host → mic | get value at `addr` |
| `02` | host → mic | set value at `addr` |
| `03` | mic → host | response to a get: `addr` + current value |
| `04` | mic → host | notification: value at `addr` changed (touch panel, another app, or a set) |
| `09` | mic → host | status after a set (short frame, `70 06 09 00 00 01`) |

### Writing a value

The official app sends every set as two messages:

```
11 22 <seq> 00 08 <len> 70 <len> 02 02 <addr> <value> <crc>     set
11 22 <seq> 03 08 05    70 05    01 00 00 <crc>                  status request
```

The mic replies with an op `09` status frame about 10 ms later, then a `04` notification with the new value.

**Wait for the `09` reply before sending the next set.** The mic silently drops sets that arrive while it's still
handling the previous one. A burst of 32 back-to-back sets without waiting lost the final value. With waiting, all 32 arrived.
MOTIV Mix itself sends slider changes roughly every 100 ms.

## Settings map

Value encodings:

- **bool** is 1 byte: `00` = off, `01` = on.
- **u8** is 1 byte.
- **s16** is a 2-byte big-endian signed integer.
- **dB** is an s16 in hundredths of a dB (`02 BC` = 700 = +7.0 dB).
- **color** is `00 RR GG BB`.
- **text** is `00 <len> <ascii…>`.

| Address | Name (preset key) | Type | Values | Official app label |
|---|---|---|---|---|
| `01 00 00 12` | model | text | read-only, e.g. `MV7+` | |
| `01 00 00 02` | serial | text | read-only | Device serial |
| `02 00 01 04` | mute | bool | 1 = muted | Mute button |
| `01 0C 00 60` | mute-button | bool | 1 = touch-panel mute **enabled** | "Disable Mute Button" (inverted) |
| `02 00 01 85` | auto-level | bool | | Gain → Auto-level |
| `02 00 01 02` | gain | dB | 0 … 36 dB | Gain → Manual |
| `02 00 01 F3` | gain-lock | bool | | Gain lock (padlock) |
| `02 00 01 5C` | compressor | u8 | 0 Off, 1 Light, 2 Med, 3 Heavy | Compressor |
| `02 00 01 51` | limiter | bool | | Limiter |
| `02 00 01 86` | monitor-mic | u8 | 0 … 100 % | Monitor Mix → Mic Level |
| `02 03 01 86` | monitor-playback | u8 | 0 … 100 % | Monitor Mix → Playback Level |
| `02 00 02 04` | tone | s16 | -100 (dark) … 0 (natural) … 100 (bright), steps of 10 | Tone |
| `02 00 03 82` | reverb | bool | | Reverb on Output |
| `02 00 03 85` | reverb-monitoring | bool | | Apply to Direct Monitoring |
| `02 00 03 83` | reverb-type | u8 | 0 Studio, 1 Plate, 2 Hall | Reverb type |
| `02 00 03 84` | reverb-intensity | u8 | 0 … 100 | Intensity |
| `02 00 01 58` | denoiser | bool | | Real-time Denoiser |
| `02 00 03 81` | popper-stopper | bool | | Popper Stopper |
| `02 00 01 06` | high-pass | u8 | 0 Off, 1 75 Hz, 2 150 Hz | High Pass Filter |
| `01 0C 00 A4` | led-behavior | u8 | 0 Live, 1 Pulsing, 2 Solid | LEDs → Behavior |
| `01 0C 00 42` | led-brightness | u8 | 3 Low, 4 Med, 5 High, 6 Max | LEDs → Brightness |
| `01 0C 00 A5` | meter-theme | u8 | 0 Shure, 1 Custom | LEDs → Meter Color Theme |
| `01 0C 00 A2` | led-color | color | | Custom meter colour |

### Seen but not understood

The official app reads these but has no control for them. Help identifying them is welcome.
Don't write to them unless you know what they do.

| Address | Typical value | Notes |
|---|---|---|
| `01 0C 00 96` | `00` | |
| `01 0C 00 A6` | `00` | |
| `01 0C 00 A0` | | |
| `01 0C 00 98` | `00 FF FF FF` | colour (white) |
| `01 0C 00 99` | `00 1F 1F 1F` | colour (dark grey) |
| `01 0C 00 A3` | `00 B2 FF 33` | colour: the green of the "Shure" meter theme |
| `01 00 00 04`, `01 00 00 05`, `01 00 00 21`, `01 00 00 FA` | | device info |
| `02 01 01 02` | `27 10` (10000) | |
| `01 03 00 02`, `01 03 00 10`, `01 03 00 20` | | read once at start-up |

The official app also exchanges some larger, encrypted-looking messages at start-up (different header, not `70`).
They're not needed to read or change any setting.
