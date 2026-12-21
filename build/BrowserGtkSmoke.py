"""Run a published Linux Host against its packaged WebKit worker under X11 or Wayland."""
import json
import http.server
import threading
import os
import pathlib
import re
import subprocess
import sys
import tempfile
import time
import urllib.request
import uuid


def run(server, log):
    for _ in range(150):
        publication = log.parent / "host.json"
        if publication.exists():
            host = json.loads(publication.read_text())
            assert host["processId"] == server.pid
            address = host["address"].rstrip("/")
            break
        match = re.search(r"Now listening on: (http://127.0.0.1:\d+)", log.read_text())
        if match:
            address = match[1]
            break
        if server.poll() is not None:
            raise RuntimeError(log.read_text()[-1000:])
        time.sleep(0.2)
    else:
        raise RuntimeError(log.read_text()[-1000:])

    def post(path, **body):
        request = urllib.request.Request(address + "/api/" + path,
                                         data=json.dumps(body).encode(),
                                         headers={"Content-Type": "application/json"})
        with urllib.request.urlopen(request, timeout=25) as reply:
            return json.load(reply)

    with urllib.request.urlopen(address + "/api/browser/available", timeout=10) as response:
        available = json.load(response)
    if "--disabled" in sys.argv:
        assert available is False
        print("Browser opt-out passed")
        return
    assert available is True
    project = post("projects", name="Browser", description="Linux fixture")["id"]
    chats = f"projects/{project}/chats"
    details = post(chats, title="Smoke")
    chat = details["id"]
    messages = f"{chats}/{chat}/messages"
    root = str(uuid.uuid4())
    details = post(messages, id=root, branchId=chat, revision=details["revision"], role="user", content="Root")
    route = f"{chats}/{chat}/browser/{chat}"

    def command(action, **args):
        result = post(route, action=action, **args)
        if result.get("error"):
            raise RuntimeError(result["error"])
        return result

    opened = command("open")
    assert "WebKit" in opened["data"]
    if "--wpe" in sys.argv or not os.environ.get("DISPLAY"):
        assert "WPE WebKit" in opened["data"]
    assert not opened["capabilities"]["domOnly"] and opened["capabilities"]["navigation"]
    print(opened["data"])
    if "--defaults" in sys.argv:
        lease = command("take")["lease"]
        command("navigate", text="https://example.com/", lease=lease)
        body = command("read", lease=lease)["data"]
        assert re.search("documentation examples|Example Domain", body), body[:160]
        command("resume", lease=lease)
        snapshot = command("evidence")["data"]
        assert command("snapshot", text=snapshot)["data"].startswith("/9j/")
        command("close")
        print("Public HTTPS and JPEG with no browser environment overrides passed")
        return
    frame = command("frame")
    assert frame["data"].startswith("/9j/")
    time.sleep(0.25)
    assert command("frame")["data"] != frame["data"]
    lease = command("take")["lease"]
    other = command("newTab", lease=lease)
    assert other["activeTab"] != opened["activeTab"] and len(other["tabs"]) == 2
    assert command("closeTab", lease=lease)["activeTab"] == opened["activeTab"]
    button = json.loads(command("inspect", lease=lease)["data"])[0]
    assert post(route, action="frame").get("error")
    command("click", x=button["x"], y=button["y"], lease=lease)
    time.sleep(0.3)
    observed = command("read", lease=lease)["data"]
    assert "Trusted" in observed, observed
    for size, expected in (("phone", [390, 844]), ("tablet", [768, 1024]), ("desktop", [1280, 720])):
        assert json.loads(command("viewport", text=size, lease=lease)["data"]) == expected
    slider = json.loads(command("inspect",lease=lease)["data"])[3]
    command("drag", x=slider["x"]-0.045, y=slider["y"], endX=slider["x"]+0.04, endY=slider["y"],lease=lease)
    time.sleep(0.3)
    assert "Dragged" in command("read",lease=lease)["data"]
    elements = json.loads(command("inspect", lease=lease)["data"])
    ref = next(item["ref"] for item in elements if item["name"] == "Replace")
    command("click", lease=lease, reference=ref)
    assert post(route, action="click", lease=lease, reference=ref).get("error")
    assert post(route, action="navigate", text=address, lease=lease).get("error")
    command("navigate", text=f"http://127.0.0.1:{site.server_port}/", lease=lease)
    time.sleep(1)
    body = command("read", lease=lease)["data"]
    assert "Local application" in body and "blocked" in body and not trap.hits, (body, trap.hits)
    diagnostics = json.loads(command("diagnostics", lease=lease)["data"])
    assert diagnostics["errors"] is not None and diagnostics["resources"] >= 0
    print("Loopback application loaded and forbidden subresource blocked")
    command("resume", lease=lease)
    evidence = command("evidence")["data"]
    assert command("snapshot", text=evidence)["data"].startswith("/9j/")
    if "--internet" in sys.argv:
        lease = command("take")["lease"]
        command("navigate", text="https://example.com/", lease=lease)
        assert re.search("documentation examples|Example Domain", command("read", lease=lease)["data"])
        command("resume", lease=lease)
        assert command("evidence")["data"]
        print("Public HTTPS and screenshot OK")
    print("External snapshot OK")
    lease = command("take")["lease"]
    command("navigate", text=f"http://127.0.0.1:{site.server_port}/", lease=lease)
    field = json.loads(command("inspect",lease=lease)["data"])[0]
    command("click",x=field["x"],y=field["y"],lease=lease)
    command("text",text="abc",lease=lease)
    time.sleep(.2)
    assert "application3" in command("read",lease=lease)["data"]
    command("key",text="Backspace",lease=lease)
    time.sleep(.2)
    edited = command("read",lease=lease)["data"]
    assert "application2" in edited, edited
    command("resume", lease=lease)
    assert post(route, action="evidence").get("error")

    command("close")
    command("open")
    restored = command("read")["data"]
    assert "returning cookie" in restored, restored
    details = post(messages, parentId=root, branchId=chat, revision=details["revision"], role="assistant", content="Main")
    child = str(uuid.uuid4())
    post(messages, parentId=root, id=child, branchId=child, parentBranchId=chat,
         revision=details["revision"], role="assistant", content="Child")
    child_route = f"{chats}/{chat}/browser/{child}"
    fork = post(child_route, action="open")
    assert fork.get("activeTab") and fork["activeTab"] != opened["activeTab"]
    fresh = post(child_route, action="read")["data"]
    assert "fresh empty" in fresh, fresh
    post(child_route, action="close")
    command("close")
    print("Persistent cookie, local storage and isolated branch passed")
    print("JPEG, trusted WebKit click, drag, viewport sizes, text, Backspace, takeover, network denial and close passed")


