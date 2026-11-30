#!/usr/bin/env python3
"""AgentInk macOS client: bridges ui.html to CoreBluetooth (via bleak) and local Codex/Antigravity usage."""

import asyncio
import base64
import json
import os
import queue
import shutil
import subprocess
import sys
import threading
import time
import urllib.parse
import webbrowser
from datetime import datetime, timezone
from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any, Dict, List, Optional

try:
    from bleak import BleakClient, BleakScanner
except ImportError:
    BleakClient = None
    BleakScanner = None

SERVICE_UUID = "47b10000-1711-4aa0-aabb-001122334455"
CHAR_UUID = "47b10001-1711-4aa0-aabb-001122334455"

APP_SUPPORT = Path.home() / "Library" / "Application Support" / "EInkMonitorManager"
SAVED_BLE_FILE = APP_SUPPORT / "ble-device.txt"
SAVED_AG_FILE = APP_SUPPORT / "antigravity-file.txt"

ROOT_DIR = Path(__file__).resolve().parent


def _find_ui_html() -> Path:
    meipass = getattr(sys, "_MEIPASS", None)
    if meipass:
        bundled = Path(meipass) / "ui.html"
        if bundled.is_file():
            return bundled
    return ROOT_DIR.parent / "windows" / "ui.html"


UI_HTML_PATH = _find_ui_html()

WEBVIEW_SHIM = """
<script>
(() => {
  if (window.chrome && window.chrome.webview) return;
  const listeners = new Set();
  const es = new EventSource('/api/events');
  es.onmessage = ev => {
    try {
      const data = JSON.parse(ev.data);
      for (const fn of listeners) fn({ data });
    } catch (_) {}
  };
  window.chrome = window.chrome || {};
  window.chrome.webview = {
    postMessage(msg) {
      fetch('/api/message', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ message: String(msg ?? '') })
      }).catch(() => {});
    },
    addEventListener(type, fn) {
      if (type === 'message' && typeof fn === 'function') listeners.add(fn);
    },
    removeEventListener(type, fn) {
      if (type === 'message') listeners.delete(fn);
    }
  };
})();
</script>
"""


class EventBus:
    def __init__(self) -> None:
        self._lock = threading.Lock()
        self._clients: List[queue.Queue] = []

    def subscribe(self) -> queue.Queue:
        q: queue.Queue = queue.Queue()
        with self._lock:
            self._clients.append(q)
        return q

    def unsubscribe(self, q: queue.Queue) -> None:
        with self._lock:
            if q in self._clients:
                self._clients.remove(q)

    def publish(self, payload: Dict[str, Any]) -> None:
        data = json.dumps(payload, ensure_ascii=False)
        with self._lock:
            clients = list(self._clients)
        for q in clients:
            q.put(data)


