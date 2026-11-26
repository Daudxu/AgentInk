[English](README.md) · [简体中文](README.zh-CN.md) · [繁體中文](README.zh-TW.md)

# AgentInk v1.0.0 · esp32-s3

适配 SSD1683 4.2 英寸 400×300 黑白红屏。断电接线，3V3 接 3V3，GND 接 GND，CS2 留空。

| 板型 | SCK | SDA/MOSI | CS | DC | RST | BUSY | BOOT |
|---|---|---|---|---|---|---|---|
| ESP32-S3 N16R8 | 12 | 11 | 10 | 9 | 7 | 8 | 0 |

Windows 烧录：安装含 esptool.exe 的 Arduino ESP32 开发板包，解压本型号固件包，用 USB 数据线连接开发板，运行 Flash-BLE.cmd 并输入对应 COM 口。写入会覆盖现有固件。重启后长按 BOOT 五秒，在客户端搜索 EInkMonitor。

源码入口为 ble_receiver/ble_receiver.ino，依赖 Arduino-ESP32、GxEPD2 和 Adafruit GFX。

