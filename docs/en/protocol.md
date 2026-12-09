# Protocol and transport notes

This is a working specification inferred from the historical vendor protocol document and examples. Physical display correctness is not yet demonstrated. It is not a firmware specification or a promise of compatibility with every hardware revision.

![WinUSB communication path](../assets/architecture.png)

## Layers

`WPF/console → DeviceSession → IDeviceTransport → simulator / COM / WinUSB-HX`

WinUSB replaces the serial driver binding, not the keyboard controller. The transport configures the PL2303HX bridge; the keyboard still receives a serial byte stream at 1,000,000 baud, 8N1, without flow control.

The HX setup follows the control-transaction sequence and divisor encoding described by the Linux PL2303 implementation. At 1 Mbps the seven line-coding bytes are `80 01 00 80 00 00 08`, using the HX divisor form rather than an assumed direct baud value. See `Pl2303HxProtocol.cs` for the exact transactions and descriptor checks. Bulk endpoints are discovered, not hardcoded; the observed unit used IN `83` / OUT `02`. The interrupt endpoint is UART status, **not key input or OLED telemetry**.

### HX bridge initialization implemented here

All setup values below are hexadecimal. Requests execute in order after validating the USB descriptor and interface. This is a description of the implementation, **not a recommendation to send vendor requests to unrelated PL2303 devices**.

| Step | bmRequestType / bRequest | wValue | wIndex | Transfer |
| --- | --- | --- | --- | --- |
| 1 | `C0 / 01` | `8484` | `0000` | Read 1 byte |
| 2 | `40 / 01` | `0404` | `0000` | No payload |
| 3 | `C0 / 01` | `8484` | `0000` | Read 1 byte |
| 4 | `C0 / 01` | `8383` | `0000` | Read 1 byte |
| 5 | `C0 / 01` | `8484` | `0000` | Read 1 byte |
| 6 | `40 / 01` | `0404` | `0001` | No payload |
| 7 | `C0 / 01` | `8484` | `0000` | Read 1 byte |
| 8 | `C0 / 01` | `8383` | `0000` | Read 1 byte |
| 9 | `40 / 01` | `0000` | `0001` | No payload |
| 10 | `40 / 01` | `0001` | `0000` | No payload |
| 11 | `40 / 01` | `0002` | `0044` | HX setup |
| 12 | `40 / 01` | `0008` | `0000` | Data-pipe reset |
| 13 | `40 / 01` | `0009` | `0000` | Data-pipe reset |
| 14 | `21 / 20` | `0000` | `0000` | Write line coding: `80 01 00 80 00 00 08` |
| 15 | `21 / 22` | DTR/RTS mask | `0000` | Default `0000`; DTR bit 0, RTS bit 1 |
| 16 | `C0 / 01` | `0080` | `0000` | Read flow-control register byte |
| 17 | `40 / 01` | `0000` | `readByte & 0F` | Disable flow control |

The divisor is 384 from a 384 MHz base (`12 MHz × 32`), giving 1,000,000 baud. This is bridge-specific encoding, not an ordinary little-endian integer 1,000,000 in the line-coding field.

Descriptor checks require `067B:2303`, `bcdDevice=0300`, EP0=64 and `bcdUSB=0110` or `0101`. `0110` was recorded on the tested device; accepting `0101` in code is not independent hardware validation of that variant. Only interface 0 / alternate setting 0 is supported.

Finite bulk-pipe timeouts are configured (read 100 ms, write 1,000 ms); command and partial-response deadlines are enforced separately by the session. A synchronous native control transfer already in progress may not be immediately cancellable.

## Packets

Each command is **197 bytes**:

| Offset | Length | Meaning |
| --- | --- | --- |
| 0 | 1 | Command |
| 1 | 1 | Screen number or argument |
| 2 | 2 | Big-endian byte offset |
| 4 | 192 | Data |
| 196 | 1 | Additive sum of bytes 0–195, modulo 256 |

