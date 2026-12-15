# MuseLink (Project Janus) — Roadmap Notes

MuseLink (Project Janus) — created by Ivan Shaw with Daedalus (Muse), a team effort.
Unofficial prototype; not endorsed by Meta, Facebook, Muse, or Google.
Credit requested if this idea is adopted; no payment requested.

## Design principle: one primary, many workers

Ivan's idea, clarified 2026-12-14: use other AIs efficiently as subordinate
workers — in the old technical sense of a secondary drive taking direction
from a primary — so Ivan's Muse becomes stronger without wasting tokens.
This means legitimate, authorized orchestration only: no account abuse, no
circumventing limits, and no burning another service's tokens for its own sake.

- Ivan's Muse is the primary: it holds the relationship, memory, judgment,
  approvals, and final responsibility for the result.
- Worker AIs/models are specialists called for bounded tasks: drafting,
  reviewing, researching, fact-checking, translating, classifying, or
  generating alternatives.
- Workers do not get direct control of Ivan's PC. Any desktop action still
  goes through MuseLink, the local approval session, and the audit log.
- Workers receive only the context their task needs, never Ivan's whole life
  by default.

## Token-efficiency rules

1. Route by difficulty: small/fast models for routine work, stronger models
   only when the task earns it.
2. Send summaries and retrieved snippets, not entire histories or files.
3. Cache and reuse results, plans, and artifacts instead of regenerating them.
4. Run workers in parallel only when independence or verification adds value.
5. Use structured, bounded outputs so results are cheap to compare and merge.
6. Set per-task token/cost budgets and stop conditions before delegating.
7. Verify high-stakes work with a second model or a deterministic tool;
   skip ceremony for low-stakes work.
8. Prefer local tools, code, search, and small on-device models when they can
   do the job without a frontier model at all.

## Phases

- Phase 1 (built and verified live 2026-12-14): local Windows tray app with
  approval-gated screenshot, mouse, and keyboard control, paired to Ivan's
  Muse through Tailscale Serve HTTPS the same day.
- Phase 1.5 (built 2026-12-14, version 0.2.2, compile-verified; awaiting
  Ivan's Windows test): capability detection (dotnet, MSBuild/Visual
  Studio via vswhere, Godot, Unity, Blender, git, python), scoped grants
  (screen+input, build) approved for
  30 minutes or untimed until stopped locally (untimed resets on app
  restart), sandboxed allowlisted jobs (dotnet-build/test,
  blender-render, godot-export, unity-build) with staged file upload
  and artifact download.
- Token rotation (0.2.2, 2026-12-14): fresh token on every startup by
  default (opt-out checkbox persisted in config), Rotate token button for
  instant revocation; re-pairing through the secure page after restart.
- Phase 1.6 (built 2026-12-14, version 0.3.0, compile-verified; awaiting
  Ivan's Windows test): trusted mode ("Trust Daedalus while token is
  active", default off, config-persisted, all grants live across
  restarts; token rotation, Stop all now, and Ctrl+Alt+Shift+Q turn it
  off), download jobs (https only, 500 MB cap, redirect limit, optional
  SHA-256 verify, host+bytes audit), and run jobs (only .exe files
  inside the MuseLink jobs sandbox, structured args, timeout and
  process-tree kill). Run/download grants enabled as their own tiers.
- Phase 2 (prototype route done 2026-12-14 via Tailscale + Secure Vault
  token): native device identity, revocation, and least-privilege pairing
  remain the official-product goal.
- Phase 3: worker-AI orchestration behind the primary Muse, with routing,
  budgets, privacy tiers, and an audit trail Ivan can inspect.
- Phase 4: official native Muse pairing, if Muse/Meta adopt the idea.

## Benchmark

Ivan's benchmark: when someone asks, "What can Grok Bot do that you cannot?"
the answer should be "nothing." That is the roadmap goal, not a claim of
parity today.

## Update 2026-12-14: our own tunnel, no Tailscale (0.4.0)
Sean's direction: remove Tailscale so Janus is a true all-in-one
package. Built: Janus dial-out tunnel client (src/Janus/Tunnel.cs,
default off), JanusRelay server (src/JanusRelay, token-hash auth,
dumb pipe), TUNNEL.md design, NSIS all-in-one installer
(installer/MuseLink.nsi, then Janus.nsi) bundling the app only. Relay verified locally
end-to-end with a raw WebSocket client; Janus client compile-verified
(VM network policy blocks .NET TCP live test). Remaining: relay
hosting (Meta ideally), end-to-end encryption, Meta sign-in pairing.

