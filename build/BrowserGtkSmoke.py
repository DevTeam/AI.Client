"""Run a published Linux Host against its packaged WebKitGTK worker under X11."""
import json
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
    assert opened["capabilities"]["domOnly"] and not opened["capabilities"]["navigation"]
    print(opened["data"])
    frame = command("frame")
    assert frame["data"].startswith("/9j/")
    time.sleep(0.25)
    assert command("frame")["data"] != frame["data"]
    button = json.loads(command("inspect")["data"])[0]
    lease = command("take")["lease"]
    assert post(route, action="frame").get("error")
    command("click", x=button["x"], y=button["y"], lease=lease)
    assert "Synthetic" in command("read", lease=lease)["data"]
    assert post(route, action="navigate", text=match[1], lease=lease).get("error")
    command("resume", lease=lease)
    command("close")
    print("JPEG, DOM input, takeover, network denial and close passed")


if __name__ == "__main__":
    executable = pathlib.Path(sys.argv[1]).resolve()
    with tempfile.TemporaryDirectory(prefix="gtk-browser-") as directory:
        logfile = pathlib.Path(directory) / "host.log"
        with logfile.open("w") as output:
            process = subprocess.Popen(
                [executable, "--data-dir", directory, "--urls", "http://127.0.0.1:0", "--serve-web"],
                env=dict(os.environ, AI_BROWSER_FIXTURE="1", AI_BROWSER_PUBLIC_WEB="0"),
                stdout=output, stderr=subprocess.STDOUT)
            try:
                run(process, logfile)
            except Exception:
                print(logfile.read_text()[-1800:])
                raise
            finally:
                process.terminate()
                process.wait(timeout=20)
