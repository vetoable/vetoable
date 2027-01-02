#!/usr/bin/env python3
"""Pack-time check of every .nupkg in a folder (docs/supply-chain.md). Fails on anything unexpected.

Usage: check-package-contents.py <folder with .nupkg files>

Per package it checks that
  * every entry path is on the allow-list for that package (nothing else ships);
  * the required entries are there: nuspec, README.md, the SBOM (_manifest/spdx_2.2/manifest.spdx.json and its .sha256) and
    the assembly;
  * every nuspec dependency asks the lower bound published in src/Directory.Packages.props (property defaults, not overrides)
  * every package is on one of the two lists of ADR 0031 (NEUTRAL, NEEDS_ADAPTER), and no neutral one depends on
    Vetoable.EntityFrameworkCore or on any package with EntityFramework in its id, itself or through another Vetoable package in
    the folder;
  * a dependency on another Vetoable package is exactly the package's own version, [X] (ADR 0031 §3);
  * no entry outside the allow-list (so no .pdb, test file, key, .env or appsettings can ship);
  * every library .nupkg has exactly one .snupkg next to it (the tool package has none), and the .snupkg holds only that package's
    own .pdb and no machine path (the source paths are mapped to /_/);
  * the nuspec carries what nuget.org shows: a real description, authors, license expression, readme, icon and repository;
  * no entry (names, text or binaries, also UTF-16) holds a machine path such as /Users/..., /home/..., C:\\Users\\... or
    /github/workspace, or something that looks like a secret (private key block, GitHub token, AWS key id).
Findings name the package, the entry and the rule, never the matched text (a path or a secret would leak into the log).
"""
import json
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path
from zipfile import ZipFile

# Entries every package has (NuGet's own, plus README and the SBOM we add).
COMMON = [
    r"\[Content_Types\]\.xml",
    r"_rels/\.rels",
    r"package/services/metadata/core-properties/[0-9a-zA-Z]+\.psmdcp",
    r"README\.md",
    r"LICENSE(\.md|\.txt)?",
    r"icon\.png",
    r"_manifest/spdx_2\.2/manifest\.spdx\.json(\.sha256)?",
    r"\.signature\.p7s",  # only if author signing is ever switched on
]

# Per package: what else it may hold. {id} is the package id.
PER_PACKAGE = {
    "Vetoable.Abstractions": [r"lib/net10\.0/Vetoable\.Abstractions\.dll"],
    # ADR 0034: netstandard2.0 for adapters on .NET Framework 4.8 (EF6), net10.0 for everything else.
    "Vetoable.Evidence": [r"lib/(netstandard2\.0|net10\.0)/Vetoable\.Evidence\.(dll|xml)"],
    "Vetoable.Core": [r"lib/net10\.0/Vetoable\.Core\.dll"],
    "Vetoable.EntityFrameworkCore": [
        r"lib/net10\.0/Vetoable\.EntityFrameworkCore\.dll",
        r"analyzers/dotnet/cs/Vetoable\.Analyzers\.dll",  # VET010 and VET011
    ],
    "Vetoable.Mcp": [r"lib/net10\.0/Vetoable\.Mcp\.dll"],
    "Vetoable.Agent": [r"lib/net10\.0/Vetoable\.Agent\.dll"],
    "Vetoable.AspNetCore": [r"lib/net10\.0/Vetoable\.AspNetCore\.dll"],  # the windows' bundle is embedded in the dll
    "Vetoable.Blazor": [
        r"lib/net10\.0/Vetoable\.Blazor\.dll",
        r"build/Vetoable\.Blazor\.props",
        r"buildMultiTargeting/Vetoable\.Blazor\.props",
        r"buildTransitive/Vetoable\.Blazor\.props",
        r"build/Microsoft\.AspNetCore\.StaticWebAssets\.props",
        r"build/Microsoft\.AspNetCore\.StaticWebAssetEndpoints\.props",
        r"staticwebassets/Vetoable\.Blazor\.[a-z0-9]+\.lib\.module\.js",  # static web assets of the UI package
    ],
    "Vetoable.Cli": [
        r"tools/net10\.0/any/DotnetToolSettings\.xml",
        r"tools/net10\.0/any/Vetoable\.Cli\.(dll|deps\.json|runtimeconfig\.json)",
    ],
}

REQUIRED = [r"README\.md", r"_manifest/spdx_2\.2/manifest\.spdx\.json", r"_manifest/spdx_2\.2/manifest\.spdx\.json\.sha256"]

