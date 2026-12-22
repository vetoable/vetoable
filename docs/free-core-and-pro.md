# What is in the free core and what is planned for Pro

**The rule: what a person needs to stay safe is free; what saves a team's time at scale is Pro.**

## Free: the core, MIT

The core is under the MIT licence. A version released under MIT stays under MIT. Everything about safety is in it:

- suggest, dry run, diff, approve, apply, audit, take back;
- the tools: the MCP tools and the built-in assistant's;
- the built-in assistant;
- the console;
- the review record ("How the assistant is doing");
- the read-only settings page;
- every extension point ([Extending Vetoable](extending.md)).

Everything in the core today is free. Paid parts are separate packages, and none of them is needed for the safe path.

## Pro: planned, not available yet

Pro is a separate paid package. It is planned and not available yet: there is nothing to install today. It is for teams
that want the assistant to learn from reviews. What is planned for it ([ADR 0026](adr/0026-free-core-and-pro.md)):

- lessons a person approved, and rolling learning back;
- trial data, and lessons on trial;
- earned autonomy (auto-approval rules);
- shadow mode;
- later: Slack and Teams notices, an audit export for auditors, multi-step approval policies.

The log's own export (`GET /vetoable/audit/export`) is in the core today.

## What a package on top of the core cannot do

Pro is built on the same public extension points as anyone's package. Through them a package cannot approve, cannot count
as a person, cannot widen anyone's rights and cannot change a limit; the core decides what the extension points can
express. A package runs in your app's process, as trusted as your own code, so install packages you would read
([Extending Vetoable](extending.md), [Limits](limits.md#packages)).
