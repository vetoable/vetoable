# Publication day: the owner's checklist

Nothing here has been done. The agent that prepared the release changed files only; it pushed no package, created no
repository, changed no visibility and made no tag. Work top to bottom; each block says how to check that it worked.

`OWNER` is the account or organization that will hold the public repository, `REPO` its name. Use the `vetoable-ent`
identity for every command (`GH_TOKEN=$(gh auth token --user vetoable-ent)`), never `gh auth switch`.

## 0. Decide first

| Decision | Where it lands |
|---|---|
| The version (`0.1.0`, or a prerelease such as `0.1.0-preview.1`) | the `-p:Version=` of the pack command (step 6, the `version` input); CI uses `0.1.0-preview.<run number>` until then. The three npm `package.json` files say `0.1.0-preview.1`; `@vetoable/elements` pins `@vetoable/client` to exactly that version, and `@vetoable/react` its peer `@vetoable/elements`. For another version change all five places and run `npm install` in `web/`. |
| The final public address `https://github.com/OWNER/REPO` | `VetoableRepoUrl` in `src/Directory.Build.props` (one line: packages, SBOM namespace), `repository`, `homepage` and `bugs` in the three `web/packages/*/package.json`, `SECURITY.md`, `docs/supply-chain.md`, the two analyzer help links, the `git clone` line of the README's "Try it" (`.github/scripts/check-readme-try-it.py` and `DocsTests` fail until it equals `VetoableRepoUrl`) |
| The icon | `src/icon.png` is a placeholder (a white check on dark blue, 128 x 128). Replace the file; nothing else changes |
| The release notes' upgrade line | one line, written from a real test run: `Tables upgrade tested from schema version N-1 (Vetoable 0.x) on SQLite, PostgreSQL and SQL Server.` N-1 is the version the previous release wrote; the matrix test `SchemaUpgradeOnEveryProvider` is that test ([ADR 0025](../adr/0025-vetoable-upgrades-its-own-tables.md)). A release that bumps the schema without it does not ship |
| The release notes' person-id line | one line: `A person's id is now the sub claim, else the name-identifier claim, else the user name, the same on every path. For Identity and cookie apps that is the name identifier, not the user name: Vetoable:Approvers and Auditors must hold those ids, and a development database with suggestions made under the old id should be recreated.` |
| Whether npm uses provenance | add `"provenance": true` to `publishConfig` (needs a public repo and `id-token: write`) |

## 0a. Free the address, if the private repository already holds it

Skip this when `OWNER/REPO` is a name nothing uses. When the private working repository already sits at the final
address, move it out of the way first: step 1 cannot create a repository where one exists, and making the old one public
would publish its whole history.

```bash
set -euo pipefail
export GH_TOKEN=$(gh auth token --user vetoable-ent)

# 1. Nothing may be running or waiting on the old repository.
gh run list -R OWNER/REPO --status in_progress --json databaseId --jq length     # 0
gh pr list  -R OWNER/REPO --json number --jq length                              # 0

# 2. Take the self-hosted runner off it now, so nothing on this machine is tied to the address that becomes public.
#    On the Mac first: ./config.sh remove --token <token> in the runner folder. Then, if it is still listed:
gh api repos/OWNER/REPO/actions/runners --jq '.runners[] | {id, name}'
gh api -X DELETE repos/OWNER/REPO/actions/runners/RUNNER_ID
gh variable delete RUNS_ON -R OWNER/REPO

# 3. Rename. It stays private; only the name changes.
gh repo rename REPO-private-archive -R OWNER/REPO --yes
gh repo view OWNER/REPO-private-archive --json visibility,name
```

Check: the last command says `PRIVATE`. GitHub redirects the old address to the renamed repository only until step 1
creates a new repository there, so point every local clone at the new name before step 1, or a later `git push` from an
old clone lands in the public repository:

```bash
git -C ~/vetoable remote set-url origin https://github.com/OWNER/REPO-private-archive.git
git -C ~/vetoable remote -v
```

Do the same in every other working copy on the machine, then remove the copies nobody needs. Keep the archive private
for good: it is the only place the history lives. Do not delete it on publication day.

## 1. The public repository from one squashed commit

The new repository gets no history: one commit holding exactly the tree of `main`. `git archive` copies the tracked files
only, so no old object, branch, tag, stash or local config can follow. Do this from a clean machine folder, with the
`main` that holds the last release-prep merge.

```bash
set -euo pipefail
export GH_TOKEN=$(gh auth token --user vetoable-ent)
SRC=~/vetoable                       # any clone of the private repository, up to date
WORK=$(mktemp -d)                    # a scratch folder, removed at the end

