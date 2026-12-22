"""The SQLite copies of the matrix tests must stay copies.

tests/Vetoable.EntityFrameworkCore.Tests/OnSqlite/<name>.cs holds the SQLite cases of tests/Vetoable.Matrix.Tests/<name>.cs,
so the nightly mutation run (which cannot start the matrix's containers) runs them too. A copy may leave out the server-only
tests, but every line it keeps must appear in the matrix file, in the same order. Blank lines, comments, the namespace, the
extra using and the collection name are ignored. Changing a kept test in one file without the other fails this check.

Usage: python3 -I .github/scripts/check-sqlite-copies.py [repo root]
"""
import pathlib
import sys

root = pathlib.Path(sys.argv[1] if len(sys.argv) > 1 else ".")
copies_dir = root / "tests/Vetoable.EntityFrameworkCore.Tests/OnSqlite"
matrix_dir = root / "tests/Vetoable.Matrix.Tests"


def kept(text: str) -> list[str]:
    out = []
    for line in text.splitlines():
        s = line.strip()
        if not s or s.startswith("//") or s.startswith("namespace ") or s == "using Vetoable.EntityFrameworkCore.Tests;":
            continue
        out.append(s.replace('[Collection("sqlite-db")]', '[Collection("db")]'))
    return out


failures = 0
copies = sorted(p for p in copies_dir.glob("*.cs") if p.name != "Databases.cs")  # Databases.cs is the SQLite-only fixture
if not copies:
    sys.exit(f"no copies found in {copies_dir}")
for copy in copies:
    source = matrix_dir / copy.name
    if not source.exists():
        print(f"{copy.name}: no {source.relative_to(root)}")
        failures += 1
        continue
    matrix, lines = kept(source.read_text(encoding="utf-8")), kept(copy.read_text(encoding="utf-8"))
    at = 0
    for line in lines:
        try:
            at = matrix.index(line, at) + 1
        except ValueError:
            print(f"{copy.name}: not in {source.name} (in order): {line}")
            failures += 1
            break
sys.exit(1 if failures else 0)
