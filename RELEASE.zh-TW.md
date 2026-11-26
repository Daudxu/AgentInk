[English](RELEASE.md) · [简体中文](RELEASE.zh-CN.md) · [繁體中文](RELEASE.zh-TW.md)

# AgentInk v1.0.0

AgentInk v1.0.0 是首個統一公開發行版本，由 Windows x64 便攜用戶端與 ESP32 BLE 接收韌體組成，可通過低功耗藍牙將 Codex 和 Antigravity 的即時用量與狀態推送到 4.2 英寸 400 × 300 黑白紅三色 SSD1683 電子紙螢幕。

## 下載檔案與校驗

請下載 Windows 用戶端壓縮檔，並按主控型號下載對應的一個韌體包。ESP32-S3 與 ESP32-C3 共用同一個桌面用戶端。

| 檔案名稱 | 適用目標 | 大小 | SHA-256 |
|---|---|---|---|
| `AgentInk-v1.0.0-windows-x64.zip` | Windows x64 便攜用戶端（`EInkMonitorManager.exe`） | 306,131 B | `8A8896A12D09580BBA85A3E34BF93625445C80BEF884D6D6748D834F2DD6ED8F` |
| `AgentInk-v1.0.0-firmware-esp32-s3.zip` | ESP32-S3 N16R8 BLE 韌體與燒錄腳本（`Flash-BLE.cmd`） | 424,936 B | `9CD7B2EAA0493566E788AEF7723CC8C65892D24BD9466DA573DF30D2E9DB90A3` |
| `AgentInk-v1.0.0-firmware-esp32-c3.zip` | ESP32-C3 MINI V1 BLE 韌體與燒錄腳本（`Flash-BLE.cmd`） | 408,255 B | `BD1EB643A42685A769EB2DE81D1047678255F9B83690178CE7A7044A63BC32CE` |

## 版本包含內容

- **Windows x64 用戶端**：基於 C#、WinForms 與 Microsoft Edge WebView2 建置（包含 `EInkMonitorManager.exe`、WebView2 執行檔庫、`web/ui.html`、授權聲明及多語言說明）。支援本機自動讀取、手動輸入、JSON 匯入與範例資料模式，提供 400 × 300 三色即時預覽、低餘量紅色告警閾值、勿擾時段以及最小化至系統匣背景同步。
- **三色電子紙看板（`400 × 300`）**：左側顯示 Codex 模型、Context、5H Quota、Weekly 餘量與 Tasks 進度；右側顯示 Antigravity 的 Gemini Models 與 Claude & GPT（5H / Weekly）餘量，低餘量項目自動以紅色高亮度標示。
- **BLE 接收韌體**：廣播裝置名稱 `EInkMonitor`（服務 UUID `47b10000-1711-4aa0-aabb-001122334455`，特徵 UUID `47b10001-1711-4aa0-aabb-001122334455`），依序接收黑白紅雙平面各 15,000 位元組資料並刷新 `GxEPD2_420c_GDEY042Z98`（SSD1683）螢幕。韌體包內含 `bin/` 下四個燒錄映像檔（主程式、`bootloader`、`partitions`、`boot_app0`）、`Flash-BLE.cmd` / `Flash-BLE.ps1` 與板型接線說明。

## 快速上手

### 1. 螢幕接線

接線前請務必斷電。將 `3V3` 接 `3V3`、`GND` 接 `GND`，`CS2` 保持懸空不接。

| 開發板型號 | SCK | SDA / MOSI | CS | DC | RST | BUSY | BOOT | 接線說明 |
|---|---|---|---|---|---|---|---|---|
| ESP32-S3 N16R8 | 12 | 11 | 10 | 9 | 7 | 8 | 0 | [ESP32-S3 接線說明](firmware/esp32-s3/README.zh-TW.md) |
| ESP32-C3 MINI V1 | 5 | 6 | 7 | 3 | 4 | 1 | 9 | [ESP32-C3 接線說明](firmware/esp32-c3/README.zh-TW.md) |

### 2. 燒錄韌體（Windows）

1. 先在本機安裝包含 `esptool.exe` 的 Arduino ESP32 開發板套件。
2. 完整解壓縮對應型號的韌體壓縮檔，並以 USB 傳輸線連接開發板。
3. 執行 `Flash-BLE.cmd` 並輸入對應的 COM 連接埠號。燒錄作業會覆寫裝置原有韌體。

### 3. 啟動與配對

1. 執行環境：支援藍牙的 Windows x64 電腦，且已安裝 **Microsoft Edge WebView2 Runtime**。
2. 完整解壓縮 `AgentInk-v1.0.0-windows-x64.zip`（確保 DLL 與 `web/` 目錄與主程式同層），執行 `EInkMonitorManager.exe`。
3. 開發板正常開機啟動後，長按 `BOOT` 鍵 **5 秒**進入 120 秒配對廣播模式（ESP32-S3 板載 GPIO 48 藍燈會閃爍提示）。
4. 開啟用戶端**設備管理**頁搜尋 `EInkMonitor` 並連線，隨後即可推送畫面。

## 已知說明與限制

- **韌體內部版本號**：`v1.0.0` 統一打包的是內部 `v1.5.2` 系列建置，序列埠日誌輸出 `EInkMonitor BLE v1.5.2 ready` / `v1.5.2-c3` 屬於預期行為。
- **ESP32-C3 驗證狀態**：ESP32-C3 MINI V1 版本的實機端到端 BLE 配對與刷屏尚待進一步實機驗證。
- **平台支援**：本版本僅提供 Windows x64 用戶端，macOS 用戶端尚未發布。

## 從原始碼建置

- **Windows 用戶端**：在 Windows PowerShell 進入 [`clients/windows`](clients/windows/README.zh-TW.md) 目錄執行 `./build.ps1`，建置產物輸出至 `release/`。
- **韌體原始碼**：入口分別為 `firmware/esp32-s3/` 與 `firmware/esp32-c3/` 下的 `ble_receiver/ble_receiver.ino`（依賴 `Arduino-ESP32`、`GxEPD2` 和 `Adafruit GFX`）。
- **通訊協定**：參見 [BLE 幀傳輸協議](docs/ble-protocol.zh-TW.md)。
