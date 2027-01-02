"""The nightly mutation run (.github/workflows/mutation.yml), split into jobs that each finish inside their time limit.

One Stryker job for all of Vetoable.Core or Vetoable.EntityFrameworkCore ran past three hours on a GitHub-hosted runner and
was cancelled, so no score came out. Here each project's source files are dealt into a fixed number of shards; one job mutates
one shard (Stryker --mutate <file> ...), and the last job adds the shards' reports up into the project's score and compares
it with the project's break score. Every mutant of every file is tested every night: nothing is sampled or carried over.

The shards are computed from the files on disk, heaviest first into the lightest shard, so a new file is in exactly one
shard without anyone listing it. "check" proves that for the working tree; "score" proves it for what the jobs actually ran
(each job records its file list next to its report) and fails if a shard's report is missing.

A score counts only if every shard ran every test. Two things broke that without failing anything (night of 2027-01-01, and
unnoticed on earlier nights): Stryker's project analysis dropped a whole test project now and then and went on without its
tests, so their mutants came out as "no coverage"; and Stryker goes on when tests fail before any mutant. "run" stops such an
attempt at once and starts the shard again; a shard that never gets a clean start leaves no score, and "score" then says
UNRELIABLE (rerun the night) instead of comparing a wrong number with the break score.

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
  python3 -I .github/scripts/mutation-shards.py run <project> <shard> <dotnet-stryker>
                                                                           mutate that shard; exit 1 if it never started clean
  python3 -I .github/scripts/mutation-shards.py score <reports dir>        add up the reports; exit 1 below the break score,
                                                                           exit 2 if the only trouble is an unreliable shard
  python3 -I .github/scripts/mutation-shards.py weights <reports dir>      rewrite tests/mutation-weights.json from reports
"""
import json
import os
import pathlib
import posixpath
import re
import shutil
import signal
import subprocess
import sys

ROOT = pathlib.Path(".")
WEIGHTS = ROOT / "tests" / "mutation-weights.json"
# Measured on GitHub-hosted runners (run 51750067550): about 20 ms for one run of one test, and per mutant the time in the
# project's "mutant_seconds" (more test projects to start, more seconds). SETUP_MINUTES: build, first test run, coverage.
TEST_RUN_SECONDS = 0.02
SETUP_MINUTES = 7
# How many times "run" starts a shard before it gives up. An attempt is thrown away within its first minutes (before any
# mutant is tested), so a second and third one cost little.
ATTEMPTS = 3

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


def stryker_once(args: list[str], cwd: pathlib.Path, test_projects: int) -> tuple:
    """
    One Stryker process: its exit code, why its result cannot count (None if it can), and the number of tests it found.
    Stopped as soon as its own output shows that it dropped a test project or that tests fail before any mutant.

    Stryker runs at debug verbosity only for one message, "Initial test run output": the names and messages of the tests that
    failed, which it does not print otherwise. The other debug lines (one or more for every mutant) are not passed on.
    """
    proc = subprocess.Popen(args, cwd=cwd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors="replace",
                            start_new_session=True)  # its own process group: stopping it stops its builds and test hosts too
    head = re.compile(r"^\[\d\d:\d\d:\d\d (\w{3})\] (.*)")
    reason, tests, projects = None, None, None
    initial_output: list[str] = []
    shown = capturing = False
    assert proc.stdout is not None
    for line in proc.stdout:
        line = line.rstrip("\n")
        record = head.match(line)
        if record:
            level, message = record.groups()
            capturing = level == "DBG" and message.startswith("Initial test run output")
            if capturing:
                initial_output = []
            shown = level != "DBG"
        if capturing:
            initial_output.append(line)
        # A reporter's lines carry no level: they begin with a colour code or a status name.
        if shown or (not record and (line.startswith("\x1b") or re.match(r"(Killed|Survived|Timeout|Errors):", line))):
            print(line, flush=True)
        if not record:
            continue
        if built := re.search(r"Building test project .* \(\d+/(\d+)\)$", message):
            projects = int(built.group(1))
            if projects != test_projects:
                reason = (f"Stryker's project analysis kept {projects} of the {test_projects} test projects, so the tests of "
                          "the others would not run")
        elif found := re.match(r"Number of tests found: (\d+)", message):
            tests = int(found.group(1))
        elif failing := re.match(r"(\d+) tests are failing", message):
            reason = f"{failing.group(1)} tests failed before any mutant:\n" + "\n".join(initial_output)[:8000]
        if reason:
            os.killpg(proc.pid, signal.SIGTERM)
            try:
                proc.wait(timeout=60)
            except subprocess.TimeoutExpired:
                os.killpg(proc.pid, signal.SIGKILL)
            break
    proc.stdout.close()
    code = proc.wait()
    if reason is None and code == 0 and (tests is None or projects is None):
        reason = "Stryker's output did not say how many test projects it built and how many tests it found (new wording?)"
    return code, reason, tests