Screen numbers are 1–3. Hex values below are hexadecimal; brightness values are decimal.

| Command | Argument | Operation |
| --- | --- | --- |
| `00` | 0 | Ping |
| `01` | Screen | Upload one 192-byte row at the supplied offset |
| `02` | 0 | OLED ON |
| `03` | 0 | OLED OFF |
| `04` | Screen | Show the buffered image |
| `08` | 0 | Read device ID |
| `09` | 20, 40 or 60 | Set documented brightness value |

Unused fields in normal control packets are zero. No 0–100 brightness scale is established.

Example: brightness 60 is decimal `60` = hex `3C`. Its packet starts `09 3C 00 00`, has 192 zero data bytes and ends in checksum `45`. An ACK is `00 45`. The OFF packet starts `03 00 00 00` and ends in `03`.

## Responses

| Bytes | Meaning |
| --- | --- |
| `00 SS` | ACK with the device's computed checksum |
| `01 KK` | Key event, KK = 1, 2 or 3 |
| `02 HH LL` | Device ID, `(HH << 8) | LL` |

Reads may split messages into single bytes or combine messages. One reader owns the stream and maintains parser state; key events can arrive between command responses. Repeated KEY events are raw firmware events, not necessarily distinct presses.

There are no documented voltage/current queries, display-health responses, framebuffer readback, or key-up messages in this implementation. A checksum ACK is not optical feedback.

## Synchronization and failure policy

The original procedure sends zeros until an ACK header appears, then consumes the second byte. That byte need not be zero: a partially transmitted old packet can have a nonzero sum.

The current session:

1. Bounds opening/synchronization by a global deadline and maximum sync-byte count.
2. Sends individual zero bytes at the configured interval.
3. Stops sending on the parsed ACK header, then consumes the complete initial ACK without requiring checksum zero.
4. Sends a **Read ID** command with checksum `08` and requires an ID response before `Ready`.

A ping consists entirely of zeros and can appear successful even after extra sync bytes shift the device's packet boundary. The ID probe avoids treating such a ping as proof of alignment. An ACK alone, including ACK `08`, is insufficient.

An increased gap (`--sync-gap-ms 40`) lowers the chance of sending extra zeros before delayed USB input arrives. It does **not** make recovery infallible. If alignment verification fails, the session faults; it does not attempt blind recovery and upload anyway.

ID without ACK and ACK `08` before ID are supported. A separate ACK after ID remains a compatibility limitation. The latest ID-required connection revision has not been physically validated.

Ordinary commands retain strict checksum checks. A timeout, mismatch, unexpected/late response, or cancellation of an in-flight command makes ACK ownership uncertain. There are no transaction IDs: dispose the session and create a new one. Do not retry blindly on the old stream.

## Images

- 96 × 96 pixels per screen.
- Public input: top-down RGB24, 27,648 bytes.
- Wire image: 18,432 bytes, 96 rows × 192 bytes.
- Row offset = row × 192: `0000`, `00C0`, …, `4740`.
- Upload all rows, then send `04 screen`.

The implementation reproduces the historical reversal of both row and column order. For an RGB24 pixel:

```text
wire[0] = (B & F8) | (G >> 5)
wire[1] = ((G & 1C) << 3) | (R >> 3)
```

Diagnostic solid pixels: black `0000`, white `FFFF`, red `001F`, green `07E0`, blue `F800`. White is unaffected by channel swapping or orientation.

No gamma/temperature correction is applied in the diagnostic profile. Visual color order/orientation needs verification on a known-good display.

## Keep-alive

The historical helper describes automatic display power-off after roughly 12 seconds without commands and sends ping approximately once per second. It uploads images when they change rather than continuously repainting them.

The session normally sends a one-second heartbeat. Experimental repeated-show/reload modes replace heartbeat with their own traffic. OLED OFF on disposal is best-effort, with a short deadline; a shutdown warning should be inspected separately from the main test result.