git -C "$SRC" fetch origin
git -C "$SRC" archive --format=tar origin/main | (mkdir "$WORK/tree" && tar -x -C "$WORK/tree")

# Edit the public address now (step 0), in $WORK/tree, then:
cd "$WORK/tree"
git init -b main
git config user.name  "vetoable-ent"
git config user.email "366738872+vetoable-ent@users.noreply.github.com"
git add -A
git commit -m "Vetoable 0.1"        # no Co-Authored-By, no generated-by lines

# Scan this one tree before anything leaves the machine (see "Scan" below), then:
gh repo create OWNER/REPO --private --source . --remote origin --description "Change control for AI agents in .NET apps"
git push -u origin main              # still private
```

Check: `git log --oneline` shows one commit; `git count-objects -v` is small; `gh repo view OWNER/REPO --json visibility`
says `PRIVATE`. The repository stays private until step 5, because the ruleset, the secret scanning and the first CI
run are easier to check before anyone can see it.

Scan (the same commands the dry run used; each must print nothing, or only what you accept):

```bash
git grep -nIE '/Users/|C:\\\\|/home/[a-z]'                                  # machine paths
git grep -nIE 'BEGIN [A-Z ]*PRIVATE KEY|gh[pousr]_[A-Za-z0-9]{36}|github_pat_|AKIA[0-9A-Z]{16}|sk-ant-|xox[baprs]-|oy2[a-z0-9]{43}'
git grep -nIiE '[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[a-z]{2,}'                # e-mail addresses
# search for the names of any employer or client; the list of words is kept outside the repository
git grep -nIP '[\x{0400}-\x{04FF}]'                                          # Cyrillic
```

## 2. The ruleset on main

`docs/release/main-ruleset.json` is the whole rule: a pull request is required, the only required check is `ci-ok`, no
force-push (`non_fast_forward`), no deletion. Nobody bypasses it, the owner included. Create it after the first CI run
(the push to `main` produces a `ci-ok` check), and before you merge anything else.

```bash
gh api -X POST repos/OWNER/REPO/rulesets --input docs/release/main-ruleset.json
gh api repos/OWNER/REPO/rulesets --jq '.[] | {name, enforcement}'
```

Check: open a throwaway PR; the merge button waits for `ci-ok`, and `git push --force origin main` is refused. Zero required
reviews is deliberate for a one-person project; raise `required_approving_review_count` when a second maintainer joins.

## 3. Security settings

```bash
# private vulnerability reporting (SECURITY.md points at it)
gh api -X PUT repos/OWNER/REPO/private-vulnerability-reporting

# secret scanning and push protection
gh api -X PATCH repos/OWNER/REPO --input - <<'JSON'
{ "security_and_analysis": {
    "secret_scanning":                 { "status": "enabled" },
    "secret_scanning_push_protection": { "status": "enabled" } } }
JSON