class BleManager:
    def __init__(self, bus: EventBus) -> None:
        self.bus = bus
        self.loop = asyncio.new_event_loop()
        self._thread = threading.Thread(target=self._run_loop, daemon=True)
        self._thread.start()
        self._gate = asyncio.run_coroutine_threadsafe(self._make_lock(), self.loop).result()
        self._client: Optional[Any] = None
        self._device_id: Optional[str] = None

    def _run_loop(self) -> None:
        asyncio.set_event_loop(self.loop)
        self.loop.run_forever()

    @staticmethod
    async def _make_lock() -> asyncio.Lock:
        return asyncio.Lock()

    def run(self, coro) -> Any:
        return asyncio.run_coroutine_threadsafe(coro, self.loop).result()

    @property
    def connected(self) -> bool:
        return bool(self._client is not None and getattr(self._client, "is_connected", False))

    def _require_bleak(self) -> None:
        if BleakScanner is None or BleakClient is None:
            raise RuntimeError("未安装 bleak，请先运行 pip install -r requirements.txt")

    async def _close(self) -> None:
        client = self._client
        self._client = None
        if client is not None:
            try:
                if client.is_connected:
                    await client.disconnect()
            except Exception:
                pass

    async def _open(self, device_id: str) -> None:
        self._require_bleak()
        await self._close()
        client = BleakClient(device_id, timeout=12.0)
        await client.connect()
        if not client.is_connected:
            raise IOError("无法连接墨水屏，请确认设备已开机。")
        self._client = client
        self._device_id = device_id
        await self._read_status()

    async def _read_status(self) -> int:
        if not self.connected:
            raise IOError("蓝牙未连接。")
        raw = await self._client.read_gatt_char(CHAR_UUID)
        if not raw or len(raw) != 1:
            raise IOError("读取屏幕状态失败。")
        return int(raw[0])

    async def _write(self, packet: bytes) -> None:
        if not self.connected:
            raise IOError("蓝牙未连接。")
        await self._client.write_gatt_char(CHAR_UUID, packet, response=True)

    async def scan(self) -> Dict[str, Any]:
        self._require_bleak()
        names: Dict[str, str] = {}
        found_event = asyncio.Event()

        def callback(device, adv) -> None:
            name = (adv.local_name or device.name or "").strip()
            uuids = [u.lower() for u in (adv.service_uuids or [])]
            if SERVICE_UUID.lower() in uuids:
                name = "EInkMonitor"
            if name:
                names[device.address] = name
                if name.lower().startswith("einkmonitor"):
                    found_event.set()

        scanner = BleakScanner(detection_callback=callback)
        await scanner.start()
        try:
            try:
                await asyncio.wait_for(found_event.wait(), timeout=6.0)
                await asyncio.sleep(0.3)
            except asyncio.TimeoutError:
                pass
        finally:
            await scanner.stop()

        candidates = [
            {"id": addr, "name": name}
            for addr, name in names.items()
            if name.lower().startswith("einkmonitor")
        ]
        bluetooth = sorted(set(names.values()))
        return {
            "type": "devices",
            "ports": [],
            "bluetooth": bluetooth,
            "candidates": candidates,
            "error": None,
        }

    async def pair(self, device_id: str) -> bool:
        async with self._gate:
            try:
                await self._open(device_id)
                APP_SUPPORT.mkdir(parents=True, exist_ok=True)
                SAVED_BLE_FILE.write_text(device_id, encoding="utf-8")
                return self.connected
            except Exception:
                await self._close()
                raise

    async def restore(self) -> bool:
        if not SAVED_BLE_FILE.exists():
            return False
        async with self._gate:
            try:
                if not self.connected:
                    saved_id = SAVED_BLE_FILE.read_text(encoding="utf-8").strip()
                    if saved_id:
                        await self._open(saved_id)
                return self.connected
            except Exception:
                await self._close()
                return False

    async def reset(self) -> None:
        async with self._gate:
            await self._close()
            if SAVED_BLE_FILE.exists():
                SAVED_BLE_FILE.unlink()

    async def send_frame(self, encoded: str) -> None:
        frame = base64.b64decode(encoded)
        if len(frame) != 30000:
            raise IOError("帧长度错误。")
        async with self._gate:
            if not self.connected:
                if not SAVED_BLE_FILE.exists():
                    raise IOError("请先连接墨水屏。")
                await self._open(SAVED_BLE_FILE.read_text(encoding="utf-8").strip())
            if await self._read_status() == 3:
                raise IOError("墨水屏正在刷新，请稍后重试。")
            await self._write(bytes([1]))
            if await self._read_status() != 0:
                raise IOError("设备未接受新画面。")
            mtu = getattr(self._client, "mtu_size", 185) or 185
            chunk = min(240, max(19, int(mtu) - 4))
            last_pct = -1
            for offset in range(0, len(frame), chunk):
                part = frame[offset : offset + chunk]
                await self._write(bytes([2]) + part)
                pct = min(95, round(90.0 * (offset + len(part)) / len(frame)))
                if pct - last_pct >= 10:
                    last_pct = pct
                    self.bus.publish({"type": "bleProgress", "percent": pct})
            self.bus.publish({"type": "bleProgress", "percent": 95})
            await self._write(bytes([3]))
            for _ in range(360):
                await asyncio.sleep(0.5)
                st = await self._read_status()
                if st == 1:
                    return
                if st == 2:
                    raise IOError("设备接收帧失败。")
                if st != 3:
                    raise IOError(f"未知设备状态：{st}")
            raise IOError("等待墨水屏刷新超时。")


