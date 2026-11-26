[English](README.md) · [简体中文](README.zh-CN.md) · [繁體中文](README.zh-TW.md)

# AgentInk v1.0.0 · esp32-s3

Wiring for the SSD1683 4.2-inch 400 × 300 black, white and red display. Disconnect power before wiring. Connect 3V3 to 3V3 and GND to GND. Leave CS2 open.

| Board | SCK | SDA/MOSI | CS | DC | RST | BUSY | BOOT |
|---|---|---|---|---|---|---|---|
| ESP32-S3 N16R8 | 12 | 11 | 10 | 9 | 7 | 8 | 0 |

On Windows, install the Arduino ESP32 board package containing esptool.exe. Extract the firmware archive, connect the board with a USB data cable, run Flash-BLE.cmd and select its COM port. Flashing overwrites the existing firmware. After the board boots, hold BOOT for five seconds and search for EInkMonitor in the desktop client.

The firmware sketch is ble_receiver/ble_receiver.ino in the source repository. It requires Arduino-ESP32, GxEPD2 and Adafruit GFX.