if __name__ == "__main__":
    class Handler(http.server.BaseHTTPRequestHandler):
        def do_GET(self):
            self.server.hits.append(self.path)
            self.send_response(200)
            self.send_header("Content-Type", "text/html")
            self.end_headers()
            self.wfile.write(f"""<body>Local application<input oninput="this.nextElementSibling.textContent=this.value.length"><span></span><input type="password" value="sample"><script>
                document.body.append(localStorage.visited ? ' returning' : ' fresh');
                document.body.append(document.cookie.includes('smoke=1') ? ' cookie' : ' empty');
                document.cookie='smoke=1; Max-Age=3600; SameSite=Strict';
                localStorage.visited='1';
                fetch('http://127.0.0.1:{trap.server_port}/deny',{{mode:'no-cors'}})
                .catch(()=>document.body.append(' blocked'))</script></body>""".encode())

    site, trap = [http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler) for _ in range(2)]
    for instance in (site, trap):
        instance.hits = []
        threading.Thread(target=instance.serve_forever, daemon=True).start()
    executable = pathlib.Path(sys.argv[1]).resolve()
    with tempfile.TemporaryDirectory(prefix="gtk-browser-") as directory:
        logfile = pathlib.Path(directory) / "host.log"
        with logfile.open("w") as output:
            environment = dict(os.environ, DOTNET_ENVIRONMENT="BrowserSmoke", AI_BROWSER_TEST_PORT=str(site.server_port))
            environment.pop("AI_BROWSER_ENABLED", None)
            environment.pop("AI_BROWSER_PUBLIC_WEB", None)
            if "--disabled" in sys.argv:
                environment["AI_BROWSER_ENABLED"] = "0"
            if "--defaults" in sys.argv:
                if "--internet" not in sys.argv:
                    raise ValueError("--defaults requires --internet")
                environment = {k: v for k, v in environment.items() if not k.startswith("AI_BROWSER_")}
            elif "--internet" not in sys.argv:
                environment["AI_BROWSER_PUBLIC_WEB"] = "0"
            process = subprocess.Popen(
                [executable, "--data-dir", directory] + ([] if executable.name == "AI.Desktop" else
                    ["--urls", "http://127.0.0.1:0", "--serve-web"]),
                env=environment,
                stdout=output, stderr=subprocess.STDOUT)
            try:
                run(process, logfile)
            except Exception:
                print(logfile.read_text()[-1800:])
                raise
            finally:
                process.terminate()
                process.wait(timeout=20)
