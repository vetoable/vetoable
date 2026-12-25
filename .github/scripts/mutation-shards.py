"""The nightly mutation run (.github/workflows/mutation.yml), split into jobs that each finish inside their time limit.

One Stryker job for all of Vetoable.Core or Vetoable.EntityFrameworkCore ran past three hours on a GitHub-hosted runner and
was cancelled, so no score came out. Here each project's source files are dealt into a fixed number of shards; one job mutates
one shard (Stryker --mutate <file> ...), and the last job adds the shards' reports up into the project's score and compares
it with the project's break score. Every mutant of every file is tested every night: nothing is sampled or carried over.

The shards are computed from the files on disk, heaviest first into the lightest shard, so a new file is in exactly one
shard without anyone listing it. "check" proves that for the working tree; "score" proves it for what the jobs actually ran
(each job records its file list next to its report) and fails if a shard's report is missing.

A file's weight is the time its mutants take, in seconds, estimated from an earlier run and kept in
tests/mutation-weights.json: a fixed time for each mutant plus a time for each test run it needs (Stryker runs, for each
mutant, only the tests that reach it). Line counts do not say this: with equal line counts one EntityFrameworkCore shard took
37 minutes and two ran past 120, because some files are reached by a few tests and the startup code by nearly all of them.
A file the table does not know weighs its line count times the project's average. The table only decides which shard a file
lands in; a stale table makes the shards uneven, it cannot drop a file. "weights" rewrites it from a night's reports
(download the run's stryker-* artifacts into one folder).

Usage, from the repository root:
  python3 -I .github/scripts/mutation-shards.py matrix                     the job matrix as JSON (one entry per shard)
  python3 -I .github/scripts/mutation-shards.py files <project> <shard>    that shard's files, relative to the project
  python3 -I .github/scripts/mutation-shards.py check                      every file in exactly one shard, or exit 1
  python3 -I .github/scripts/mutation-shards.py score <reports dir>        add up the reports; exit 1 below the break score
  python3 -I .github/scripts/mutation-shards.py weights <reports dir>      rewrite tests/mutation-weights.json from reports
"""
import json
import os
import pathlib
import posixpath
import re
import sys

ROOT = pathlib.Path(".")
WEIGHTS = ROOT / "tests" / "mutation-weights.json"
# Measured on GitHub-hosted runners (run 51750067550): about 20 ms for one run of one test, and per mutant the time in the
# project's "mutant_seconds" (more test projects to start, more seconds). SETUP_MINUTES: build, first test run, coverage.
TEST_RUN_SECONDS = 0.02
SETUP_MINUTES = 7

# tests: the project's own test project, where Stryker runs. more: the other fast test projects that run the mutated code.
# Matrix.Tests (Docker, slow) and E2E stay out; so does Mcp.Tests (its test hosts do not exit after a mutant times out, so they
# pile up). For EF only EF.Tests and Cli.Tests: with AspNetCore.Tests the EF job left ~90 test hosts behind, and Agent.Tests
# had one host looping for hours.
# break: the measured score minus 3, never below 70 (run 50150418246 on 1c11699: Core 86.19, Agent 76.33,
# EntityFrameworkCore 71.92). Below it the night run fails and someone writes the missing tests. It is compared with the
# project's score over all its shards, the same number one unsplit job would report.
# shards: how many jobs the project's files are dealt into. Raise it when a shard comes near the job's timeout-minutes
# (first refresh the weights: an uneven split is cheaper to fix than one more job).
# mutant_seconds: see TEST_RUN_SECONDS below.
PROJECTS = {
    "Vetoable.Core": {
        "tests": "Vetoable.Core.Tests",
        "more": ["Vetoable.EntityFrameworkCore.Tests", "Vetoable.Agent.Tests", "Vetoable.AspNetCore.Tests"],
        "break": 83,
        "shards": 7,
        "mutant_seconds": 7,
    },
    "Vetoable.Agent": {
        "tests": "Vetoable.Agent.Tests",
        "more": ["Vetoable.AspNetCore.Tests"],
        "break": 73,
        "shards": 2,
        "mutant_seconds": 3.2,
    },
    "Vetoable.EntityFrameworkCore": {
        "tests": "Vetoable.EntityFrameworkCore.Tests",
        "more": ["Vetoable.Cli.Tests"],
        "break": 70,
        "shards": 11,
        "mutant_seconds": 1.3,
    },
}


