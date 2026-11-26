[English](ble-protocol.md) · [简体中文](ble-protocol.zh-CN.md) · [繁體中文](ble-protocol.zh-TW.md)

# BLE frame transfer

The device advertises as EInkMonitor. The service UUID is 47b10000-1711-4aa0-aabb-001122334455. The read/write characteristic UUID is 47b10001-1711-4aa0-aabb-001122334455.

Write a single byte 0x01 to begin a frame. Prefix each payload chunk with 0x02. Send the black plane first and the red plane second, each 15000 bytes for a 400 × 300 display. After all 30000 payload bytes, write a single byte 0x03 to submit. Read the same characteristic for status: 0 at frame start, 3 while refreshing, 2 for an invalid frame, and 1 after refresh completes.

