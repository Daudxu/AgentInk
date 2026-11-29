[English](RELEASE.md) · [简体中文](RELEASE.zh-CN.md) · [繁體中文](RELEASE.zh-TW.md)

# AgentInk v1.1.0

AgentInk v1.1.0 fixes Codex quota inaccuracies and intermittent read failures by querying live account rate limits directly from the official Codex CLI (`app-server`), backed by a refactored cross-session local log reader. It also moves optional Google OAuth client configuration to runtime environment variables or local settings.

## What's New in v1.1.0

- **Live Codex Rate Limits (`CodexCli`)**: Queries `account/rateLimits/read` via `codex app-server --stdio` for authoritative real-time `5H` and `Weekly` quotas—accurate even when idle, rate-limited, or after using Codex on another device.
- **Refactored Codex Session Fallback (`UsageProvider`)**:
  - Separates per-session state (`model`, `context`, `tasks`) from account-wide `rate_limits` across up to 32 recent sessions (including `archived_sessions/`), picking the newest `rate_limits` snapshot by event timestamp rather than file mtime alone.
  - Removes the 512-byte line-prefix filter that previously skipped long JSONL events and expands tail scanning up to 8 MB on large sessions.
  - Merges partial snapshots safely in both backend and UI (`ui.html`) so missing optional fields no longer clear valid readings to `—`.
- **Runtime Google OAuth Config**: Removed hardcoded Google OAuth client literals from `AntigravityCloud.cs`; configure optional Google sign-in via `AGENTINK_GOOGLE_CLIENT_ID` / `AGENTINK_GOOGLE_CLIENT_SECRET` or `settings.json`.

## Release Assets

Download the Windows client archive and, for new board setups, one firmware archive matching your ESP32 board. ESP32 firmware binaries are unchanged from `v1.0.0`—boards already flashed with `v1.0.0` do not need to re-flash.

| Asset | Target | Size | SHA-256 |
|---|---|---|---|
| `AgentInk-v1.1.0-windows-x64.zip` | Windows x64 portable desktop client (`EInkMonitorManager.exe`) | 303,528 B | `3CB5F8599EB00361667B163057E0CEB14EAB42B79FFA95B3A0FDB1989864B808` |
| `AgentInk-v1.1.0-firmware-esp32-s3.zip` | ESP32-S3 N16R8 BLE receiver firmware + `Flash-BLE.cmd` | 424,936 B | `9CD7B2EAA0493566E788AEF7723CC8C65892D24BD9466DA573DF30D2E9DB90A3` |
| `AgentInk-v1.1.0-firmware-esp32-c3.zip` | ESP32-C3 MINI V1 BLE receiver firmware + `Flash-BLE.cmd` | 408,255 B | `BD1EB643A42685A769EB2DE81D1047678255F9B83690178CE7A7044A63BC32CE` |

## What's Included

- **Windows x64 Desktop Manager**: WinForms + Microsoft Edge WebView2 UI (`EInkMonitorManager.exe`, WebView2 assemblies, `web/ui.html`, license notices, and multilingual guides). Reads live Codex quotas via Codex CLI + local sessions, Antigravity quotas via `agy` CLI / local service / JSON fallback, and pushes 400 × 300 tri-color frames over BLE with minimize-to-tray background sync.
- **Tri-Color E-Paper Dashboard (`400 × 300`)**: Left panel shows Codex model, Context, 5H Quota, Weekly quota, and Tasks; right panel shows Antigravity Gemini Models (5H / Weekly) and Claude & GPT (5H / Weekly), with low remaining percentages highlighted in crimson red.
- **BLE Frame Receiver Firmware**: Advertises as `EInkMonitor` (service `47b10000-1711-4aa0-aabb-001122334455`, characteristic `47b10001-1711-4aa0-aabb-001122334455`), receives dual 15,000-byte black/red bitplanes, and refreshes the `GxEPD2_420c_GDEY042Z98` (SSD1683) panel.

## Quick Start

### 1. Wire the E-Paper Display

Disconnect all power before wiring. Connect `3V3` to `3V3`, `GND` to `GND`, and leave `CS2` open.

| Board | SCK | SDA / MOSI | CS | DC | RST | BUSY | BOOT | Guide |
|---|---|---|---|---|---|---|---|---|
| ESP32-S3 N16R8 | 12 | 11 | 10 | 9 | 7 | 8 | 0 | [ESP32-S3 wiring](firmware/esp32-s3/README.md) |
| ESP32-C3 MINI V1 | 5 | 6 | 7 | 3 | 4 | 1 | 9 | [ESP32-C3 wiring](firmware/esp32-c3/README.md) |

### 2. Flash the Firmware (Windows)

1. Install the Arduino ESP32 board package (provides `esptool.exe`).
2. Extract the firmware archive for your board and connect it over a USB data cable.
3. Run `Flash-BLE.cmd` and select the board's COM port. Flashing overwrites existing firmware on the device.

### 3. Launch & Pair

1. Prerequisites: Windows x64 PC with Bluetooth and the **Microsoft Edge WebView2 Runtime** (with Codex CLI installed and signed in for live Codex quota reads, or active local sessions as fallback).
2. Extract the **complete** `AgentInk-v1.1.0-windows-x64.zip` archive (keep DLLs and `web/` alongside the executable) and launch `EInkMonitorManager.exe`.
3. Power on the ESP32 and hold the `BOOT` button for **5 seconds** to enter 120-second pairing mode (the onboard RGB LED on GPIO 48 blinks blue on ESP32-S3).
4. Open the **Device** page in the client, search for `EInkMonitor`, connect, and push the screen.

## Notes & Known Limitations

- **Internal firmware version string**: Firmware packages retain the internal `v1.5.2` series build (`EInkMonitor BLE v1.5.2 ready` / `v1.5.2-c3` in serial output). This is expected.
- **ESP32-C3 verification**: End-to-end BLE pairing and e-paper refresh on physical ESP32-C3 MINI V1 hardware still require verification.
- **Platform support**: Only Windows x64 is released in `v1.1.0`; a macOS client is not yet available.

## Build from Source

- **Windows client**: Run `./build.ps1` from [`clients/windows`](clients/windows/README.md) in Windows PowerShell (`release/`).
- **Firmware**: Sketch entry points are `ble_receiver/ble_receiver.ino` under `firmware/esp32-s3/` and `firmware/esp32-c3/` (requires `Arduino-ESP32`, `GxEPD2`, and `Adafruit GFX`).
- **Protocol**: See [BLE frame transfer](docs/ble-protocol.md).