# The main assembly each package must carry: a package without it fails.
MAIN_ASSEMBLY = {pid: (r"tools/net10\.0/any/Vetoable\.Cli\.dll" if pid == "Vetoable.Cli"
                       else r"lib/net10\.0/" + re.escape(pid) + r"\.dll") for pid in PER_PACKAGE}

# Never a dependency of a package: build-time tools.
BUILD_ONLY = {"Microsoft.Sbom.Targets"}

# ADR 0031: the packages that must work with any data adapter. None of them may depend on the EF Core adapter or on any EF
# package, whoever publishes it (Microsoft.EntityFrameworkCore.*, Npgsql.EntityFrameworkCore.PostgreSQL, EntityFramework, ...).
NEUTRAL = {"Vetoable.Evidence", "Vetoable.Abstractions", "Vetoable.Core", "Vetoable.Mcp", "Vetoable.Cli"}
# The adapter and the packages that still need it. Every packed package is on one of the two lists.
NEEDS_ADAPTER = {"Vetoable.EntityFrameworkCore", "Vetoable.Agent", "Vetoable.AspNetCore", "Vetoable.Blazor"}
ADAPTER_ONLY = re.compile(r"(?i).*EntityFramework.*")

LOCAL_PATH = re.compile(
    rb"(?i)(?:/users/[^/\s]+/|/home/[^/\s]+/|[a-z]:/users/|/github/workspace|/private/var/|/private/tmp|/tmp/|/var/folders/|[a-z]:/a/|/root/|/mnt/|/volumes/[^/\s]+/users/|/_work/|/runner/work/)"
)
SECRET = re.compile(
    rb"-----BEGIN (?:RSA |EC |OPENSSH |DSA |ENCRYPTED )?PRIVATE KEY-----|gh[pousr]_[A-Za-z0-9]{36,}|github_pat_[A-Za-z0-9_]{50,}|AKIA[0-9A-Z]{16}|xox[baprs]-[0-9A-Za-z-]{20,}|sk-ant-[A-Za-z0-9_-]{20,}|sk-[A-Za-z0-9]{32,}|oy2[a-z0-9]{43}|AccountKey=[A-Za-z0-9+/]{40,}={0,2}"
)


def published_minimums(props: Path) -> dict[str, str]:
    """The lower bounds we publish: PackageVersion items of src/Directory.Packages.props, with a $(Property) resolved to the
    property's DEFAULT value (the one written with Condition="'$(Name)' == ''"), never to a value CI overrides."""
    root = ET.parse(props).getroot()
    defaults = {el.tag: (el.text or "").strip() for el in root.iter() if el.get("Condition", "").replace(" ", "") == f"'$({el.tag})'==''"}
    result = {}
    for el in root.iter("PackageVersion"):
        version = el.get("Version", "")
        m = re.fullmatch(r"\$\((\w+)\)", version)
        result[el.get("Include", "")] = defaults.get(m.group(1), "") if m else version
    return result


def dependency_problems(archive: ZipFile, pid: str, name: str, minimums: dict[str, str]) -> list[str]:
    nuspec = ET.fromstring(archive.read(pid + ".nuspec"))
    problems = []
    for dep in (el for el in nuspec.iter() if el.tag.endswith("}dependency") or el.tag == "dependency"):
        dep_id, range_ = dep.get("id", ""), dep.get("version", "")
        if dep_id in BUILD_ONLY:
            problems.append(f"{name}: nuspec depends on {dep_id}, a build-only tool")
        elif dep_id in minimums:
            lowest = re.sub(r"^[\[(]\s*", "", range_).split(",")[0].strip()
            if lowest != minimums[dep_id]:
                problems.append(f"{name}: nuspec asks {dep_id} {lowest or range_}, the published lower bound is {minimums[dep_id]}")
    return problems


def nuspec_dependencies(path: Path) -> dict[str, str]:
    """Dependency id -> version range, as the .nuspec says it."""
    pid = package_id(path)
    with ZipFile(path) as archive:
        if not pid or pid + ".nuspec" not in archive.namelist():
            return {}
        nuspec = ET.fromstring(archive.read(pid + ".nuspec"))
    return {el.get("id", ""): el.get("version", "") for el in nuspec.iter() if el.tag.split("}")[-1] == "dependency"}


def package_version(path: Path) -> str:
    pid = package_id(path)
    return path.name[len(pid) + 1: -len(".nupkg")] if pid else ""