gh api repos/OWNER/REPO --jq '.security_and_analysis'
gh api repos/OWNER/REPO/private-vulnerability-reporting --jq .enabled
```

On a private repository both secret features need GitHub Advanced Security; if the PATCH is refused, do it right after
step 5. Also switch on Dependabot alerts and security updates (Settings, Code security).

## 4. Without the self-hosted runner

The new repository has no `RUNS_ON` variable and no runner. Its workflows no longer read one: steps 1 to 3 are done
(pull request "CI: GitHub-hosted runners only"), and they stay here as the record of what that change is. In the old
repository nothing has to be removed for this.

1. Done: in `ci.yml` and `mutation.yml` every `runs-on` is the plain label `ubuntu-latest` (it was an expression that
   read the `RUNS_ON` variable). The `scorecard.yml` job already said `ubuntu-latest`.
2. Done: `.github/actions/runner-env/action.yml` has only the `PATH` step; its self-hosted block is deleted.
3. Done: `ci.yml` has no `runner.environment == 'self-hosted'` branch (SQL timeout, xUnit threads, E2E workers, the
   Docker cache prune).
4. Old repository: if step 0a renamed it, its runner and `RUNS_ON` are already gone. Otherwise, when you stop using
   it: on the Mac, `./config.sh remove --token <token>` in the runner folder, then `gh variable delete RUNS_ON` on it.
   Keep it private; never register a self-hosted runner on the public repository.

Check: a pull request shows every job on `ubuntu-latest` (and `windows`, which runs on a pull request once the repo is public).

## 5. Make the repository public

Attestation and scorecard exist only on a public repository (`github.event.repository.private == false` gates them), and an
attestation names the exact bytes it was built for. A package rebuilt later has different bytes, so the attested build must
come first and be the one you push. That is why the repository goes public before anything is pushed to nuget.org or npm.

Before you do it: steps 1 to 4 are done, the ruleset is active, and no self-hosted runner is registered anywhere on the new
repository. **Never register a self-hosted runner on the public repository**: a pull request from a fork would run its code
on the owner's Mac. Public repositories use GitHub-hosted runners only.

Settings, General, Danger zone, Change visibility, Public. Then:

- re-run step 3 if anything was refused while private; open the Security tab and see "Report a vulnerability";
- `gh workflow run scorecard.yml --repo OWNER/REPO --ref main` (it also starts on its own schedule).

## 6. The attested build, with the final version

`workflow_dispatch` of `ci.yml` has a `version` input; the `pack` job uses it (empty keeps `0.1.0-preview.<run number>`).

```bash
gh workflow run ci.yml --repo OWNER/REPO --ref main -f version=<version>
gh run list --repo OWNER/REPO --workflow ci.yml --limit 3          # note the run id
gh run watch <run id> --repo OWNER/REPO --exit-status
mkdir -p release && gh run download <run id> --repo OWNER/REPO --name packages --dir release
gh attestation verify release/Vetoable.Core.<version>.nupkg --repo OWNER/REPO       # every .nupkg
python3 -I .github/scripts/check-package-contents.py release
```

Packages are made only by `dotnet pack` (this workflow). Do not pack with Visual Studio or `msbuild -t:Pack`: it does not set
the deterministic CI settings, and its bytes would not be the attested ones. Check: every job of the run is green, the "Attest
build provenance" step ran, and `gh attestation verify` passes for each file (`docs/supply-chain.md`).

## 7. Push exactly those files

```bash
# NuGet (an API key scoped to the Vetoable.* ids; the very first push creates them, so the key needs "push new packages")
# Pushing a .nupkg also pushes the .snupkg beside it, so the symbol packages need no loop of their own.
for p in release/*.nupkg; do dotnet nuget push "$p" --source https://api.nuget.org/v3/index.json --api-key "$NUGET_API_KEY"; done

# npm (scope @vetoable must exist: npmjs.com, Add organization; 2FA on)
cd web && npm ci && npm run build && python3 -I ../.github/scripts/check-npm-packages.py
npm publish --workspace packages/client   --access public --tag preview
npm publish --workspace packages/elements --access public --tag preview
npm publish --workspace packages/react    --access public --tag preview
```

The version is a prerelease (`0.1.0-preview.1`), and npm 11 refuses to publish one without a tag: `You must specify a tag
using --tag when publishing a prerelease version.` (older npm versions put it under `latest` without asking). `--tag preview`
names the dist-tag: `npm install @vetoable/client@preview` gets the newest preview, and the tag says what the version is,
the same word as in the NuGet version. When a release without a suffix is published, drop `--tag`; it goes to `latest`.

Order for npm: `client` first (`elements` depends on it), then `elements`, then `react` (peer dependency). Reserve the ids
and the scope early. The npm tarballs are built here from the same commit; to attest them too, add `provenance` (step 0).
Check: `npm view @vetoable/client dist-tags` shows `preview: '0.1.0-preview.1'` (the same for the other two packages; look at
what `latest` says too, and whether a plain `npm install @vetoable/client` resolves, before telling anyone to use it),
`dotnet tool install -g Vetoable.Cli --version <version>`.

## 7a. Reserve the `Vetoable` package id prefix on nuget.org

**The owner does this, signed in to the nuget.org account that owns the packages. No agent and no workflow can do it.**

Why: people trust an id that starts with `Vetoable.`. Until the prefix is reserved, anyone may publish a package under such
an id: the name of the next adapter, or of a later add-on, before we do. An app that installs it by name gets somebody
else's code (dependency confusion). With the reservation only the owner's account can publish under the prefix, and the
packages show the reserved-prefix mark.

What it is not: a protection of the libraries' internals. The assemblies are not strong-named, so an `InternalsVisibleTo`
name (`Vetoable.Core.Tests` and the others) can be taken by any assembly built with that name, with or without a package on
nuget.org. Internal means "not API", not "secret".

1. On the day of step 7, open nuget.org's documentation page "Package ID prefix reservation" and read the channel and the
   criteria as they are **that day** (when this was written: an e-mail to `account@nuget.org`; check it, do not trust this
   line).
2. Ask for both `Vetoable` (the bare id) and `Vetoable.*` (everything under it), for the owner account. Say what the
   criteria ask for: the packages of step 7, the project's domain `vetoable.dev`, and the GitHub organisation that holds
   the repository. Do not ask for the prefix to be made public: that would let other accounts publish under it.
3. The NuGet team decides and answers by e-mail; it can take days. Until then, look once a day: search nuget.org for
   `Vetoable` and see that every id that starts with `Vetoable.` is one of ours.
4. If the request is refused or takes long: publish a placeholder package (unlisted, with a README that says what it will
   be) under each id we plan to use and have not published yet, the next adapter's first. Planned package ids, not test
   assembly names.

Check: each package page shows the reserved-prefix mark next to its id.

## 7c. Flip the status blocks

Three files say that nothing is published yet, each in one block between `<!-- release-status:start ... -->` and
`<!-- release-status:end -->`. Nothing else in the repository says it (`DocsTests.Nothing_claims_publication_outside_the_status_blocks`
checks that, and that the text below is what this step holds). After the push of step 7 has been checked, and not before,
replace what is between the two marker lines of each file with exactly this (keep the marker lines), in one pull request:

`README.md`:

```markdown
**Status:** version 0.1.0-preview.1, a preview — not for production yet. The packages are on nuget.org; while Vetoable is in
preview every install command needs `--prerelease`: `dotnet add package Vetoable.EntityFrameworkCore --prerelease`,
`dotnet add package Vetoable.AspNetCore --prerelease`, `dotnet tool install --global Vetoable.Cli --prerelease`.
.NET Framework 4.8 with Entity Framework 6: planned next after this release (Entity Framework 6 on modern .NET first, then
.NET Framework 4.8).
```

`llms.txt`:

```text
Status: version 0.1.0-preview.1, a preview, not for production yet. The packages are on nuget.org; install with `dotnet add package Vetoable.EntityFrameworkCore --prerelease`, `dotnet add package Vetoable.AspNetCore --prerelease` and `dotnet tool install --global Vetoable.Cli --prerelease`. .NET Framework 4.8 with Entity Framework 6: planned next after this release (Entity Framework 6 on modern .NET first, then .NET Framework 4.8).
```

`docs/limits.md`:

```markdown
- .NET Framework 4.8 with Entity Framework 6: planned next after this release (Entity Framework 6 on modern .NET first, then .NET Framework 4.8). If you need it, write to us (hello@vetoable.dev); that is how it gets prioritised.
```

If the version you pushed is not `0.1.0-preview.1`, write that version in the two status lines instead. Check:
`git grep -n "not on nuget.org yet\|v0.1 in development\|EF6 are not supported yet" -- README.md llms.txt docs` prints nothing, and `dotnet test tests/Vetoable.AspNetCore.Tests --filter DocsTests` passes.

## 7b. Tag

Create the tag and release for the version you pushed (`git tag -s v<version>`, on the commit the attested run built); the tag
was deliberately not made earlier.

## Known gaps found on hosted runners

- Linux: `Vetoable.Cli.Tests` takes about 16 minutes on a hosted runner (13 tests, most of it in `dotnet` child processes).

## 8. OpenSSF Best Practices badge

Register the project at <https://www.bestpractices.dev> with the GitHub login; the answers are drafted in
`docs/openssf-best-practices.md`. It needs the public repository, so after step 5. Put the badge into the README when the
form says "passing".

## Dry run of step 1 (done on the preparation branch)

Ran the same `git archive` and `git init` in a scratch folder against the tip of the release-prep branch. The one commit
holds every tracked file; the scan results are in the pull request description.