def source_files(project: str) -> dict[str, int]:
    """Every C# file the project compiles, as a path relative to the project folder, with its line count."""
    folder = ROOT / "src" / project
    files = [p for p in folder.rglob("*.cs") if not {"bin", "obj"} & set(p.relative_to(folder).parts)]
    csproj = (folder / f"{project}.csproj").read_text(encoding="utf-8-sig")
    if re.search(r"<Compile\s+(Remove|Update)=", csproj):
        sys.exit(f"{project}.csproj has <Compile Remove/Update>: teach source_files() about it first")
    for linked in re.findall(r'<Compile\s+Include="([^"]+)"', csproj):  # a file of another project, compiled into this one
        if "*" in linked:
            sys.exit(f"{project}.csproj has a <Compile Include> with a wildcard: teach source_files() about it first")
        files.append(folder / linked.replace("\\", "/"))
    out = {}
    for p in files:
        rel = os.path.relpath(p, folder).replace(os.sep, "/")
        out[rel] = len(p.read_text(encoding="utf-8-sig").splitlines())
    return out


def repo_path(project: str, rel: str) -> str:
    """A project-relative path as a path from the repository root (a linked file's ../ resolved)."""
    return posixpath.normpath(f"src/{project}/{rel}")


def shards(project: str) -> list[list[str]]:
    """The project's files dealt into its shards: heaviest file first, each into the lightest shard so far."""
    count = PROJECTS[project]["shards"]
    bins: list[list[str]] = [[] for _ in range(count)]
    load = [0] * count
    for rel, weight in sorted(weights(project).items(), key=lambda f: (-f[1], f[0])):
        lightest = load.index(min(load))
        bins[lightest].append(rel)
        load[lightest] += weight
    return [sorted(b) for b in bins]


def weights(project: str) -> dict[str, float]:
    """Every source file of the project with its estimated seconds; an unmeasured file gets the average for its lines."""
    lines = source_files(project)
    measured = json.loads(WEIGHTS.read_text()).get(project, {}) if WEIGHTS.is_file() else {}
    measured = {rel: seconds for rel, seconds in measured.items() if rel in lines}
    per_line = sum(measured.values()) / sum(lines[rel] for rel in measured) if measured else 1.0
    return {rel: measured.get(rel, count * per_line) for rel, count in lines.items()}


def partition_errors(project: str, parts: list[list[str]]) -> list[str]:
    """What is wrong with these shards as a split of the project's files: a file in none, in two, or not a source file."""
    errors = []
    seen: dict[str, int] = {}
    for number, part in enumerate(parts, start=1):
        for rel in part:
            if rel in seen:
                errors.append(f"{project}: {rel} is in shard {seen[rel]} and in shard {number}")
            seen[rel] = number
    expected = set(source_files(project))
    errors += [f"{project}: {rel} is in no shard" for rel in sorted(expected - set(seen))]
    errors += [f"{project}: {rel} is in shard {seen[rel]} but is not a source file" for rel in sorted(set(seen) - expected)]
    errors += [f"{project}: shard {n} is empty" for n, part in enumerate(parts, start=1) if not part]
    return errors


def matrix() -> None:
    entries = []
    for project, cfg in PROJECTS.items():
        for number in range(1, cfg["shards"] + 1):
            entries.append({"project": project, "shard": number, "of": cfg["shards"],
                            "tests": cfg["tests"], "more": " ".join(cfg["more"])})
    print(json.dumps({"include": entries}))


def check() -> None:
    errors = []
    for project in PROJECTS:
        parts = shards(project)
        errors += partition_errors(project, parts)
        sizes = weights(project)
        for number, part in enumerate(parts, start=1):
            minutes = SETUP_MINUTES + sum(sizes[f] for f in part) / 60
            print(f"{project} {number}/{len(parts)}: {len(part)} files, about {minutes:.0f} min")
    for e in errors:
        print(f"ERROR {e}")
    sys.exit(1 if errors else 0)