def neutrality_problems(packages: list[Path]) -> list[str]:
    """A neutral package reaches no EF package and not the adapter: not directly, not through another package of this folder.
    Only this folder's packages are followed; what a third-party package brings is checked from the restored closure by
    NeutralPackagesTests."""
    direct = {package_id(p): set(nuspec_dependencies(p)) for p in packages if package_id(p)}
    problems = []
    for pid in sorted(direct.keys() - NEUTRAL - NEEDS_ADAPTER):
        problems.append(f"{pid}: on neither list of ADR 0031 (NEUTRAL, NEEDS_ADAPTER in check-package-contents.py): say which it is")
    for pid in sorted(NEUTRAL & direct.keys()):
        seen, todo, via = set(), [(d, pid) for d in direct[pid]], {}
        while todo:
            dep, parent = todo.pop()
            if dep in seen:
                continue
            seen.add(dep)
            via[dep] = parent
            todo += [(d, dep) for d in direct.get(dep, ())]
        for dep in sorted(d for d in seen if ADAPTER_ONLY.fullmatch(d)):
            how = "" if via[dep] == pid else f" through {via[dep]}"
            problems.append(f"{pid}: an adapter-neutral package depends on {dep}{how} (ADR 0031)")
    for pid in sorted((NEUTRAL | NEEDS_ADAPTER) - direct.keys()):
        problems.append(f"{pid}: the package is missing from the folder, so its dependencies were not checked")
    return problems


def sibling_pin_problems(packages: list[Path]) -> list[str]:
    """ADR 0031 §3: a dependency on another Vetoable package is exactly the package's own version, written [X]."""
    problems = []
    for path in packages:
        version = package_version(path)
        for dep, range_ in sorted(nuspec_dependencies(path).items()):
            if dep.startswith("Vetoable.") and range_ != f"[{version}]":
                problems.append(f"{path.name}: depends on {dep} {range_ or '(any)'}, not exactly on its own version [{version}] (ADR 0031)")
    return problems


def metadata_problems(archive: ZipFile, pid: str, name: str) -> list[str]:
    """What nuget.org shows: description, authors, license expression, readme, icon, repository, and the icon file itself."""
    meta = next(el for el in ET.fromstring(archive.read(pid + ".nuspec")).iter() if el.tag.endswith("metadata"))
    def get(tag: str):
        return next((el for el in meta if el.tag.split("}")[-1] == tag), None)
    problems = []
    for tag in ("authors", "readme", "icon", "projectUrl", "tags"):
        el = get(tag)
        if el is None or not (el.text or "").strip():
            problems.append(f"{name}: nuspec has no <{tag}>")
    desc = get("description")
    if desc is None or len((desc.text or "").strip()) < 40 or (desc.text or "").strip() == "Package Description":
        problems.append(f"{name}: nuspec description is missing or the default")
    lic = get("license")
    if lic is None or lic.get("type") != "expression" or (lic.text or "").strip() != "MIT":
        problems.append(f"{name}: nuspec license is not the expression MIT")
    repo = get("repository")
    if repo is None or not repo.get("url") or not repo.get("commit"):
        problems.append(f"{name}: nuspec repository has no url or commit (Source Link needs both)")
    if "icon.png" not in archive.namelist():
        problems.append(f"{name}: icon.png is not in the package")
    return problems


def symbol_problems(path: Path) -> list[str]:
    """A .snupkg: only NuGet's own parts and the .pdb of its own package, and no machine path inside."""
    pid = package_id(path)
    if not pid:
        return [f"{path.name}: unknown package id"]
    # netstandard2.0: only Vetoable.Evidence builds it (ADR 0034); its package holds that target's assembly too.
    allowed = [re.compile(p + "$") for p in COMMON[:3] + [re.escape(pid) + r"\.nuspec", r"lib/(net10\.0|netstandard2\.0)/" + re.escape(pid) + r"\.pdb"]]
    problems = []
    with ZipFile(path) as archive:
        names = [i.filename for i in archive.infolist() if not i.is_dir()]
        for name in names:
            if not any(a.match(name) for a in allowed):
                problems.append(f"{path.name}: {name}: not allowed in the symbol package of {pid} (only its own .pdb)")
            flat = archive.read(name).replace(b"\x00", b"")
            if LOCAL_PATH.search(name.encode() + b"\n" + flat.replace(b"\\", b"/")):
                problems.append(f"{path.name}: {name}: holds a machine-specific path (build with ContinuousIntegrationBuild=true)")
        if f"lib/net10.0/{pid}.pdb" not in names:
            problems.append(f"{path.name}: the package's own .pdb is missing")
    return problems