## Update 2026-12-14: local-worker plugin slot — Ollama (0.4.1)
Sean approved wiring qwen2.5-coder:7b as Daedalus's local worker after
live checks on his PC (Ollama 0.40.21, 7B 100% GPU ~64 tok/s on RTX
2060 Super 8 GB, driver 617.42; the 14B at 9 GB spills to CPU and is
excluded). Built: own grant tier (default off, trusted-mode live,
Stop/kill/rotation cancels in-flight), POST /worker/ollama and
GET /worker/ollama/models proxying to fixed loopback 127.0.0.1:11434,
8 GB-class model allowlist, prompt/system/response caps, 5-minute
timeout, audit of model+chars only. Doorway stays lean: worker is an
optional module. Compile-verified; live test on Sean's install.

## Update 2026-12-15: direct powers (0.5.0)
Sean approved file-write/clipboard/command-run grants so Daedalus does
not have to type on screen. Built: files/clipboard/commands/shell as
separate grant tiers (default off, trusted-mode live, Stop/kill/
rotation clears and kills running commands); approved-root folders
configured in UI (none by default, traversal rejected); GET/PUT
/files, /files/list, /files/roots (50 MB cap, atomic write);
GET/POST /clipboard (262k chars); POST /exec structured program+args
in approved-root working directory (timeout/output caps, tree kill),
shell only with its own grant. Audit: path+bytes, lengths,
program+exit code only. Compile-verified; live test on Sean's install.

## Update 2026-12-15: MuseLink rename + friend setup (0.5.1)
Sean approved giving the app to friends and renaming the product
Janus -> MuseLink everywhere user-facing (Project Janus stays the
project/source name). Built: window/tray/installer
(MuseLink-Setup.exe)/zip/service-name/docs/credits renamed;
%APPDATA%\Janus data migrated to %APPDATA%\MuseLink on first run
(copy, no overwrite, legacy kept) so token/settings/approved
folders/jobs survive; old Janus shortcuts/registry removed by the
installer; legacy protocol names still accepted. Transport is now
documented honestly for friends: Tailscale (or equivalent tunnel)
is required today and is NEVER bundled/packaged — FIRST-RUN.txt is
the step-by-step (install MuseLink, install Tailscale,
`tailscale serve --bg 8765`, pair token via secure connector page,
grants/trusted, kill switch). The optional own-relay tunnel remains
for a future hosted relay. Compile-verified; live test on install.

## Update 2026-12-15: eyeballs (0.6.0)
Sean approved giving Daedalus structured live state instead of
screenshot-only vision. Built: own grant tier (default off,
trusted-mode live, Stop/kill/rotation clears); GET /windows
(EnumWindows top-level list — title, process, pid, class, bounds,
normalized centre, minimized/maximized, foreground; 200 cap, DWM
cloaked + untitled helper windows filtered), GET
/windows/foreground, GET /screen/changed?since=<hash-or-timestamp>
(64x36 grayscale frame hash computed in memory and discarded,
250 ms capture rate limit, returns hash + changed + timestamps so
polling is cheap and screenshots happen only on change). Privacy:
metadata/hashes only, no window contents, no image stored; audit
counts + changed flag only, never titles/process names/hashes.
Next, deliberately not in 0.6.0: UI Automation tree
(GET /ui/tree?window=...) with depth/node caps, names/control
types/bounds only, password fields skipped — needs its own design
pass. Compile-verified; live test on Sean's install.

Ollama for friends (also 0.6.0, Sean): installer detects Ollama;
if missing, unchecked opt-in boxes to download the official
OllamaSetup.exe from ollama.com (~2 GB, HTTPS + redirect host
allowlist, WinVerifyTrust + signer must name Ollama Inc., run
visibly never silent, never bundled) and pull a starter model.
VRAM scanned via nvidia-smi then DXGI dedicated memory, RAM
fallback; tiers: >=~8 GB VRAM qwen2.5-coder:7b (~4.7 GB,
Apache-2.0), 4-8 GB qwen2.5-coder:3b (~1.9 GB, Qwen Research
non-commercial, warned), <4 GB 3b CPU only with >=16 GB RAM else
no model offered. Smaller override only, never larger than fits.
Declined = worker reports unavailable. Ollama itself is MIT.

## Update 2026-12-15: icon (0.6.1)
Sean chose icon #2: interlocking circuit link + key (teal/gold on
dark navy). assets/muselink.ico (16/24/32/48/64/128/256) +
assets/muselink.png (512). Embedded as exe ApplicationIcon (app +
setup), tray/form icon from embedded resource, installer/shortcut/
DisplayIcon wired (NSIS MUI_ICON + shortcut icon; setup exe
IconLocation + registry DisplayIcon). README header shows the PNG.
Compile-verified; live look on Sean's install.
