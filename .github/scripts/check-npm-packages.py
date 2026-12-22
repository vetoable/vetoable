#!/usr/bin/env python3
"""What `npm pack` would publish for each package under web/packages (docs/supply-chain.md). Fails on anything unexpected.

Usage (from web/, after `npm run build`): python3 -I ../.github/scripts/check-npm-packages.py

Per package it checks that
  * package.json has a scoped @vetoable/ name, a version, license MIT, repository, homepage, bugs, public access;
  * README.md, LICENSE and package.json are in the tarball, and everything else is under dist/;
  * every target of main, types and exports exists in the tarball;
  * no tests, sources, tsconfig, source map (.map), .env, key or machine path ships.
Findings name the package and the file, never matched text.
"""
import json
import re
import subprocess
import sys
from pathlib import Path

LOCAL_PATH = re.compile(r"(?i)(/users/[^/\s]+/|/home/[^/\s]+/|[a-z]:[/\\]users[/\\]|/github/workspace|/private/var/|/tmp/|/runner/work/)")
BAD_NAME = re.compile(r"(^|/)(test|tests|src|node_modules)/|\.test\.|\.spec\.|tsconfig|\.env|\.pem$|\.key$|\.tsbuildinfo$|^vite\.config|^vitest")
SECRET = re.compile(r"-----BEGIN [A-Z ]*PRIVATE KEY-----|gh[pousr]_[A-Za-z0-9]{36,}|github_pat_[A-Za-z0-9_]{50,}|AKIA[0-9A-Z]{16}|npm_[A-Za-z0-9]{36}")


def export_targets(node) -> list[str]:
    """Every file path named anywhere in an `exports` value (a string, or conditions nested in objects)."""
    if isinstance(node, str):
        return [node] if node.startswith("./") else []
    if isinstance(node, dict):
        return [t for v in node.values() for t in export_targets(v)]
    return []


def main() -> int:
    root = Path("packages")
    problems = []
    names = sorted(p for p in root.iterdir() if (p / "package.json").is_file())
    if not names:
        print("No packages under web/packages")
        return 1
    for pkg in names:
        meta = json.loads((pkg / "package.json").read_text(encoding="utf-8"))
        who = meta.get("name", pkg.name)
        if not str(meta.get("name", "")).startswith("@vetoable/"):
            problems.append(f"{pkg.name}: name is not in the @vetoable scope")
        if not re.fullmatch(r"\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?", str(meta.get("version", ""))):
            problems.append(f"{who}: no valid version")
        if meta.get("license") != "MIT":
            problems.append(f"{who}: license is not MIT")
        for field in ("description", "repository", "homepage", "bugs", "keywords", "author"):
            if not meta.get(field):
                problems.append(f"{who}: package.json has no {field}")
        if (meta.get("publishConfig") or {}).get("access") != "public":
            problems.append(f"{who}: publishConfig.access is not public (a scoped package defaults to private)")
        out = subprocess.run(["npm", "pack", "--dry-run", "--json"], cwd=pkg, capture_output=True, text=True, check=True).stdout
        files = [f["path"] for f in json.loads(out)[0]["files"]]
        for need in ("README.md", "LICENSE", "package.json"):
            if need not in files:
                problems.append(f"{who}: {need} is not in the tarball")
        for f in files:
            if f not in ("README.md", "LICENSE", "package.json") and not f.startswith("dist/"):
                problems.append(f"{who}: {f}: outside dist/")
            if BAD_NAME.search(f):
                problems.append(f"{who}: {f}: a test, source or config file would ship")
            text = (pkg / f).read_bytes().decode("utf-8", "replace")
            if SECRET.search(text):
                problems.append(f"{who}: {f}: looks like it holds a secret")
            if LOCAL_PATH.search(text):
                problems.append(f"{who}: {f}: holds a machine-specific path")
        for f in files:
            if f.endswith(".map"):
                problems.append(f"{who}: {f}: a source map would ship (it points at sources that are not in the package)")
        for target in export_targets(meta.get("exports")):
            if target.lstrip("./") not in files:
                problems.append(f"{who}: exports target {target} is not in the tarball")
        main_entry = meta.get("main")
        if main_entry and main_entry.lstrip("./") not in files:
            problems.append(f"{who}: main {main_entry} is not in the tarball (run npm run build)")
        for entry in ("types",):
            if meta.get(entry) and meta[entry].lstrip("./") not in files:
                problems.append(f"{who}: {entry} {meta[entry]} is not in the tarball")
    for p in problems:
        print("FAIL " + p)
    print(f"Checked {len(names)} npm packages: {'FAILED' if problems else 'ok'}")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