def run(project: str, number: int, stryker: str) -> None:
    """
    Mutates one shard with Stryker, in the project's own test project folder, and writes StrykerOutput/shard.json next to the
    report: the shard's files (so "score" can prove no file was left out), the number of tests, and what went wrong at a start.
    """
    cfg = PROJECTS[project]
    files = shards(project)[number - 1]
    if not files:  # without a file list Stryker would mutate the whole project and call it this shard
        sys.exit(f"no files for {project} shard {number}")
    test_projects = [cfg["tests"], *cfg["more"]]
    # Restore first, one project after another. Stryker analyses the test projects in parallel; on a tree that was never
    # restored every analysis fails, is repeated with a restore ("simulated build failed. Trying again with a nuget
    # restore"), and those parallel restores of the same referenced projects now and then fail for one test project.
    # Stryker then goes on without that project. On a restored tree the first analysis succeeds.
    for name in test_projects:
        subprocess.run(["dotnet", "restore", str(ROOT / "tests" / name / f"{name}.csproj")], check=True)
    folder = ROOT / "tests" / cfg["tests"]
    out = folder / "StrykerOutput"
    args = [stryker, "--project", f"{project}.csproj", "--test-project", f"{cfg['tests']}.csproj"]
    for name in cfg["more"]:
        args += ["--test-project", f"../{name}/{name}.csproj"]
    for rel in files:
        args += ["--mutate", rel]
    # No --break-at: a shard's score is not the project's. "score" compares the project's score with its break score.
    args += ["--config-file", "../stryker-config.yaml", "--reporter", "html", "--reporter", "json", "--reporter", "progress",
             "--verbosity", "debug"]
    discarded: list[str] = []
    code, reason, tests = 1, None, None
    for attempt in range(1, ATTEMPTS + 1):
        shutil.rmtree(out, ignore_errors=True)  # a stopped attempt's half-written output is not this shard's report
        out.mkdir(parents=True)
        code, reason, tests = stryker_once(args, folder, len(test_projects))
        if reason is None:
            break
        discarded.append(reason)
        first_line = reason.splitlines()[0]
        print(f"::warning::{project} shard {number}: attempt {attempt} of {ATTEMPTS} does not count: {first_line}", flush=True)
        print(reason, flush=True)
    out.mkdir(parents=True, exist_ok=True)
    (out / "shard.json").write_text(json.dumps(
        {"files": files, "tests": tests, "discarded": discarded, "unreliable": reason}, indent=2) + "\n")
    sys.exit(1 if reason else code)


