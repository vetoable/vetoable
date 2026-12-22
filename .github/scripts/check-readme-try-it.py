#!/usr/bin/env python3
"""Runs the README's "Try it" commands as a reader would type them, and expects the answer the README shows.

The bash blocks under "## Try it" are read from README.md, not copied here: the clone line is checked and skipped (this
checkout is the clone), the `cd` line under it names the demo's folder, the `dotnet run` line is started there as written,
then every `curl` line is run as written and every address after "open " is requested. A request body is a file the README
shows (a json block after the file's name in backticks): it is written into an empty folder and `curl` runs there, as the
reader's second terminal would. One command per line, double quotes only: the same line works in bash, cmd and PowerShell.
Each "# you should see ...: <text>" comment names text that must be in the answer of the command above it.
The app gets no ASPNETCORE_* or DOTNET_* environment from the caller: only what the README's own command says.
The port is the README's own (5080), read from its `dotnet run` line. A demo database that is already in
samples/NorthwindOps is never deleted: the check stops and says so.

Usage: python3 -I .github/scripts/check-readme-try-it.py
"""
import os, re, signal, socket, subprocess, sys, tempfile, time, urllib.request, urllib.error

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
SEE = re.compile(r"^# you should see .*?: (?P<text>.+)$")
OPEN = re.compile(r"\bopen (?P<url>https?://\S+)")


def block():
    text = open(os.path.join(ROOT, "README.md"), encoding="utf-8").read()
    m = re.search(r"^## Try it\n(?P<section>.*?)(?=^## )", text, re.S | re.M)
    if not m: sys.exit('README.md: no "## Try it" section')
    blocks = re.findall(r"```bash\n(.*?)```", m["section"], re.S)
    if not blocks: sys.exit('README.md: no bash block under "## Try it"')
    lines = [line for b in blocks for line in b.split("\n") if line.strip()]
    for line in lines:
        if line.startswith("#"): continue
        if line.endswith("\\") or "&&" in line or "'" in line:
            sys.exit("Try it: one command per line, without && and without single quotes (cmd and PowerShell): " + line)
    files = dict(re.findall(r"`([\w-]+\.json)`[^`]*```json\n(.*?)```", m["section"], re.S))
    return lines, files


def port_of(command):
    m = re.search(r"localhost:(\d+)", command)
    if not m: sys.exit("the run command names no localhost port: " + command)
    return int(m[1])


def listening(port):
    with socket.socket() as s:
        s.settimeout(1)
        return s.connect_ex(("127.0.0.1", port)) == 0


def demo_databases():
    folder = os.path.join(ROOT, "samples", "NorthwindOps")
    return sorted(os.path.join(folder, name) for name in os.listdir(folder) if name.startswith("northwindops.db"))


def main():
    lines, files = block()
    run = [l for l in lines if l.startswith("dotnet run")]
    if len(run) != 1: sys.exit("Try it: expected one `dotnet run` line")
    props = open(os.path.join(ROOT, "src", "Directory.Build.props"), encoding="utf-8").read()
    address = re.search(r"<VetoableRepoUrl[^>]*>([^<]+)<", props)[1]
    clone, folder = f"git clone {address}.git", "cd " + address.rsplit("/", 1)[1] + "/"
    at = lines.index(run[0])
    if at != 2 or lines[0] != clone or not lines[1].startswith(folder):
        sys.exit(f"Try it: expected `{clone}` (src/Directory.Build.props), then `{folder}<the demo's folder>`, then the `dotnet run` line")
    demo = os.path.join(ROOT, *lines[1][len(folder):].split("/"))      # this checkout is the clone
    if not os.path.isdir(demo): sys.exit("Try it: no such folder in the repository: " + lines[1][len(folder):])
    port = port_of(run[0])
    if listening(port): sys.exit(f"port {port} is in use: the README's command cannot start there")

    # A reader's first run has no demo database yet. One that is already here is somebody's own (a developer ran the demo):
    # it is never deleted. The check refuses instead, and removes only the database its own run made.
    if demo_databases(): sys.exit("there is a demo database already: " + ", ".join(demo_databases()) + "\n"
        "It is yours, so this check does not delete it. Move it away (or delete it yourself) and run the check again.")
    env = {k: v for k, v in os.environ.items() if not k.startswith(("ASPNETCORE_", "DOTNET_ENVIRONMENT"))}
    log = tempfile.TemporaryFile("w+")
    app = subprocess.Popen(["bash", "-c", run[0]], cwd=demo, env=env, stdout=log, stderr=subprocess.STDOUT, start_new_session=True)
    failures = []
    terminal = tempfile.TemporaryDirectory()          # the reader's second terminal: a folder with the files the README shows
    for name, body in files.items():
        with open(os.path.join(terminal.name, name), "w", encoding="utf-8") as f: f.write(body)
    try:
        deadline = time.time() + 600                 # a cold build restores every package first
        while not listening(port):
            if app.poll() is not None or time.time() > deadline:
                log.seek(0); sys.exit(f"the app did not start with `{run[0]}`:\n{log.read()[-4000:]}")
            time.sleep(1)
        said = "Now listening on: http://localhost:%d" % port    # the line the README tells the reader to wait for
        for _ in range(20):
            log.seek(0)
            if said in log.read(): break
            time.sleep(0.5)
        else: failures.append(f"the app did not say `{said}`")
        answer = None
        for line in lines[lines.index(run[0]) + 1:]:
            see = SEE.match(line)
            if see:
                if answer is None or see["text"] not in answer: failures.append(f"not in the answer: {see['text']!r}\nthe answer was: {answer!r}")
                continue
            if line.startswith("curl "):
                for name in re.findall(r"@([^\s\"]+)", line):
                    if name not in files: failures.append(f"`{line}` sends {name}, which the README does not show as a json block")
                done = subprocess.run(["bash", "-c", line + " -sS -w '\\nHTTP %{http_code}'"], cwd=terminal.name, env=env, capture_output=True, text=True, timeout=120)
                answer = done.stdout + done.stderr
                print(line, "\n ->", answer[-600:])
                if not answer.rstrip().endswith("HTTP 200"): failures.append(f"`{line}` did not answer 200: {answer[-300:]}")
            for m in OPEN.finditer(line):
                try:
                    with urllib.request.urlopen(m["url"], timeout=60) as page: answer = page.read().decode("utf-8", "replace"); status = page.status
                except urllib.error.HTTPError as e: answer, status = "", e.code
                print("open", m["url"], "->", status, len(answer), "bytes")
                if status != 200: failures.append(f"{m['url']} answered {status}")
        if answer is None: failures.append("Try it has no curl line to check")
    finally:
        os.killpg(app.pid, signal.SIGTERM)
        try: app.wait(timeout=20)
        except subprocess.TimeoutExpired: os.killpg(app.pid, signal.SIGKILL)
        log.close()
        terminal.cleanup()
        for path in demo_databases(): os.remove(path)    # none was here before this run (checked above): these are its own
    if failures: sys.exit("README Try it: " + "\n".join(failures))
    print("README Try it: ok")


main()
