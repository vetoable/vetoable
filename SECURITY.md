# Security

Vetoable stands between AI agents and your data, so a hole in it is serious. Please report it privately:
use GitHub's private vulnerability reporting, once it is enabled for this repository (the owner turns it on when the repository
becomes public): <https://github.com/vetoable/vetoable/security/advisories/new> (or **Security → Report a vulnerability** on
the repository page). There is no e-mail address for reports. Do not open a public
issue.

Useful in a report: the version or commit, the database provider, a minimal model and action, and what an agent or a person
could do that they should not (see the rules R1–R10 in `docs/adr/0001-changeset-core.md` and the written limits in `docs/adr`).

We answer within 5 working days. Fixes come with a test that fails without them.

Supported: the latest preview only, until v1.0.

## Supply chain

Every package is built in CI with an SBOM inside and checked for unexpected content. Build provenance attestations will come
once the repository is public. How to verify a package: [`docs/supply-chain.md`](docs/supply-chain.md).