def score(reports_dir: str) -> None:
    """Reads <reports dir>/stryker-<project>-<shard>/{shard.json, **/mutation-report.json} and prints a Markdown summary."""
    failures = []
    warnings = []
    print("| project | mutants tested | killed | timeout | survived | no coverage | score | break |")
    print("|---|---:|---:|---:|---:|---:|---:|---:|")
    for project, cfg in PROJECTS.items():
        ran: list[list[str]] = []
        counts: dict[str, int] = {}
        complete = True
        unstable: list[str] = []
        everything = {repo_path(project, rel) for rel in source_files(project)}
        for number in range(1, cfg["shards"] + 1):
            folder = pathlib.Path(reports_dir) / f"stryker-{project}-{number}"
            reports = sorted(folder.rglob("mutation-report.json"))
            if not (folder / "shard.json").is_file() or len(reports) != 1:
                failures.append(f"{project}: shard {number}/{cfg['shards']} left no report (failed, timed out or cancelled)")
                complete = False
                continue
            shard = json.loads((folder / "shard.json").read_text())
            mine = shard["files"]
            ran.append(mine)
            if shard.get("failingAtStart"):
                unstable.append(f"{number}/{cfg['shards']} ({shard['failingAtStart']} failing)")
            # A report names every file of the project; the ones outside the shard are there as Ignored ("Removed by mutate
            # filter"). Count only the shard's own files, and refuse a report where one of them was filtered out after all.
            wanted = {repo_path(project, rel) for rel in mine}
            for path, entry in json.loads(reports[0].read_text(encoding="utf-8-sig"))["files"].items():
                path = posixpath.normpath(path.replace("\\", "/"))
                if not entry["mutants"]:
                    continue
                if not any(path.endswith("/" + known) for known in everything):
                    failures.append(f"{project}: the report of shard {number} has mutants in {path}, a file no shard owns")
                if not any(path.endswith("/" + w) for w in wanted):
                    continue
                for mutant in entry["mutants"]:
                    if mutant.get("statusReason") == "Removed by mutate filter":
                        failures.append(f"{project}: shard {number} did not mutate its own file {path}")
                        break
                    counts[mutant["status"]] = counts.get(mutant["status"], 0) + 1
        if complete:
            failures += partition_errors(project, ran)
        killed, timeout = counts.get("Killed", 0), counts.get("Timeout", 0)
        survived, uncovered = counts.get("Survived", 0), counts.get("NoCoverage", 0)
        # Stryker's own score: detected / (detected + undetected). Ignored and CompileError mutants are in neither.
        valid = killed + timeout + survived + uncovered
        percent = 100.0 * (killed + timeout) / valid if valid else 0.0
        shown = f"{percent:.2f}" if complete else "incomplete"
        print(f"| {project} | {valid - uncovered} | {killed} | {timeout} | {survived} | {uncovered} | {shown} | {cfg['break']} |")
        if complete and percent < cfg["break"]:
            failures.append(f"{project}: score {percent:.2f} is below the break score {cfg['break']}")
        if unstable:
            warnings.append(f"{project}: tests failed before any mutant in shard {', '.join(unstable)}. Stryker counts every "
                            "mutant such a test reaches as killed, so this score is not reliable; make those tests stable")
    print()
    for w in warnings:
        print(f"- WARNING {w}")
        print(f"::warning::{w}", file=sys.stderr)
    for f in failures:
        print(f"- FAILED {f}")
    sys.exit(1 if failures else 0)


def measure(reports_dir: str) -> None:
    """Rewrites the weights table from a night's reports. A file keeps its old weight if its shard left no report."""
    table = json.loads(WEIGHTS.read_text()) if WEIGHTS.is_file() else {}
    for project in PROJECTS:
        known = source_files(project)
        fresh = {rel: weight for rel, weight in table.get(project, {}).items() if rel in known}
        for folder in sorted(pathlib.Path(reports_dir).glob(f"stryker-{project}-*")):
            reports = sorted(folder.rglob("mutation-report.json"))
            if not (folder / "shard.json").is_file() or len(reports) != 1:
                continue
            # Only the shard's own files: for the others the report lists fewer covering tests than their own shard runs.
            mine = {repo_path(project, rel): rel for rel in json.loads((folder / "shard.json").read_text())["files"]}
            for path, entry in json.loads(reports[0].read_text(encoding="utf-8-sig"))["files"].items():
                path = posixpath.normpath(path.replace("\\", "/"))
                rel = next((r for own, r in mine.items() if path.endswith("/" + own)), None)
                if rel in known:
                    tested = [m for m in entry["mutants"] if m["status"] in ("Killed", "Survived", "Timeout")]
                    runs = sum(len(m.get("coveredBy") or []) for m in tested)
                    fresh[rel] = round(len(tested) * PROJECTS[project]["mutant_seconds"] + runs * TEST_RUN_SECONDS)
        table[project] = dict(sorted(fresh.items()))
    WEIGHTS.write_text(json.dumps({p: table[p] for p in PROJECTS}, indent=2) + "\n")


if __name__ == "__main__":
    args = sys.argv[1:]
    if args == ["matrix"]:
        matrix()
    elif args == ["check"]:
        check()
    elif len(args) == 3 and args[0] == "files":
        print("\n".join(shards(args[1])[int(args[2]) - 1]))
    elif len(args) == 2 and args[0] == "score":
        score(args[1])
    elif len(args) == 2 and args[0] == "weights":
        measure(args[1])
    else:
        sys.exit(__doc__)