def _find_bin(name: str) -> Optional[str]:
    found = shutil.which(name)
    if found:
        return found
    for prefix in ("/opt/homebrew/bin", "/usr/local/bin", str(Path.home() / ".local" / "bin")):
        candidate = Path(prefix) / name
        if candidate.is_file() and os.access(candidate, os.X_OK):
            return str(candidate)
    return None


def _clamp_pct(value: Any) -> Optional[int]:
    if value is None or isinstance(value, bool):
        return None
    try:
        num = float(value)
    except (TypeError, ValueError):
        return None
    return max(0, min(100, round(num)))


def _read_codex_cli_limits() -> Optional[Dict[str, Any]]:
    exe = _find_bin("codex")
    if not exe:
        return None
    try:
        proc = subprocess.Popen(
            [exe, "app-server", "--stdio"],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL,
            text=True,
        )
    except OSError:
        return None
    try:
        assert proc.stdin is not None and proc.stdout is not None
        proc.stdin.write(
            '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"clientInfo":{"name":"AgentInk","version":"1.5.3"}}}\n'
        )
        proc.stdin.write('{"jsonrpc":"2.0","method":"initialized","params":{}}\n')
        proc.stdin.write('{"jsonrpc":"2.0","id":2,"method":"account/rateLimits/read","params":null}\n')
        proc.stdin.flush()

        deadline = time.monotonic() + 10.0
        while time.monotonic() < deadline:
            line = proc.stdout.readline()
            if not line:
                break
            try:
                obj = json.loads(line)
            except json.JSONDecodeError:
                continue
            if obj.get("id") != 2:
                continue
            result = obj.get("result") or {}
            by_id = result.get("rateLimitsByLimitId") or {}
            limits = by_id.get("codex") or result.get("rateLimits")
            if not isinstance(limits, dict):
                return None
            out: Dict[str, Any] = {}
            now_epoch = time.time()
            for key in ("primary", "secondary"):
                win = limits.get(key)
                if not isinstance(win, dict):
                    continue
                resets_at = win.get("resetsAt")
                if isinstance(resets_at, (int, float)) and resets_at <= now_epoch:
                    continue
                mins = win.get("windowDurationMins")
                used = _clamp_pct(win.get("usedPercent"))
                if used is None:
                    continue
                rem = max(0, min(100, 100 - used))
                if mins == 300 or (mins is None and key == "primary"):
                    out["five_hour_rem"] = rem
                    out["five_hour_used"] = used
                elif mins == 10080 or (mins is None and key == "secondary"):
                    out["weekly_rem"] = rem
                    out["weekly_used"] = used
            return out
        return None
    except Exception:
        return None
    finally:
        try:
            proc.terminate()
            proc.wait(timeout=1.0)
        except Exception:
            try:
                proc.kill()
            except Exception:
                pass


def _read_codex_session() -> Dict[str, Any]:
    codex_home = Path(os.environ.get("CODEX_HOME") or (Path.home() / ".codex"))
    sessions_root = codex_home / "sessions"
    data: Dict[str, Any] = {
        "model": None,
        "five_hour_rem": None,
        "weekly_rem": None,
        "context_rem": None,
        "tasks_total": None,
        "tasks_done": None,
        "task_running": False,
        "last_duration_ms": None,
    }
    if not sessions_root.is_dir():
        return data

    files = sorted(sessions_root.rglob("rollout-*.jsonl"), key=lambda p: p.stat().st_mtime, reverse=True)[:16]
    for path in files:
        try:
            size = path.stat().st_size
            with path.open("rb") as f:
                if size > 4 * 1024 * 1024:
                    f.seek(size - 4 * 1024 * 1024)
                    f.readline()
                lines = f.read().decode("utf-8", errors="ignore").splitlines()
            tasks_total = 0
            tasks_done = 0
            task_running = False
            found = False
            for line in lines:
                if '"type"' not in line:
                    continue
                try:
                    evt = json.loads(line)
                except json.JSONDecodeError:
                    continue
                etype = evt.get("type")
                payload = evt.get("payload") or {}
                if etype == "turn_context":
                    model = payload.get("model")
                    effort = payload.get("effort")
                    if isinstance(model, str) and model:
                        data["model"] = f"{model} · {effort}" if isinstance(effort, str) and effort else model
                        found = True
                elif etype == "event_msg":
                    ptype = payload.get("type")
                    if ptype == "task_started":
                        tasks_total += 1
                        task_running = True
                    elif ptype == "task_complete":
                        tasks_done += 1
                        task_running = False
                        dur = payload.get("duration_ms")
                        if isinstance(dur, (int, float)):
                            data["last_duration_ms"] = int(dur)
                    elif ptype == "token_count":
                        info = payload.get("info") or {}
                        total_tokens = ((info.get("last_token_usage") or {}).get("total_tokens"))
                        ctx_win = info.get("model_context_window")
                        if isinstance(total_tokens, (int, float)) and isinstance(ctx_win, (int, float)) and ctx_win > 0:
                            used_pct = max(0, min(100, round(100.0 * total_tokens / ctx_win)))
                            data["context_rem"] = 100 - used_pct
                            found = True
                        rates = payload.get("rate_limits") or {}
                        for wkey, rfield in (("primary", "five_hour_rem"), ("secondary", "weekly_rem")):
                            win = rates.get(wkey)
                            if isinstance(win, dict):
                                used = _clamp_pct(win.get("used_percent"))
                                if used is not None:
                                    data[rfield] = 100 - used
                                    found = True
            if found:
                if tasks_total > 0:
                    data["tasks_total"] = tasks_total
                    data["tasks_done"] = tasks_done
                    data["task_running"] = task_running
                return data
        except OSError:
            continue
    return data


