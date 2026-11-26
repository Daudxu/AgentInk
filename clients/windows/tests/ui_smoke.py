"""Exercise the desktop page with an isolated browser profile and a WebView2 test bridge."""
import base64
import os
from pathlib import Path

from PIL import Image
from playwright.sync_api import sync_playwright


def run_smoke_test():
    page_path = Path(__file__).resolve().parents[1] / "ui.html"
    edge = Path(os.environ["ProgramFiles(x86)"]) / "Microsoft/Edge/Application/msedge.exe"
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(executable_path=str(edge), headless=True, timeout=15000)
        page = browser.new_page(viewport={"width": 1280, "height": 800})
        page.set_default_timeout(5000)
        errors = []
        page.on("pageerror", lambda error: errors.append(str(error)))
        page.add_init_script("""window.sent = [];
            window.chrome = window.chrome || {};
            window.chrome.webview = {
                postMessage(m) { sent.push(m); },
                addEventListener(name, listener) { window.receive = m => listener({data:m}); }
            };""")
        page.goto(page_path.as_uri())
        nav = lambda name: page.locator(f"nav [data-page='{name}']").click()
        action = lambda name: page.locator(f"[data-action='{name}']").click()
        reply = lambda obj: page.evaluate("(x) => window.receive(x)", obj)
        values = lambda: page.locator(".metric .value").all_text_contents()
        assert values() == ["—"] * 7
        assert page.evaluate("sent") == ["readCodex","readAntigravity","restoreBle","getAntigravityCloud"]
        nav("source")
        reply({"type":"antigravityAuth", "ok":True, "signedIn":False, "loginPending":False, "proxy":"system", "message":"尚未登录 Google。"})
        action("cloud-login")
        assert page.evaluate("sent.at(-1)") == "loginAntigravityCloud"
        assert page.locator("[data-action=cloud-login]").is_disabled()
        action("cloud-cancel")
        assert page.evaluate("sent.at(-1)") == "cancelAntigravityCloud"
        reply({"type":"antigravityAuth", "ok":True, "signedIn":False, "loginPending":False, "proxy":"system", "message":"登录已取消。"})
        page.locator("[name=cloudProxyMode]").select_option("custom")
        page.locator("[name=cloudProxyUrl]").fill("http://127.0.0.1:7890")
        page.locator("#cloud-network button").click()
        assert page.evaluate("sent.at(-1)") == "proxyAntigravityCloud http://127.0.0.1:7890"
        reply({"type":"antigravityAuth", "ok":True, "signedIn":False, "loginPending":False, "proxy":"http://127.0.0.1:7890/", "message":"网络设置已保存。"})
        assert page.locator("[name=cloudProxyUrl]").input_value() == "http://127.0.0.1:7890/"
        artifact = Path(__file__).resolve().parent / "artifacts" / "google-cloud-source.png"
        artifact.parent.mkdir(exist_ok=True)
        page.locator("#cloud-network").locator("..").screenshot(path=str(artifact))
        reply({"type":"usage", "source":"antigravity", "retrieval":"local_service", "updated_at":"2026-11-25T00:00:00Z",
               "antigravity":{"gemini_5h":40,"gemini_5h_reset":"1h 05m","claude_5h":0}})
        assert page.evaluate("state.antigravity.gemini_weekly === null && state.antigravity.claude_weekly === null")
        reply({"type":"usage", "source":"antigravity", "retrieval":"file_fallback", "notice":"正在使用备用 JSON", "antigravity":{"gemini_5h":22}})
        assert "正在使用备用 JSON" in page.locator("main").text_content()
        reply({"type":"usage", "source":"antigravity", "error":"本机服务不可用"})
        reply({"type":"usage", "source":"antigravity", "error":"本机服务不可用"})
        reply({"type":"usage", "source":"antigravity", "error":"本机服务不可用"})
        assert "本机服务不可用" in page.locator("main").text_content()
        assert page.evaluate("state.antigravity.gemini_5h") == 22
        reply({"type":"usage", "source":"antigravity", "retrieval":"local_service", "antigravity":{"gemini_5h":None}})
        assert "正在使用备用 JSON" not in page.locator("main").text_content()
        nav("settings")
        page.locator("[name=interval]").select_option("custom")
        page.locator("[name=seconds]").fill("42")
        page.locator("[name=contextLow]").fill("25")
        page.locator("[name=lowThreshold]").fill("25")
        page.locator("#prefs button").click()
        assert "设置已保存" in page.locator("#saveToast").text_content()
        page.reload()
        nav("settings")
        assert page.locator("[name=seconds]").input_value() == "42"
        assert page.locator("[name=contextLow]").input_value() == "25"
        assert page.locator("[name=lowThreshold]").input_value() == "25"
        nav("source")
        action("edit-antigravity")
        page.locator("[name=gemini_5h]").fill("")
        page.locator("#manual .primary").click()
        nav("home")
        assert values()[3] == "—"
        nav("source")
        assert "readCodex" in page.evaluate("sent")
        reply({"type":"usage", "source":"codex", "codex":{"context_used":82, "model":"gpt-6.1-sol · low"}, "updated_at":"10:20:00"})
        nav("home")
        assert values() == ["—", "—", "18%", "—", "—", "—", "—"]
        assert page.locator(".value.warn").text_content() == "18%"
        nav("source")
        action("import")
        assert page.evaluate("sent.at(-1)") == "importUsage"
        reply({"type":"usage", "source":"file", "antigravity":{"gemini_5h":96,"gemini_weekly":98,"claude_5h":12,"claude_weekly":100}})
        nav("display")
        with page.expect_download() as download:
            action("png")
        with Image.open(download.value.path()) as picture:
            picture.load()
            png = picture.convert("RGB")
        assert png.size == (400, 300)
        assert set(png.getdata()) == {(0,0,0), (255,255,255), (186,41,41)}
        nav("device")
        action("scan")
        reply({"type":"devices","candidates":[{"id":"123","name":"EInk"}]})
        action("pair")
        assert page.evaluate("sent.at(-1)") == "pair 123"
        reply({"type":"ble","ok":True,"connected":True,"message":"已连接"})
        page.wait_for_function("sent.some(s=>s.startsWith('bleFrame '))")
        command=page.evaluate("sent.find(s=>s.startsWith('bleFrame '))")
        prefix,data=command.split()
        assert prefix=="bleFrame"
        frame=base64.b64decode(data,validate=True)
        assert len(frame)==30000
        result=Image.new("RGB",png.size,"white")
        for plane,color in [(frame[:15000],"black"),(frame[15000:],(186,41,41))]:
            result.paste(color,(0,0,400,300),Image.frombytes("1",png.size,plane))
        assert result.tobytes()==png.tobytes()
        reply({"type":"screen","ok":True,"message":"设备已接收画面"})
        assert "设备已接收画面" in page.locator("#sendState").text_content()
        nav("logs")
        assert "设备已接收画面" in page.locator("#events").text_content()
        assert not errors, errors
        browser.close()
        print("Verified six pages, saved settings, source updates, discovery, PNG and both bitplanes.")


if __name__ == "__main__":
    run_smoke_test()

