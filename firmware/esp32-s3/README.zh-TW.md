[English](README.md) · [简体中文](README.zh-CN.md) · [繁體中文](README.zh-TW.md)

# AgentInk v1.0.0 · esp32-s3

適配 SSD1683 4.2 英寸 400×300 黑白紅屏。斷電接線，3V3 接 3V3，GND 接 GND，CS2 留空。

| 板型 | SCK | SDA/MOSI | CS | DC | RST | BUSY | BOOT |
|---|---|---|---|---|---|---|---|
| ESP32-S3 N16R8 | 12 | 11 | 10 | 9 | 7 | 8 | 0 |

Windows 燒錄：安裝含 esptool.exe 的 Arduino ESP32 開發板包，解壓縮本型號韌體包，用 USB 資料線連接開發板，執行 Flash-BLE.cmd 并輸入對應 COM 口。寫入會覆蓋現有韌體。重啟后長按 BOOT 五秒，在用戶端搜尋 EInkMonitor。

原始碼入口為 ble_receiver/ble_receiver.ino，依賴 Arduino-ESP32、GxEPD2 和 Adafruit GFX。