def read_codex_usage() -> Dict[str, Any]:
    codex = _read_codex_session()
    cli_limits = _read_codex_cli_limits()
    notice = None
    if cli_limits:
        codex.update(cli_limits)
        notice = "CLI 账户额度 · " + datetime.now().strftime("%H:%M")
    elif codex.get("model") is None and codex.get("five_hour_rem") is None:
        return {"type": "usage", "source": "codex", "error": "未检测到本机 Codex CLI 或会话日志。"}
    return {
        "type": "usage",
        "source": "codex",
        "updated_at": datetime.now(timezone.utc).isoformat(),
        "notice": notice,
        "codex": codex,
    }


def read_antigravity_usage() -> Dict[str, Any]:
    ag_bin = _find_bin("agusage")
    if ag_bin:
        try:
            out = subprocess.check_output([ag_bin, "--json"], timeout=8, text=True)
            parsed = json.loads(out)
            if isinstance(parsed, dict) and "antigravity" in parsed:
                return {"type": "usage", "source": "antigravity", **parsed}
        except Exception:
            pass
    if SAVED_AG_FILE.is_file():
        target = Path(SAVED_AG_FILE.read_text(encoding="utf-8").strip())
        if target.is_file():
            try:
                parsed = json.loads(target.read_text(encoding="utf-8"))
                return {"type": "usage", "source": "antigravity", "antigravity": parsed.get("antigravity", parsed)}
            except Exception:
                pass
    return {
        "type": "usage",
        "source": "antigravity",
        "error": "macOS 暂未检测到 agusage 或本地 JSON，可在界面切换示例/手动输入或导入 JSON。",
    }


