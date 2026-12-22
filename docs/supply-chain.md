# Supply chain: how to trust a Vetoable package

What we do, what you can check, and what we have not done yet. Everything here is build and CI configuration; none of it
changes what the library does.

## What every package carries

| Evidence | Where | How you check it |
|---|---|---|
| **SBOM** (SPDX 2.2, from `Microsoft.Sbom.Targets`) | inside every `.nupkg`: `_manifest/spdx_2.2/manifest.spdx.json` (+ `.sha256`) | `unzip -p Vetoable.Core.<version>.nupkg _manifest/spdx_2.2/manifest.spdx.json` |
| **Only expected files** | CI step `.github/scripts/check-package-contents.py` on every pack | it fails the build on a file that is not on the allow-list, a `.pdb`, a test file, a key, a secret-looking string or a machine path (`/Users/...`, `/home/...`, `C:\Users\...`) |
| **Reproducible paths** | CI builds with `ContinuousIntegrationBuild=true`: source paths inside the DLLs are `/_/...` | same check |
| **Build provenance** (a signed attestation: which repository, commit and workflow run built this file) | **Not yet: after the repo is public.** GitHub attestation store, for the `.nupkg` files of a manual (`workflow_dispatch`) run of `ci.yml`'s `pack` job | see below |
| **Repository signature** | **Not yet: after the first nuget.org release.** Added by nuget.org when a package is published there | `dotnet nuget verify` (see below) |
| **Lower bounds kept** | the same CI step compares every nuspec dependency with the minimums in `src/Directory.Packages.props` | it fails if a package's dependency differs from the published lower bound |

Allowed content per package: `lib/net10.0/<id>.dll`, `README.md`, the nuspec, the SBOM, and the NuGet bookkeeping files. Extra
paths are listed in the script: the analyzer DLL in `Vetoable.EntityFrameworkCore` (`analyzers/dotnet/cs`), the static web
assets and `.props` files in `Vetoable.Blazor`, and the tool files of `Vetoable.Cli`. The windows' JavaScript bundle of
`Vetoable.AspNetCore` is embedded in its DLL. To allow a new path, change the script in the same pull request and say why.

## Verify the build provenance (not yet available: needs a public repository)

Needs the [GitHub CLI](https://cli.github.com/). GitHub offers attestations on a private repository only with Enterprise, so
the `pack` job attests only when the repository is public, and only on a manual run. Until then there is nothing to verify.

What it will verify: **the CI artifact**, the exact file `pack` built and uploaded (artifact `packages`), before nuget.org signs
it. nuget.org adds its own signature (`.signature.p7s`) to the file, which changes its hash, so a copy downloaded from nuget.org
will **not** match the attestation. Do not expect `gh attestation verify` to pass on such a copy.

```bash
# the file from the CI artifact:
gh attestation verify Vetoable.Core.0.1.0.nupkg --repo vetoable/vetoable
# add --signer-workflow vetoable/vetoable/.github/workflows/ci.yml to require that exact workflow
```

A pass means: this exact file (by its SHA-256) was built from this repository by its CI workflow, and the statement is signed
through Sigstore with GitHub's identity. It does not mean the code is free of bugs, only that nobody swapped the file after the
build.

A future release workflow must attest the very file it pushes to nuget.org (attest, then push that same file), and say in the
release notes which workflow run built it. Until such a workflow exists, no release is linked to an attestation.

## What nuget.org's repository signature gives (after the first nuget.org release)

When a package is pushed to nuget.org, nuget.org countersigns it (a *repository signature*). That proves the file is the one
nuget.org holds and that it has not changed since. It says nothing about who wrote it. Check it with:

```bash
dotnet nuget verify Vetoable.Core.0.1.0.nupkg
```

(`dotnet nuget verify` needs a recent SDK; it trusts nuget.org's certificate on its own.) To pin the repository signer in a
consumer, use the `<trustedSigners>` section of `nuget.config`.

## Author signing: a later decision

NuGet *author signing* proves who published a package, using a code-signing certificate from a certificate authority. That
certificate costs money every year and needs an identity check, so **we do not sign packages as an author yet**. Until then the
build provenance above is the link between a package and its source. If we add author signing, the check script already allows
the `.signature.p7s` entry, and this page will say so and give the certificate fingerprint.

## SBOM details

`Microsoft.Sbom.Targets` runs during `dotnet pack` (see `src/Directory.Build.props` and `.targets`). The SBOM lists the package's files with
hashes, and the packages it was built against. `Microsoft.Sbom.Targets` is a build-only tool (`PrivateAssets=all`, never a
dependency in the nuspec; the check fails if it becomes one), yet it appears in the SBOM as a build-time package. It is written for the package, not for the sample apps. The package's
dependencies are also in the `.nuspec` as usual.

## For maintainers

- `ci.yml` job `pack` runs the content check and, when the repository is public, the attestation. Job permissions there:
  `contents: read`, `id-token: write`, `attestations: write`; everywhere else only `contents: read`.
- Third-party actions are pinned by full commit SHA with the version in a comment; Dependabot (`.github/dependabot.yml`) moves
  both together.
- `.github/workflows/scorecard.yml` runs OpenSSF Scorecard weekly; it does nothing while the repository is private.
- Job `newest-microsoft` builds and tests against the newest stable `Microsoft.Extensions.AI` and `Microsoft.Agents.AI`, while
  the published lower bounds stay as in `src/Directory.Packages.props`.
