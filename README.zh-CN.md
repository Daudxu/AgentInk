[English](README.md) · [简体中文](README.zh-CN.md) · [繁體中文](README.zh-TW.md)

<p align="center">
  <img src="assets/logo-banner.svg" alt="AgentInk" width="760">
</p>

# AgentInk

AgentInk 是一款桌面 AI 编程助手用量监视器。Windows 客户端读取 Codex 和 Antigravity 的用量与状态，通过蓝牙低功耗（BLE）把画面推送到 ESP32 驱动的 4.2 英寸黑白红墨水屏。

## 下载与使用

在 GitHub Releases 打开 [v1.1.0](RELEASE.zh-CN.md)，下载 Windows 客户端，再按主控型号选一个固件包。客户端为 Windows x64 便携版，整包解压后运行 `EInkMonitorManager.exe`。固件包包含四个烧录文件、Windows 烧录脚本及对应板型的接线说明。macOS 客户端尚未发布。

## 源码导航

- [Windows 客户端](clients/windows/README.zh-CN.md)：C#、WinForms 和 WebView2。在 Windows PowerShell 中进入该目录运行 `./build.ps1`，输出在 `release/`。
- [ESP32-S3 N16R8](firmware/esp32-s3/README.zh-CN.md) 与 [ESP32-C3 MINI V1](firmware/esp32-c3/README.zh-CN.md)：按板型查看接线、源码入口和烧录说明。
- [BLE 协议](docs/ble-protocol.zh-CN.md) 与 [v1.1.0 下载说明](RELEASE.zh-CN.md)。

ESP32 固件沿用内部 `v1.5.2` 系列构建（与 `v1.0.0` 相同，无需重新烧录），串口显示旧版本标识属于预期行为。
