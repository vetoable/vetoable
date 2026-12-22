#!/usr/bin/env python3
"""Print the newest stable (no prerelease) version of a NuGet package, from nuget.org's flat container.

Usage: newest-stable.py <package id>
CI's "newest Microsoft packages" job uses it to pick Microsoft.Extensions.AI and Microsoft.Agents.AI (central package
management does not allow floating versions).
"""
import json
import re
import sys
import urllib.request

package = sys.argv[1].lower()
with urllib.request.urlopen(f"https://api.nuget.org/v3-flatcontainer/{package}/index.json", timeout=30) as response:
    versions = json.load(response)["versions"]
stable = [v for v in versions if re.fullmatch(r"\d+\.\d+\.\d+(\.\d+)?", v)]
if not stable:
    sys.exit(f"no stable version of {package}")
print(max(stable, key=lambda v: tuple(int(x) for x in v.split("."))))
