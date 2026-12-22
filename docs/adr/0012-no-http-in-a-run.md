# ADR 0012: No HTTP call leaves a run

Status: accepted (2026-12-08). Sprint 5, T11.1.

## Problem
An action runs twice: in the dry run, before anyone approved, and again at apply. A database write is caught and rolled back;
an HTTP call is not. `httpClient.PostAsync("/payments")` inside an action would pay before approval, and again at apply.

## Decision
- While an action runs (dry run and apply), every outbound `HttpClient` request is refused **before it leaves**, through the
  `HttpHandlerDiagnosticListener` that every `HttpClient` reports to - `IHttpClientFactory` clients and `new HttpClient()` alike.
  No host configuration.
- Calls to other systems belong in `IVetoableOutbox`: they are shown to approvers and delivered only after apply.
- Reads that a change needs (exchange rates, a credit score) are allowed only from hosts the app declares, and only `GET` and
  `HEAD`: `v.AllowHttpRead("rates.example.com")` or `"httpRead": [...]` in vetoable.json. A declared host never allows a write.
- An action that catches the refusal is still refused at the end of the run (the first refused call is remembered).
- Outside a run the app calls whatever it likes.

## Written limits
- Only `HttpClient` is guarded. Raw sockets, gRPC over its own transport, SDKs that do not use `HttpClient`, or a process the
  action starts are not seen; they are the app's code and must use the outbox.
- A declared read is not on the replay tape: if the value changes between dry run and apply, the change is Stale (safe).
- The guard hears HttpClient's diagnostics (`HttpHandlerDiagnosticListener`). A host can switch them off
  (`System.Net.Http.EnableActivityPropagation` / `DOTNET_SYSTEM_NET_HTTP_ENABLEACTIVITYPROPAGATION=0`), and then the guard
  would be quiet. The startup canary (ADR 0004 §5) sends a request that cannot leave and stops Vetoable when it was not
  refused, like a database guard that does not work; `AcceptWeakGuard()` turns that into a warning (review A-3). Redirects are
  checked per hop: a declared read host that redirects to an undeclared one is refused there; an apply run is guarded like
  the dry run (`HttpGuardTests`).
- Work an action hands to a thread without its ExecutionContext (`ExecutionContext.SuppressFlow`, a background queue) is not
  inside the run and is not guarded: the same limit as the database guard (ADR 0004, A19).