def pairing_problems(packages: list[Path], symbols: list[Path]) -> list[str]:
    """One .snupkg per library .nupkg (same name), none for the tool, none without a package."""
    problems = []
    have = {s.name[: -len(".snupkg")] for s in symbols}
    for pkg in packages:
        stem = pkg.name[: -len(".nupkg")]
        if package_id(pkg) == "Vetoable.Cli":
            if stem in have:
                problems.append(f"{pkg.name}: the tool package must not have a .snupkg")
        elif stem not in have:
            problems.append(f"{pkg.name}: no .snupkg next to it")
    for s in symbols:
        if s.name[: -len(".snupkg")] not in {p.name[: -len(".nupkg")] for p in packages}:
            problems.append(f"{s.name}: no .nupkg for this symbol package")
    return problems


def package_id(path: Path) -> str:
    # Vetoable.Core.0.1.0-preview.12.nupkg -> Vetoable.Core (the id is the longest known prefix)
    for known in sorted(PER_PACKAGE, key=len, reverse=True):
        if path.name.startswith(known + "."):
            return known
    return ""


def check(path: Path, minimums: dict[str, str]) -> list[str]:
    pid = package_id(path)
    if not pid:
        return [f"{path.name}: unknown package id (add it to PER_PACKAGE in check-package-contents.py)"]
    # The XML documentation file sits next to the main assembly (IntelliSense).
    xml_doc = [] if pid == "Vetoable.Cli" else [r"lib/net10\.0/" + re.escape(pid) + r"\.xml"]
    allowed = [re.compile(p + "$") for p in COMMON + PER_PACKAGE[pid] + xml_doc + [re.escape(pid) + r"\.nuspec"]]
    problems: list[str] = []
    with ZipFile(path) as archive:
        names = [i.filename for i in archive.infolist() if not i.is_dir()]
        for name in names:
            if not any(a.match(name) for a in allowed):
                problems.append(f"{path.name}: {name}: not on the allow-list for {pid}")
        for pattern in REQUIRED + [re.escape(pid) + r"\.nuspec", MAIN_ASSEMBLY[pid]]:
            if not any(re.fullmatch(pattern, n) for n in names):
                problems.append(f"{path.name}: required entry missing: {pattern.replace(chr(92), '')}")
        if pid + ".nuspec" in names:
            problems += metadata_problems(archive, pid, path.name)
            problems += dependency_problems(archive, pid, path.name, minimums)
        sbom = "_manifest/spdx_2.2/manifest.spdx.json"
        if sbom in names:
            try:
                doc = json.loads(archive.read(sbom))
                if not str(doc.get("spdxVersion", "")).startswith("SPDX-") or not doc.get("packages"):
                    problems.append(f"{path.name}: {sbom}: not an SPDX document with packages")
            except ValueError:
                problems.append(f"{path.name}: {sbom}: not valid JSON")
        for name in names:
            # UTF-16 text (a .NET string literal) has a zero byte between letters: drop them once, then look.
            flat = archive.read(name).replace(b"\x00", b"")
            if LOCAL_PATH.search(name.encode() + b"\n" + flat.replace(b"\\", b"/")):
                problems.append(f"{path.name}: {name}: holds a machine-specific path (build with ContinuousIntegrationBuild=true)")
            if SECRET.search(flat):
                problems.append(f"{path.name}: {name}: looks like it holds a secret")
    return problems


def main() -> int:
    folder = Path(sys.argv[1]) if len(sys.argv) > 1 else Path("packages")
    packages = sorted(folder.glob("*.nupkg"))
    if not packages:
        print(f"No .nupkg files in {folder}")
        return 1
    minimums = published_minimums(Path(__file__).resolve().parents[2] / "src" / "Directory.Packages.props")
    if not minimums.get("Microsoft.Extensions.AI.Abstractions"):
        print("FAIL could not read the lower bounds from src/Directory.Packages.props")
        return 1
    problems = [p for package in packages for p in check(package, minimums)]
    symbols = sorted(folder.glob("*.snupkg"))
    problems += [p for s in symbols for p in symbol_problems(s)]
    problems += pairing_problems(packages, symbols)
    problems += neutrality_problems(packages)
    problems += sibling_pin_problems(packages)
    for p in problems:
        print("FAIL " + p)
    print(f"Checked {len(packages)} packages: {'FAILED' if problems else 'ok'}")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
