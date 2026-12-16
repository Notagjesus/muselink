# Janus — v2 Adaptation Design

Created by Ivan Shaw with Deadalus (Muse), a team effort, 2026-12-14.
Unofficial prototype; not endorsed by Meta, Facebook, Muse, or Google.
Credit requested if this idea is adopted; no payment requested.

Goal: adapt the Phase 1 local control app so Ivan's Muse can (1) use other
AIs efficiently as workers, (2) compile and test code on Ivan's Windows PC,
and (3) use that PC as a memory assistant — without giving any worker AI
direct control of the computer.

## Architecture

```
Ivan
  |
Ivan's Muse (primary: memory, judgment, approvals, verification)
  |-- worker AIs (authorized APIs / local models; bounded tasks only)
  |
  |  secure pairing (Phase 2)
  v
Janus on Ivan's PC (visible tray app, approval-gated)
  |-- screen / mouse / keyboard (Phase 1, built)
  |-- build jobs in a sandbox workspace (new)
  |-- local memory vault: cache, index, backup (new)
```

## 1. Worker AIs

- The router lives with the primary Muse, not in the Windows app. The app
  only needs to expose capabilities and jobs; it never holds worker API keys.
- Providers are added only with Ivan's authorization, through official APIs
  or local models (for example a local model server on Ivan's PC). Keys go
  through secure credential storage, never chat, never source code.
- Routing rules: difficulty, cost, latency, privacy tier, and past success.
  Small/fast or local models first; frontier models when the task earns it.
- Workers get bounded tasks with summaries/snippets, structured outputs,
  token/cost budgets, and stop conditions. They return proposals, patches,
  or reviews. The primary verifies before anything touches Ivan's PC.
- Typical loop: worker drafts code -> primary reviews -> PC compiles/tests
  -> errors summarized back -> worker or primary fixes -> repeat until green
  or budget exhausted.

## 2. Compile and test on Ivan's PC

New job API on the existing app, separate from screen/input control:

- `GET /capabilities` — installed toolchains and versions (dotnet, MSBuild,
  clang/gcc, CMake, Python, Node), sandbox path, limits.
- Known installed on Ivan's PC (reported 2026-12-14): Visual Studio
  Community 2026, .NET Framework, Godot engine, and Unity editor. These are
  Phase 1.5 capability-detection and build-adapter targets: dotnet/MSBuild
  via Visual Studio, Godot headless export, and Unity batchmode builds —
  all approval-gated, sandboxed, audited, with licence/seat and resource
  limits respected. Detection only reports what is installed; it never
  launches an editor or consumes a licence seat without approval.
- `POST /jobs` — structured job: toolchain, project path inside the sandbox,
  arguments as an array (never a raw shell string), timeout, network on/off.
- `GET /jobs/{id}` — status, exit code, capped stdout/stderr, artifacts.
- `POST /jobs/{id}/cancel` — kill the job and its process tree.

Safety rules:

- Dedicated sandbox workspace folder; jobs cannot read or write outside it
  except read-only toolchain paths. Path traversal is rejected.
- Allowlisted toolchains and argument patterns only. No arbitrary shell.
- Compiling is one approval tier; running a built executable is a higher
  tier and asks separately. Installing software or admin elevation is never
  automatic.
- Network off by default for jobs; package restore is an explicit,
  logged exception.
- Timeouts, CPU/memory/output caps, and a full audit log of every job.
- This matches the useful part of Grok Bot's local execution — run real
  commands on your own machine — with ask-first approvals by default and
  trusted-project rules Ivan can widen deliberately.

## 3. Ivan's PC as memory assistant

- Authoritative memory stays with Ivan's Muse. The PC is a replica, cache,
  and workhorse — never the only copy, never a single point of failure.
- Local encrypted vault on the PC: selected documents, project files,
  artifacts, and a search/vector index Ivan controls.
- The PC can do heavy lifting locally: embeddings, indexing, OCR,
  transcription, summarization with a local model, and backups — private
  by default, nothing leaves the machine unless Ivan approves.
- Sync is selective and versioned, with conflict resolution favouring the
  newest confirmed fact and an audit trail of what changed.
- Workers never receive the vault. They receive only the snippet a task
  needs, chosen by the primary.

## Capability-scoped approvals

Replace the single control session with scoped, expiring grants Ivan can
combine: `screen`, `input`, `build`, `run`, `memory-read`, `memory-write`.
Each grant is visible in the tray, revocable instantly, and audit-logged.
Default is still everything off.

## Build order

1. Phase 1.5: job API + sandbox + dotnet build/test first; capabilities
   endpoint detecting Visual Studio Community 2026 / MSBuild, .NET
   Framework, Godot, and Unity; scoped grants. Godot headless-export and
   Unity batchmode adapters follow once the sandbox and approvals are
   proven. Test locally with the included clients.
2. Phase 2: secure pairing so Ivan's Muse can reach the app remotely.
3. Phase 3: worker-AI router with budgets and provider adapters.
4. Phase 4: memory vault replica + local indexing/embeddings.
5. Phase 5: official native Muse pairing, if Muse/Meta adopt the idea.

## Benchmark

Ivan's benchmark remains: "What can Grok Bot do that you cannot?" — "Nothing."
Roadmap goal, not a claim of parity today.

## Entitlement-aware worker routing

Ivan reported on 2026-12-14 that he has a paid Google AI subscription for
one month (exact tier/end date to confirm) and otherwise usually relies on
free tiers. Janus/Deadalus should therefore keep a worker registry recording,
for each authorized provider: plan/tier, expiry date, models, quotas/credits,
allowed interfaces (app, web UI, CLI, API), privacy terms, and cost.

- A consumer subscription (for example Google AI Plus/Pro/Ultra) mainly
  raises limits inside that provider's own apps and tools. It does not
  automatically grant Deadalus API access; API keys, quotas, and billing are
  separate and must be authorized explicitly through secure credential storage.
- While a paid month is active, route high-value work to it first: deep
  research, hard coding/review, large-context analysis, image/video/music
  generation, and anything the free tier cannot do well. Save the outputs as
  durable artifacts so the value survives expiry.
- After expiry, fall back to free tiers and local models without breaking
  workflows: smaller models for routine work, local tools for deterministic
  work, and paid/frontier calls only when Ivan approves the cost.
- Free tiers often have stricter quotas and may use prompts/responses to
  improve the provider's products. Never send sensitive or personal data to a
  free worker unless Ivan explicitly approves that provider and task.
- No account farming, quota circumvention, or token burning. Workers are used
  legitimately within each provider's terms, with budgets and audit logs.