def make_handler(bus: EventBus, ble: BleManager):
    class Handler(BaseHTTPRequestHandler):
        def log_message(self, format: str, *args: Any) -> None:
            return

        def _send_json(self, code: int, obj: Dict[str, Any]) -> None:
            raw = json.dumps(obj, ensure_ascii=False).encode("utf-8")
            self.send_response(code)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(raw)))
            self.end_headers()
            self.wfile.write(raw)

        def do_GET(self) -> None:
            parsed = urllib.parse.urlparse(self.path)
            if parsed.path in ("/", "/ui.html"):
                html = UI_HTML_PATH.read_text(encoding="utf-8")
                html = html.replace("</head>", WEBVIEW_SHIM + "</head>", 1)
                raw = html.encode("utf-8")
                self.send_response(HTTPStatus.OK)
                self.send_header("Content-Type", "text/html; charset=utf-8")
                self.send_header("Content-Length", str(len(raw)))
                self.end_headers()
                self.wfile.write(raw)
                return
            if parsed.path == "/api/events":
                self.send_response(HTTPStatus.OK)
                self.send_header("Content-Type", "text/event-stream; charset=utf-8")
                self.send_header("Cache-Control", "no-cache")
                self.send_header("Connection", "keep-alive")
                self.end_headers()
                q = bus.subscribe()
                try:
                    while True:
                        try:
                            msg = q.get(timeout=15)
                            self.wfile.write(f"data: {msg}\n\n".encode("utf-8"))
                        except queue.Empty:
                            self.wfile.write(b": keepalive\n\n")
                        self.wfile.flush()
                except OSError:
                    pass
                finally:
                    bus.unsubscribe(q)
                return
            self.send_error(HTTPStatus.NOT_FOUND)

        def do_POST(self) -> None:
            if self.path != "/api/message":
                self.send_error(HTTPStatus.NOT_FOUND)
                return
            length = int(self.headers.get("Content-Length", "0"))
            body = self.rfile.read(length)
            try:
                msg = str(json.loads(body.decode("utf-8")).get("message", ""))
            except Exception:
                self._send_json(HTTPStatus.BAD_REQUEST, {"ok": False})
                return
            threading.Thread(target=self._dispatch, args=(msg,), daemon=True).start()
            self._send_json(HTTPStatus.OK, {"ok": True})

        @staticmethod
        def _dispatch(message: str) -> None:
            try:
                if message == "scan":
                    resp = ble.run(ble.scan())
                elif message == "restoreBle":
                    active = ble.run(ble.restore())
                    resp = {
                        "type": "ble",
                        "ok": active,
                        "connected": active,
                        "silent": True,
                        "message": "已连接已配对的墨水屏。" if active else "等待蓝牙墨水屏。",
                    }
                elif message == "resetBle":
                    ble.run(ble.reset())
                    resp = {
                        "type": "ble",
                        "ok": True,
                        "connected": False,
                        "message": "已断开并清除本地蓝牙缓存，请重新扫描。",
                    }
                elif message.startswith("pair "):
                    ble.run(ble.pair(message[5:]))
                    resp = {
                        "type": "ble",
                        "ok": True,
                        "connected": ble.connected,
                        "message": "设备已配对并连接",
                    }
                elif message.startswith("bleFrame "):
                    ble.run(ble.send_frame(message[9:]))
                    resp = {
                        "type": "screen",
                        "ok": True,
                        "connected": ble.connected,
                        "message": "设备已确认画面",
                    }
                elif message == "readCodex":
                    resp = read_codex_usage()
                elif message == "readAntigravity":
                    resp = read_antigravity_usage()
                elif message == "getAntigravityCloud":
                    resp = {
                        "type": "antigravityAuth",
                        "ok": True,
                        "signedIn": False,
                        "loginPending": False,
                        "proxy": "system",
                        "message": "macOS 版暂不支持 Google 云端授权，请使用本地 JSON 或手动模式。",
                    }
                elif message == "getStartup":
                    resp = {"type": "startup", "enabled": False}
                else:
                    return
            except Exception as ex:
                if message == "scan":
                    resp = {"type": "devices", "ports": [], "bluetooth": [], "candidates": [], "error": str(ex)}
                elif message.startswith("pair ") or message.startswith("bleFrame "):
                    resp = {
                        "type": "ble" if message.startswith("pair ") else "screen",
                        "ok": False,
                        "connected": ble.connected,
                        "message": str(ex),
                    }
                else:
                    resp = {"type": "usage", "source": "codex", "error": str(ex)}
            bus.publish(resp)

    return Handler


def main() -> None:
    if not UI_HTML_PATH.is_file():
        print(f"找不到界面文件：{UI_HTML_PATH}", file=sys.stderr)
        sys.exit(1)
    bus = EventBus()
    ble = BleManager(bus)
    server = ThreadingHTTPServer(("127.0.0.1", 0), make_handler(bus, ble))
    port = server.server_address[1]
    url = f"http://127.0.0.1:{port}/"
    print(f"AgentInk macOS 客户端已启动：{url}")
    print("按 Ctrl+C 退出。")
    if os.environ.get("AGENTINK_NO_BROWSER") != "1":
        webbrowser.open(url)
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        print("\n正在退出…")
    finally:
        server.shutdown()


if __name__ == "__main__":
    main()
