# OpenSSF Best Practices badge (passing level): draft answers

For the owner: registering the project on <https://www.bestpractices.dev> needs a GitHub login and a public repository, so it is
not done. Paste the answers below into the form. Status: **Met** (evidence in the repo), **Gap** (not true yet), **N/A**.
Criteria names follow the "passing" level of the OpenSSF Best Practices Badge; check the wording against the live form, which can
change.

## Basics

| Criterion | Status | Draft answer and evidence |
|---|---|---|
| description_good | Met | README.md, first section: what Vetoable is (change control for AI agents) and how it works. |
| interact | Met (once public) | GitHub issues and pull requests; CONTRIBUTING.md describes how to contribute. |
| contribution | Met | CONTRIBUTING.md. |
| contribution_requirements | Met | CONTRIBUTING.md: tests with every change, commit message format, ADRs for promises. |
| floss_license, floss_license_osi | Met | MIT, `LICENSE` (OSI approved). |
| license_location | Met | `LICENSE` at the repository root; packages declare `MIT` in the nuspec. |
| documentation_basics | Met | README.md, `docs/` (glossary, limits, reference, architecture). |
| documentation_interface | Met | `docs/reference`, `openapi/` (HTTP API contract), `schema/` (vetoable.json), ADR 0015. |
| sites_https | Met | github.com and nuget.org are HTTPS. |
| discussion | Met (once public) | GitHub issues and pull requests (searchable, URL-addressable, no required proprietary software beyond a GitHub account). |
| english | Met | All documentation is in English; issues are accepted in English. |
| maintained | Gap until public | The project is actively developed (see the commit history), but "maintained" is judged by public activity. |

## Change control

| Criterion | Status | Draft answer and evidence |
|---|---|---|
| repo_public | Gap (owner step) | The repository is private today. Make it public first. |
| repo_track | Met | Git on GitHub. |
| repo_interim | Met | All work goes through branches and pull requests; main is merged from reviewed PRs. |
| repo_distributed | Met | Git. |
| version_unique | Met | Packages get a unique version per build (`0.1.0-preview.<run number>`); releases will be tagged. |
| version_semver | Gap | Intended: SemVer. Not stated in a document yet; add a sentence to README or a RELEASING note. |
| version_tags | Gap | No release tags yet (no release has been published). |
| release_notes | Gap | There is no CHANGELOG or release notes file yet. Needed before the first release. |
| release_notes_vulns | N/A until a vulnerability is fixed | Release notes will name the CVE for every fixed publicly known vulnerability. |

## Reporting

| Criterion | Status | Draft answer and evidence |
|---|---|---|
| report_process | Met (once public) | GitHub issues; `SECURITY.md`. |
| report_tracker | Met | GitHub issues. |
| report_responses | Gap until public | We answer within 5 working days (`SECURITY.md`); needs a record of answered reports. |
| enhancement_responses | Gap until public | Same. |
| report_archive | Met | GitHub issues are public and searchable. |
| vulnerability_report_process | Met | `SECURITY.md`. |
| vulnerability_report_private | Gap until enabled | `SECURITY.md` points to GitHub private vulnerability reporting. **Owner step:** enable it in Settings -> Code security (the API shows it is not available while the repository is private). |
| vulnerability_report_response | Met | `SECURITY.md`: an answer within 5 working days (the criterion asks for at most 14 days). |

## Quality

| Criterion | Status | Draft answer and evidence |
|---|---|---|
| build | Met | `dotnet build Vetoable.slnx`; CI workflow `ci.yml`. |
| build_common_tools | Met | .NET SDK, MSBuild, npm. |
| build_floss_tools | Met | All build tools are free software (.NET SDK is MIT licensed). |
| test | Met | xUnit, Vitest, Playwright; run by `ci.yml` on every pull request. |
| test_invocation | Met | `dotnet test` (CONTRIBUTING.md). |
| test_most | Met | A line coverage gate of 90% in CI (`ci.yml`, "Coverage threshold"), 80% for the web packages. |
| test_continuous_integration | Met | `ci.yml` runs on every pull request and push to main; `ci-ok` is the one required check. |
| test_policy | Met | CONTRIBUTING.md: every change comes with tests. |
| tests_are_added | Met | Same policy, followed by the PR history. |
| tests_documented_added | Met | CONTRIBUTING.md. |
| warnings | Met | The compiler and the project's own Roslyn analyzers (VET010, VET011) run in the build; nullable reference types are enabled everywhere. |
| warnings_fixed | Gap | Warnings are not treated as errors (`TreatWarningsAsErrors` is not set); some test warnings remain. Decide whether to turn it on for `src/`. |
| warnings_strict | Gap | Same. It is a "suggested" criterion, not required. |

## Security

| Criterion | Status | Draft answer and evidence |
|---|---|---|
| know_secure_design | Met | ADRs record the threat model and the rules (R1-R10, ADR 0003, 0012, 0018); written by the maintainer, who designs for least privilege and fail-closed. Name the people on the form. |
| know_common_errors | Gap | The maintainers should list the common vulnerability classes they know (injection, access control...) on the form; the repo has the tests, but not a statement. |
| crypto_published, crypto_call, crypto_floss, crypto_keylength, crypto_working, crypto_weaknesses, crypto_pfs, crypto_password_storage, crypto_random | N/A (to confirm) | The library implements no cryptography of its own; it uses the platform. If the form asks for password storage: it stores none. Confirm that for each release. |
| delivery_mitm | Met | Packages are delivered from nuget.org over HTTPS, with the repository signature; provenance attestation once public (docs/supply-chain.md). |
| delivery_unsigned | Met | No hashes are fetched over HTTP; nothing is downloaded by the build except from nuget.org and npm over HTTPS. |
| vulnerabilities_fixed_60_days | Met (no known vulnerabilities) | Re-check at release; Dependabot alerts will show known ones in dependencies. |
| vulnerabilities_critical_fixed | Met | Same. |
| no_leaked_credentials | Met | No credentials are in the repository; the package check also scans packages for key blocks and tokens; secret scanning with push protection is **not on by itself**: the owner must enable it in the repository settings (it is available for public repositories). |

## Analysis

| Criterion | Status | Draft answer and evidence |
|---|---|---|
| static_analysis | Gap | The compiler and nullable analysis run in every build, but no dedicated static analysis tool is in CI. Add CodeQL (free for public repositories) as a workflow. |
| static_analysis_common_vulnerabilities | Gap | Same: CodeQL covers the common vulnerabilities for C# and JavaScript. |
| static_analysis_fixed | Gap | Follows from the above. |
| static_analysis_often | Gap | Follows from the above (run on every PR). |
| dynamic_analysis | Gap | There is a nightly mutation test run (`mutation.yml`) and a real-browser end-to-end suite, but no fuzzing or memory-safety tool; for managed code the criterion is "suggested", not required. |
| dynamic_analysis_unsafe | N/A | The code is managed (C# and TypeScript); no memory-unsafe language. |
| dynamic_analysis_enable_assertions | Met | Tests run with assertions on (xUnit). |
| dynamic_analysis_fixed | N/A | No findings from such a tool. |

## What to do first (owner)

1. Make the repository public (also turns on the attestation step and the Scorecard workflow).
2. Enable private vulnerability reporting and secret scanning with push protection in the repository settings.
3. Register the project on bestpractices.dev and paste the answers.
4. Close the gaps above: CodeQL workflow, CHANGELOG/release notes, SemVer sentence, release tags.

These are not part of this pull request because they need the repository to be public or need decisions (warnings as errors).
