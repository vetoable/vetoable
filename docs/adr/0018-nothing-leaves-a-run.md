# ADR 0018: Nothing leaves a run

Status: accepted (2026-12-13). Must-have before v0.1. Design: `design/dry-run-network-guard.html` (founder's six decisions).

## Problem
ADR 0012 stops `HttpClient`. An action can still send an email through `SmtpClient` or MailKit, publish to a queue, or write
bytes to a socket, during the dry run (before anyone approved) and again at apply. Rolling back the transaction cannot call
those bytes back.

## Decision
1. **Connections and name lookups are refused before they happen.** Vetoable listens in-process to the .NET events
   `System.Net.Sockets/ConnectStart` and `System.Net.NameResolution/ResolutionStart` (an `EventListener`). Both are raised
   synchronously on the calling thread, before the system call, with the caller's `AsyncLocal` values - proved on net8.0,
   net9.0 and net10.0 by a test that runs in CI on each (a localhost SMTP server receives 0 connections and 0 bytes).
2. **The offending thread is parked forever.** An exception thrown from an `EventListener` is swallowed by `EventSource`, and
   "remember and fail at the end" lets SMTP send its DATA. So the thread that tried to connect waits inside the listener,
   before its connect: no connection, no byte. The runner does not wait for it: the action runs on a pool thread
   (`Task.Run`), the runner waits for whichever comes first - the action, or the refusal - and on a refusal rolls back,
   disposes the scope and answers: "Refund tried to reach smtp.example.com during a change. Send it through the outbox
   (outbox.Enqueue), which delivers only after approval." No draft is made.
3. **Only the run's own database may connect**, decided by a window, not by an address: a connection (and its name lookup)
   is allowed while EF opens the connection of the run's own `DbContext` - from EF's `ConnectionOpening` to
   `ConnectionOpened`/`ConnectionError`. The window belongs to the run, not to the flow (EF raises the event inside an
   async helper, so a flow marker would not reach the provider's open); see §11 for why a parallel branch cannot use it. Pools, several Npgsql hosts, failover, Azure SQL redirects and an
   Entra token fetched while opening all fall inside it. Another `DbContext`, or a raw `SqlConnection`/`NpgsqlConnection`, to
   the same database is refused. Loopback is not an exception (a sidecar or a local SMTP relay sends just the same).
4. **HTTP keeps ADR 0012's guard** (its words are clearer); a declared read (`AllowHttpRead`) opens a window for its own
   request. The socket layer is the second line behind it.
5. **A connection after the run closed** (a fire-and-forget continuation of the action) is parked the same way, and the
   change that dry run produced, if it still waits, is ended as failed with that sentence: nobody can approve a draft that
   tried to write outside.
6. **A ceiling.** Each refusal costs one pool thread (and any lock it held) until the app restarts. After 4 parked threads
   every new run is refused ("restart the application") and `VetoableHealth` is degraded.
7. **The startup canary proves it.** Inside a canary run: a connect to Vetoable's own listener on 127.0.0.1 and a lookup of
   `vetoable-canary.invalid` must both be refused, else the app does not start. There is no `AcceptWeakGuard` for this
   (founder's decision 2): an app whose event sources are switched off (trimming, `EventSourceSupport=false`) cannot run
   Vetoable. The canary's own threads are released after the check (it connects to itself; `.invalid` never resolves).
8. **A build-time hint.** Analyzer VET010 warns about direct senders (SMTP, sockets, queue and bus clients, non-GET HTTP) in
   action classes and suggests the outbox; `vetoable init` makes VET010 an error for the app. It is a hint: the runtime
   guard is the protection.
9. **Delivery is outside any run.** The outbox dispatcher runs without a run, so approved effects are delivered.

10. **An Npgsql command passes only while the run's connection is executing** (review of #89). Npgsql reports a command as
    an activity without the command object; a single "one provider command per EF command" slot let a raw command on another
    pooled connection (a user's `DbCommandInterceptor`) take the slot while EF held it, autocommit, and survive the failed
    run. Now an Npgsql command passes only if all three hold when its activity starts: (a) EF is sending a command of this
    run on this flow (the per-flow `Sending` marker); (b) the run's own connection is executing (`NpgsqlConnection.FullState`
    has `Executing`; Npgsql's `db.npgsql.connection_id` tag is set only after the activity started, too late to decide); (c)
    that EF command's slot is still free, and it is taken. A deliberate race from the action's own code is not excluded: a
    raw command started on another connection on the same flow at the very moment EF's command is executing passes (a) and
    (b). It is detected: EF's own command then finds its slot taken, and the run fails with "a command on another connection
    ran during this EF command and may have written outside the run"; `VetoableHealth` is degraded. SqlClient carries the
    command and is matched by its connection; SQLite has no provider command events (its fact check stays the guard). The
    canary runs a raw command on a pooled connection while an EF command is in flight: if it is not refused (an Npgsql
    without `FullState`), the app does not start - no `AcceptWeakGuard`.
11. **The own-database window needs a connection without a transaction.** A run begins its transaction before it starts,
    so inside a run the window is never honoured: a parallel branch that connects while the run's connection (re)opens is
    refused. The window remains for an open before the transaction (the canary, a host that opens late).

## What is caught, what is not (for the docs)
Caught, in the dry run and at apply: `HttpClient`, `SmtpClient`, MailKit, gRPC, RabbitMQ, Service Bus, Redis, raw sockets,
DNS lookups, localhost and sidecars - any managed connect or name lookup on the action's flow, including `Task.Run`,
`Parallel.ForEach` and `Task.WhenAll` branches.

Not caught in v0.1: work the action hands off its flow (a background queue, a hosted service, `ExecutionContext.SuppressFlow`,
`ThreadPool.UnsafeQueueUserWorkItem`, timers without context); native network code (librdkafka in Confluent.Kafka); UDP
`SendTo` without connect; named pipes; files; starting processes. Send through the outbox; VET010 points at the rest.

## Consequences
- A refused action leaves a parked thread and whatever lock it held until restart; the error says so.
- `VetoableRun.HttpRefused` becomes one refusal for all channels (`NetworkRefused`).
- The library targets net10.0; the guard's mechanism is proved on net8.0 and net9.0 too (CI), for when it targets them.
- Isolation in a separate process without network (design option E) is a later, stronger mode; it adds to this one.

## Amendment (2026-12-20): which run an action is in, and jobs in a store of their own

- **`VetoableExecutionContext.Mode` is supported public API** for an app's own actions and for packages: `DryRun` while a
  suggestion or a preview is made, `Apply` at apply, `Normal` when the method is called outside Vetoable. It is the last
  resort for something outside the database that the guards do not see and that cannot wait for an effect handler. The
  contract is [docs/reference/execution-context.md](../reference/execution-context.md); `ExecutionModeTests` pins it: the mode
  of each run, that it is set before the action's class is made, and that the method has run in `Apply` mode even when the
  change ends as stale. The two runs must still write the same rows.
- **Written limit.** A write through a connection to another database (a job library that keeps its jobs in a store of its
  own) is outside the run's transaction: the dry run's rollback does not remove it. Where the guards see the connection they
  stop the run; a second SQLite database, or work handed off the flow, is not seen (shape matrix A6c, A19). The same test
  pins it. The way out is the outbox: enqueue the job from an effect handler, after the commit
  ([docs/recipes/side-effects.md](../recipes/side-effects.md)).
- **Not a promise.** A method can run more than once in `Apply` mode for one change, after an attempt that did not finish (a
  retried attempt, a cancelled request, a crash, a method slower than its claim). The rows are applied once; something the
  method does directly at apply is not. Two attempts no longer overlap when nothing failed: one runner applies a change at
  a time ([ADR 0032](0032-one-apply-runner.md)).