def score(reports_dir: str) -> None:
    """Reads <reports dir>/stryker-<project>-<shard>/{shard.json, **/mutation-report.json} and prints a Markdown summary."""
    failures = []
    warnings = []
    unreliable = []
    print("| project | mutants tested | killed | timeout | survived | no coverage | score | break |")
    print("|---|---:|---:|---:|---:|---:|---:|---:|")
    for project, cfg in PROJECTS.items():
        ran: list[list[str]] = []
        counts: dict[str, int] = {}
        complete = True
        unstable: list[str] = []
        tests_run: dict[int, int] = {}
        everything = {repo_path(project, rel) for rel in source_files(project)}
        for number in range(1, cfg["shards"] + 1):
            folder = pathlib.Path(reports_dir) / f"stryker-{project}-{number}"
            reports = sorted(folder.rglob("mutation-report.json"))
            if not (folder / "shard.json").is_file():
                failures.append(f"{project}: shard {number}/{cfg['shards']} left no report (failed, timed out or cancelled)")
                complete = False
                continue
            shard = json.loads((folder / "shard.json").read_text())
            mine = shard["files"]
            for attempt, why in enumerate(shard.get("discarded") or [], start=1):
                if attempt < ATTEMPTS or not shard.get("unreliable"):  # the last one of a shard that gave up is reported below
                    warnings.append(f"{project}: shard {number}/{cfg['shards']} was started again, attempt {attempt} did not "
                                    f"count: {why}")
            if shard.get("unreliable"):  # "run" gave up: no attempt started clean, so there is no report to count
                unstable.append(f"shard {number}/{cfg['shards']}: {shard['unreliable']}")
                ran.append(mine)
                continue
            if len(reports) != 1:
                failures.append(f"{project}: shard {number}/{cfg['shards']} left no report (failed, timed out or cancelled)")
                complete = False
                continue
            ran.append(mine)
            report = json.loads(reports[0].read_text(encoding="utf-8-sig"))
            # Every test Stryker found is in the report, whether it reaches a mutant or not: the same number in every shard.
            tests_run[number] = sum(len(entry["tests"]) for entry in (report.get("testFiles") or {}).values())
            if shard.get("failingAtStart"):  # a report of a night before "run" existed: Stryker went on with failing tests
                unstable.append(f"shard {number}/{cfg['shards']}: {shard['failingAtStart']} tests failed before any mutant")
                continue
            # A report names every file of the project; the ones outside the shard are there as Ignored ("Removed by mutate
            # filter"). Count only the shard's own files, and refuse a report where one of them was filtered out after all.
            wanted = {repo_path(project, rel) for rel in mine}
            for path, entry in report["files"].items():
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
        # A shard that ran fewer tests than another lost a test project: its uncovered mutants are not uncovered.
        most = max(tests_run.values(), default=0)
        unstable += [f"shard {number}/{cfg['shards']}: ran {count} tests where other shards ran {most} (a test project was "
                     "left out)" for number, count in sorted(tests_run.items()) if count != most]
        shown = "unreliable" if unstable else f"{percent:.2f}" if complete else "incomplete"
        print(f"| {project} | {valid - uncovered} | {killed} | {timeout} | {survived} | {uncovered} | {shown} | {cfg['break']} |")
        if complete and not unstable and percent < cfg["break"]:
            failures.append(f"{project}: score {percent:.2f} is below the break score {cfg['break']}")
        unreliable += [f"{project}: {u}" for u in unstable]
    print()
    for w in warnings:
        print(f"- WARNING {w.splitlines()[0]}")
        print(f"::warning::{w.splitlines()[0]}", file=sys.stderr)
    # Not a verdict on the tests' strength: the numbers of that project are wrong or missing. Rerun the night; if the same
    # tests fail again before any mutant, they are named here and in the shard's log.
    for u in unreliable:
        print(f"- UNRELIABLE, rerun: {u.splitlines()[0]}")
        for more in u.splitlines()[1:]:
            print(f"  {more}")
        print(f"::error::UNRELIABLE, rerun: {u.splitlines()[0]}", file=sys.stderr)
    for f in failures:
        print(f"- FAILED {f}")
    sys.exit(1 if failures else 2 if unreliable else 0)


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
    elif len(args) == 4 and args[0] == "run":
        run(args[1], int(args[2]), args[3])
    elif len(args) == 2 and args[0] == "score":
        score(args[1])
    elif len(args) == 2 and args[0] == "weights":
        measure(args[1])
    else:
        sys.exit(__doc__)
