[English](RELEASE.md) · [简体中文](RELEASE.zh-CN.md) · [繁體中文](RELEASE.zh-TW.md)

# AgentInk v1.0.0

AgentInk v1.0.0 是首个统一公开发行版本，由 Windows x64 便携客户端与 ESP32 BLE 接收固件组成，可通过低功耗蓝牙将 Codex 和 Antigravity 的实时用量与状态推送到 4.2 英寸 400 × 300 黑白红三色 SSD1683 墨水屏。

## 下载文件与校验

请下载 Windows 客户端压缩包，并按主控型号下载对应的一个固件包。ESP32-S3 与 ESP32-C3 共用同一个桌面客户端。

| 文件名 | 适用目标 | 大小 | SHA-256 |
|---|---|---|---|
| `AgentInk-v1.0.0-windows-x64.zip` | Windows x64 便携客户端（`EInkMonitorManager.exe`） | 306,131 B | `8A8896A12D09580BBA85A3E34BF93625445C80BEF884D6D6748D834F2DD6ED8F` |
| `AgentInk-v1.0.0-firmware-esp32-s3.zip` | ESP32-S3 N16R8 BLE 固件与烧录脚本（`Flash-BLE.cmd`） | 424,936 B | `9CD7B2EAA0493566E788AEF7723CC8C65892D24BD9466DA573DF30D2E9DB90A3` |
| `AgentInk-v1.0.0-firmware-esp32-c3.zip` | ESP32-C3 MINI V1 BLE 固件与烧录脚本（`Flash-BLE.cmd`） | 408,255 B | `BD1EB643A42685A769EB2DE81D1047678255F9B83690178CE7A7044A63BC32CE` |

## 版本包含内容

- **Windows x64 客户端**：基于 C#、WinForms 与 Microsoft Edge WebView2 构建（包含 `EInkMonitorManager.exe`、WebView2 运行库、`web/ui.html`、许可声明及多语言说明）。支持本地自动读取、手动输入、JSON 导入与示例数据模式，提供 400 × 300 三色实时预览、低余量红色告警阈值、免打扰时段以及最小化到系统托盘后台同步。
- **三色墨水屏看板（`400 × 300`）**：左侧展示 Codex 模型、Context、5H Quota、Weekly 余量与 Tasks 进度；右侧展示 Antigravity 的 Gemini Models 与 Claude & GPT（5H / Weekly）余量，低余量条目自动以红色高亮显示。
- **BLE 接收固件**：广播设备名 `EInkMonitor`（服务 UUID `47b10000-1711-4aa0-aabb-001122334455`，特征 UUID `47b10001-1711-4aa0-aabb-001122334455`），依次接收黑白两个 15,000 字节位图平面并刷新 `GxEPD2_420c_GDEY042Z98`（SSD1683）屏幕。固件包内置 `bin/` 下四个烧录镜像（主程序、`bootloader`、`partitions`、`boot_app0`）、`Flash-BLE.cmd` / `Flash-BLE.ps1` 与板型接线文档。

## 快速上手

### 1. 屏幕接线

接线前请务必断电。将 `3V3` 接 `3V3`、`GND` 接 `GND`，`CS2` 保持悬空不接。

| 开发板型号 | SCK | SDA / MOSI | CS | DC | RST | BUSY | BOOT | 接线说明 |
|---|---|---|---|---|---|---|---|---|
| ESP32-S3 N16R8 | 12 | 11 | 10 | 9 | 7 | 8 | 0 | [ESP32-S3 接线文档](firmware/esp32-s3/README.zh-CN.md) |
| ESP32-C3 MINI V1 | 5 | 6 | 7 | 3 | 4 | 1 | 9 | [ESP32-C3 接线文档](firmware/esp32-c3/README.zh-CN.md) |

### 2. 烧录固件（Windows）

1. 先在本地安装包含 `esptool.exe` 的 Arduino ESP32 开发板包。
2. 完整解压对应型号的固件压缩包，并用 USB 数据线连接开发板。
3. 运行 `Flash-BLE.cmd` 并输入对应的 COM 端口号。烧录操作会覆盖设备原有固件。

### 3. 启动与配对

1. 运行环境：支持蓝牙的 Windows x64 电脑，且已安装 **Microsoft Edge WebView2 Runtime**。
2. 完整解压 `AgentInk-v1.0.0-windows-x64.zip`（确保 DLL 与 `web/` 目录与主程序同级），运行 `EInkMonitorManager.exe`。
3. 开发板正常上电启动后，长按 `BOOT` 键 **5 秒**进入 120 秒配对广播模式（ESP32-S3 板载 GPIO 48 蓝灯会闪烁提示）。
4. 打开客户端**设备管理**页搜索 `EInkMonitor` 并连接，随后即可推送画面。

## 已知说明与限制

- **固件内部版本号**：`v1.0.0` 统一打包的是内部 `v1.5.2` 系列构建，串口日志输出 `EInkMonitor BLE v1.5.2 ready` / `v1.5.2-c3` 属于预期行为。
- **ESP32-C3 验证状态**：ESP32-C3 MINI V1 版本的实物端到端 BLE 配对与刷屏尚待进一步实机验证。
- **平台支持**：本版本仅提供 Windows x64 客户端，macOS 客户端尚未发布。

## 从源码构建

- **Windows 客户端**：在 Windows PowerShell 进入 [`clients/windows`](clients/windows/README.zh-CN.md) 目录运行 `./build.ps1`，构建产物输出至 `release/`。
- **固件源码**：入口分别为 `firmware/esp32-s3/` 与 `firmware/esp32-c3/` 下的 `ble_receiver/ble_receiver.ino`（依赖 `Arduino-ESP32`、`GxEPD2` 和 `Adafruit GFX`）。
- **通信协议**：参见 [BLE 帧传输协议](docs/ble-protocol.zh-CN.md)。
