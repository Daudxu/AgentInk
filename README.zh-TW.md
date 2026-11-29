[English](README.md) · [简体中文](README.zh-CN.md) · [繁體中文](README.zh-TW.md)

<p align="center">
  <img src="assets/logo-banner.svg" alt="AgentInk" width="760">
</p>

# AgentInk

AgentInk 是一款桌面 AI 編程助手用量監視器。Windows 用戶端讀取 Codex 和 Antigravity 的用量與狀態，通過藍牙低功耗（BLE）把畫面推送到 ESP32 驅動的 4.2 英寸黑白紅電子紙螢幕。

## 下載與使用

在 GitHub Releases 打開 [v1.1.0](RELEASE.zh-TW.md)，下載 Windows 用戶端，再按主控型號選一個韌體包。用戶端為 Windows x64 便攜版，整包解壓縮後執行 `EInkMonitorManager.exe`。韌體包包含四個燒錄檔案、Windows 燒錄腳本及對應板型的接線說明。macOS 用戶端尚未發布。

## 原始碼導航

- [Windows 用戶端](clients/windows/README.zh-TW.md)：C#、WinForms 和 WebView2。在 Windows PowerShell 中進入該目錄執行 `./build.ps1`，輸出在 `release/`。
- [ESP32-S3 N16R8](firmware/esp32-s3/README.zh-TW.md) 與 [ESP32-C3 MINI V1](firmware/esp32-c3/README.zh-TW.md)：按板型查看接線、原始碼入口和燒錄說明。
- [BLE 協議](docs/ble-protocol.zh-TW.md) 與 [v1.1.0 下載說明](RELEASE.zh-TW.md)。

ESP32 韌體沿用內部 `v1.5.2` 系列建置（與 `v1.0.0` 相同，無需重新燒錄），序列埠顯示舊版本標識屬於預期行為。
