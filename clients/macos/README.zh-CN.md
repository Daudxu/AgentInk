# AgentInk macOS 客户端（支持 Apple Silicon M1/M2/M3/M4 与 Intel）

通过本机 Python + `bleak`（CoreBluetooth）桥接 `clients/windows/ui.html`，可在 macOS 上直接扫描、连接 `EInkMonitor` 墨水屏并推送 400×300 黑白红画面，同时读取本机 Codex CLI / 会话额度。

## 运行步骤

1. 确保 macOS 系统蓝牙已开启，且首次运行时允许终端 / Python 访问 **蓝牙权限**（系统设置 → 隐私与安全性 → 蓝牙）。
2. 在终端运行：
   ```bash
   cd clients/macos
   chmod +x start.sh
   ./start.sh
   ```
3. 启动后会自动在默认浏览器打开控制界面：
   - 进入「设备」页点击 **开始扫描**，找到 `EInkMonitor` 后点击 **配对并连接**；
   - 点击 **推送到墨水屏** 即可刷新画面。
