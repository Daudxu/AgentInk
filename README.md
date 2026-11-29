[English](README.md) · [简体中文](README.zh-CN.md) · [繁體中文](README.zh-TW.md)

<p align="center">
  <img src="assets/logo-banner.svg" alt="AgentInk" width="760">
</p>

# AgentInk

Monitor Codex and Antigravity usage on a 4.2-inch black, white and red e-paper display. The Windows client reads usage and status on your PC and sends a 400 × 300 image to an ESP32 over Bluetooth Low Energy (BLE).

## Getting started

Download the portable Windows x64 client and the firmware for your board from the [latest release (v1.1.0)](RELEASE.md). Extract both archives. Follow your board’s wiring and flashing guide, then launch `EInkMonitorManager.exe`. After the board boots, hold `BOOT` for five seconds and connect to `EInkMonitor` from the device page. The current desktop release supports Windows x64.

## Source and documentation

- [Windows client](clients/windows/README.md) — C#, WinForms and WebView2. Run `./build.ps1` from `clients/windows` in Windows PowerShell. The output is written to `release/`.
- Board guides and firmware sources are available for [ESP32-S3 N16R8](firmware/esp32-s3/README.md) and [ESP32-C3 MINI V1](firmware/esp32-c3/README.md).
- [BLE protocol](docs/ble-protocol.md) and [v1.1.0 release notes](RELEASE.md).

ESP32 firmware builds are unchanged from `v1.0.0` and carry the internal `v1.5.2` series version in serial logs.
