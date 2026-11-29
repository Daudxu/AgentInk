[English](RELEASE.md) · [简体中文](RELEASE.zh-CN.md) · [繁體中文](RELEASE.zh-TW.md)

# AgentInk v1.1.0

AgentInk v1.1.0 重點修復了 Codex 配額不準確與偶發取得失敗的問題：新增透過官方 Codex CLI（`app-server`）即時查詢帳號限額的一級資料來源，並重構了跨工作階段本機日誌融合與容錯邏輯；同時將可選的 Google OAuth 設定改為執行期讀取。

## v1.1.0 更新內容

- **Codex 官方即時配額查詢（`CodexCli`）**：透過 `codex app-server --stdio` 呼叫 `account/rateLimits/read` 取得即時 `5H` 與 `Weekly` 配額。即使本機長時間未開新對話、已觸發限流或曾在其他裝置消耗額度，也能取得準確剩餘比例。
- **本機工作階段日誌解析重構（`UsageProvider`）**：
  - 將工作階段級狀態（模型、`Context`、任務進度）與帳號級配額（`rate_limits`）解耦合併：在最多 32 個近期工作階段（含 `archived_sessions/`）中依事件時間戳選取最新一筆有效 `rate_limits`，不再因剛開啟空對話或子對話而遺失額度。
  - 移除會漏掉長 JSONL 行的 512 位元組前綴截斷檢查，並在大體積日誌中支援向前回溯最多 8 MB。
  - 在後端合併與前端 `ui.html` 中保護非空讀數，避免局部欄位缺失時將有效額度閃清為 `—`。
- **Google OAuth 執行期設定**：移除了 `AntigravityCloud.cs` 中的硬編碼 OAuth 用戶端字面量，改由環境變數 `AGENTINK_GOOGLE_CLIENT_ID` / `AGENTINK_GOOGLE_CLIENT_SECRET` 或本機 `settings.json` 讀取。

## 下載檔案與校驗

請下載 Windows 用戶端壓縮檔；若為首次建置硬體，請按主控型號下載對應的一個韌體包。**ESP32 韌體與 `v1.0.0` 完全一致，已燒錄過 `v1.0.0` 的裝置無需重新燒錄。**

| 檔案名稱 | 適用目標 | 大小 | SHA-256 |
|---|---|---|---|
| `AgentInk-v1.1.0-windows-x64.zip` | Windows x64 便攜用戶端（`EInkMonitorManager.exe`） | 303,528 B | `3CB5F8599EB00361667B163057E0CEB14EAB42B79FFA95B3A0FDB1989864B808` |
| `AgentInk-v1.1.0-firmware-esp32-s3.zip` | ESP32-S3 N16R8 BLE 韌體與燒錄腳本（`Flash-BLE.cmd`） | 424,936 B | `9CD7B2EAA0493566E788AEF7723CC8C65892D24BD9466DA573DF30D2E9DB90A3` |
| `AgentInk-v1.1.0-firmware-esp32-c3.zip` | ESP32-C3 MINI V1 BLE 韌體與燒錄腳本（`Flash-BLE.cmd`） | 408,255 B | `BD1EB643A42685A769EB2DE81D1047678255F9B83690178CE7A7044A63BC32CE` |

## 版本包含內容

- **Windows x64 用戶端**：基於 C#、WinForms 與 Microsoft Edge WebView2 建置（包含 `EInkMonitorManager.exe`、WebView2 執行檔庫、`web/ui.html`、授權聲明及多語言說明）。支援 Codex 即時介面 + 本機工作階段自動採集、Antigravity 多源採集、400 × 300 三色預覽、低餘量紅色告警、勿擾時段與最小化至系統匣背景同步。
- **三色電子紙看板（`400 × 300`）**：左側顯示 Codex 模型、Context、5H Quota、Weekly 餘量與 Tasks 進度；右側顯示 Antigravity 的 Gemini Models 與 Claude & GPT（5H / Weekly）餘量，低餘量項目自動以紅色高亮度標示。
- **BLE 接收韌體**：廣播裝置名稱 `EInkMonitor`（服務 UUID `47b10000-1711-4aa0-aabb-001122334455`，特徵 UUID `47b10001-1711-4aa0-aabb-001122334455`），依序接收黑白紅雙平面各 15,000 位元組資料並刷新 `GxEPD2_420c_GDEY042Z98`（SSD1683）螢幕。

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

1. 執行環境：支援藍牙的 Windows x64 電腦，且已安裝 **Microsoft Edge WebView2 Runtime**（建議已安裝並登入 Codex CLI 以啟用即時額度查詢；未安裝時將自動退回本機工作階段日誌）。
2. 完整解壓縮 `AgentInk-v1.1.0-windows-x64.zip`（確保 DLL 與 `web/` 目錄與主程式同層），執行 `EInkMonitorManager.exe`。
3. 開發板正常開機啟動後，長按 `BOOT` 鍵 **5 秒**進入 120 秒配對廣播模式（ESP32-S3 板載 GPIO 48 藍燈會閃爍提示）。
4. 開啟用戶端**設備管理**頁搜尋 `EInkMonitor` 並連線，隨後即可推送畫面。

## 已知說明與限制

- **韌體內部版本號**：韌體繼續沿用內部 `v1.5.2` 系列建置，序列埠日誌輸出 `EInkMonitor BLE v1.5.2 ready` / `v1.5.2-c3` 屬於預期行為。
- **ESP32-C3 驗證狀態**：ESP32-C3 MINI V1 版本的實機端到端 BLE 配對與刷屏尚待進一步實機驗證。
- **平台支援**：本版本僅提供 Windows x64 用戶端，macOS 用戶端尚未發布。

## 從原始碼建置

- **Windows 用戶端**：在 Windows PowerShell 進入 [`clients/windows`](clients/windows/README.zh-TW.md) 目錄執行 `./build.ps1`，建置產物輸出至 `release/`。
- **韌體原始碼**：入口分別為 `firmware/esp32-s3/` 與 `firmware/esp32-c3/` 下的 `ble_receiver/ble_receiver.ino`（依賴 `Arduino-ESP32`、`GxEPD2` 和 `Adafruit GFX`）。
- **通訊協定**：參見 [BLE 幀傳輸協議](docs/ble-protocol.zh-TW.md)。
