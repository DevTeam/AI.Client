"""Run a published Linux Host against its packaged WebKitGTK worker under X11."""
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


def run(server, log):
    for _ in range(150):
        match = re.search(r"Now listening on: (http://127.0.0.1:\d+)", log.read_text())
        if match or server.poll() is not None:
            break
        time.sleep(0.2)
    if not match:
        raise RuntimeError(log.read_text()[-1000:])

    def post(path, **body):
        request = urllib.request.Request(match[1] + "/api/" + path,
                                         data=json.dumps(body).encode(),
                                         headers={"Content-Type": "application/json"})
        with urllib.request.urlopen(request, timeout=25) as reply:
            return json.load(reply)

    project = post("projects", name="Browser", description="Linux fixture")["id"]
    chats = f"projects/{project}/chats"
    chat = post(chats, title="Smoke")["id"]
    route = f"{chats}/{chat}/browser/{chat}"

    def command(action, **args):
        result = post(route, action=action, **args)
        if result.get("error"):
            raise RuntimeError(result["error"])
        return result

    opened = command("open")
    assert "WebKitGTK" in opened["data"]
    assert not opened["capabilities"]["domOnly"] and opened["capabilities"]["navigation"]
    print(opened["data"])
    frame = command("frame")
    assert frame["data"].startswith("/9j/")
    time.sleep(0.25)
    assert command("frame")["data"] != frame["data"]
    button = json.loads(command("inspect")["data"])[0]
    lease = command("take")["lease"]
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
    assert post(route, action="navigate", text=match[1], lease=lease).get("error")
    command("navigate", text=f"http://127.0.0.1:{site.server_port}/", lease=lease)
    time.sleep(1)
    body = command("read", lease=lease)["data"]
    assert "Local application" in body and "blocked" in body and not trap.hits, (body, trap.hits)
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
    print("JPEG, trusted GTK click, drag, viewport sizes, text, Backspace, takeover, network denial and close passed")


if __name__ == "__main__":
    class Handler(http.server.BaseHTTPRequestHandler):
        def do_GET(self):
            self.server.hits.append(self.path)
            self.send_response(200)
            self.send_header("Content-Type", "text/html")
            self.end_headers()
            self.wfile.write(f"""<body>Local application<input oninput="this.nextElementSibling.textContent=this.value.length"><span></span><input type="password" value="sample"><script>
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
            process = subprocess.Popen(
                [executable, "--data-dir", directory, "--urls", "http://127.0.0.1:0", "--serve-web"],
                env=dict(os.environ, AI_BROWSER_FIXTURE="1", AI_BROWSER_PUBLIC_WEB="1" if "--internet" in sys.argv else "0", AI_BROWSER_TEST_PORT=str(site.server_port)),
                stdout=output, stderr=subprocess.STDOUT)
            try:
                run(process, logfile)
            except Exception:
                print(logfile.read_text()[-1800:])
                raise
            finally:
                process.terminate()
                process.wait(timeout=20)
