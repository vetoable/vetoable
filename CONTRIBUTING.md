# Contributing

Thank you for helping. A few rules keep Vetoable trustworthy:

- **Every change comes with tests**, and a fix comes with a test that fails without it. Security-relevant code also gets a
  mutation check: break the rule on purpose and show a test fails.
- **Every promise is a test or a written limit.** If you change what Vetoable guarantees, change the ADR in `docs/adr` and the
  shape matrix in the same pull request.
- **Never change the client's code.** Features must work with the one line `AddVetoable<TContext>()` and `vetoable.json`.
- **Public names.** A new public type in the namespace `Vetoable` takes the `Vetoable` prefix when the bare noun is a common
  one (`VetoableSystemClock`, not `SystemClock`): apps import that namespace beside their own. A type or member becomes public
  only with its line in `tests/PublicSurface` ([ADR 0031](docs/adr/0031-packages-that-need-no-adapter.md) §6).
- Run `dotnet test` before you push (Docker is needed for PostgreSQL and SQL Server).
- Pull requests are reviewed; contributors sign the CLA when the CLA assistant asks (once).

Commit messages: `type(scope): what changed and why`, e.g. `fix(ef): refuse writes outside the run's connection`.
