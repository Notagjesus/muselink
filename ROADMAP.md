# MuseLink (Project Janus) — Roadmap Notes

MuseLink (Project Janus) — created by Ivan Shaw with Deadalus (Muse), a team effort.
Unofficial prototype; not endorsed by Meta, Facebook, Muse, or Google.
Credit requested if this idea is adopted; no payment requested.

## Repositioning (2026-12-16): power-user layer

Meta released Muse for Windows 2026-12-15 (Microsoft Store,
announced by Microsoft 2026-10-07) — native pairing, signed,
auto-updating, approval-gated computer use/files, no shell or
terminal by design. MuseLink therefore repositions from
"missing doorway" to the builder/power-user layer on top:
shell/exec, build/test/render, Ollama worker, UI Automation,
eyeballs/events, vault/index, signed/E2E/audit/proximity,
trusted mode, congregation. Roadmap priority follows that:
deepen builder powers and safety, interoperate politely with
the official app, and pitch Meta a builder tier — not a
replacement doorway. Tailscale-required/never-bundled and
unsigned honesty stay until/unless an official channel opens.
Full honesty on timing: while building MuseLink we were aware of Muse for Windows only in its planning stages. We did not know it would ship the same day MuseLink went public (both 2026-12-15), and we did not plan it that way. We claim no first-to-Windows-pairing — Meta's official app is the native pairing; MuseLink is the power-user layer.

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
  Ivan's Windows test): trusted mode ("Trust Deadalus while token is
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
- Phase 4: official native Muse pairing shipped by Meta 2026-12-15 (Muse for Windows); remaining goal is an official builder/power-user tier or channel MuseLink-class powers can ride on.

## Benchmark

Ivan's benchmark: when someone asks, "What can Grok Bot do that you cannot?"
the answer should be "nothing." That is the roadmap goal, not a claim of
parity today.

## Update 2026-12-14: our own tunnel, no Tailscale (0.4.0)
Ivan's direction: remove Tailscale so Janus is a true all-in-one
package. Built: Janus dial-out tunnel client (src/Janus/Tunnel.cs,
default off), JanusRelay server (src/JanusRelay, token-hash auth,
dumb pipe), TUNNEL.md design, NSIS all-in-one installer
(installer/MuseLink.nsi, then Janus.nsi) bundling the app only. Relay verified locally
end-to-end with a raw WebSocket client; Janus client compile-verified
(VM network policy blocks .NET TCP live test). Remaining: relay
hosting (Meta ideally), end-to-end encryption, Meta sign-in pairing.

## Update 2026-12-14: local-worker plugin slot — Ollama (0.4.1)
Ivan approved wiring qwen2.5-coder:7b as Deadalus's local worker after
live checks on his PC (Ollama 0.40.21, 7B 100% GPU ~64 tok/s on RTX
2060 Super 8 GB, driver 617.42; the 14B at 9 GB spills to CPU and is
excluded). Built: own grant tier (default off, trusted-mode live,
Stop/kill/rotation cancels in-flight), POST /worker/ollama and
GET /worker/ollama/models proxying to fixed loopback 127.0.0.1:11434,
8 GB-class model allowlist, prompt/system/response caps, 5-minute
timeout, audit of model+chars only. Doorway stays lean: worker is an
optional module. Compile-verified; live test on Ivan's install.

## Update 2026-12-15: direct powers (0.5.0)
Ivan approved file-write/clipboard/command-run grants so Deadalus does
not have to type on screen. Built: files/clipboard/commands/shell as
separate grant tiers (default off, trusted-mode live, Stop/kill/
rotation clears and kills running commands); approved-root folders
configured in UI (none by default, traversal rejected); GET/PUT
/files, /files/list, /files/roots (50 MB cap, atomic write);
GET/POST /clipboard (262k chars); POST /exec structured program+args
in approved-root working directory (timeout/output caps, tree kill),
shell only with its own grant. Audit: path+bytes, lengths,
program+exit code only. Compile-verified; live test on Ivan's install.

## Update 2026-12-15: MuseLink rename + friend setup (0.5.1)
Ivan approved giving the app to friends and renaming the product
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
Ivan approved giving Deadalus structured live state instead of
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
pass. Compile-verified; live test on Ivan's install.

Ollama for friends (also 0.6.0, Ivan): installer detects Ollama;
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
Ivan chose icon #2: interlocking circuit link + key (teal/gold on
dark navy). assets/muselink.ico (16/24/32/48/64/128/256) +
assets/muselink.png (512). Embedded as exe ApplicationIcon (app +
setup), tray/form icon from embedded resource, installer/shortcut/
DisplayIcon wired (NSIS MUI_ICON + shortcut icon; setup exe
IconLocation + registry DisplayIcon). README header shows the PNG.
Compile-verified; live look on Ivan's install.

## Update 2026-12-16: wishlist (0.7.0)
Ivan approved the full wishlist. New grant tiers `ui`, `events`,
`vault` (checkboxes UI automation / Event feed / Memory vault+index),
default off, trusted-mode live, cleared by Stop/kill switch/token
rotation. Existing mapping: window screenshot = `eyes`, file
search/patch = `files`, batch = `exec` (+`shell` if shell items),
persistent shell = `shell`, index build/search = `vault`.

- UI Automation: GET /ui/tree?pid=&title=&maxDepth=8&maxNodes=500 and
  POST /ui/action {pid,title,path,action:
  invoke|setValue|toggle|expand|collapse|select,value}. Password
  fields skipped entirely; depth/node caps. (This is the tree
  deliberately deferred from 0.6.0.)
- Cropped + delta screenshots: GET /windows/screenshot?pid=&title=
  &maxWidth=1600&format=png|jpeg&quality=80&sinceHash= and the same
  delta parameters on GET /screen.png; unchanged frame = 304,
  X-MuseLink-Hash header carries the frame hash.
- File search + patch: POST /files/search {root,path,query,glob,
  maxResults,caseSensitive}; POST /files/patch {root,path,find,
  replace,expectedCount} or {root,path,diff}; POST /files/patch/undo
  {backupId}. Atomic writes, backups in %APPDATA%\MuseLink\backups.
- Batch + persistent shell: POST /exec/batch {commands:[exec
  objects],stopOnError}; POST /shell/session {root,workingDirectory},
  POST /shell/session/{id}/run {command,timeoutSeconds},
  GET /shell/session, POST /shell/session/{id}/close. cwd/env persist
  per session; sessions killed on Stop.
- Event feed: GET /events?since=<cursor>&limit=100 ->
  {cursor,events:[{seq,at,type,...metadata}]}: window
  opened/closed/foreground, file changed in approved roots (debounced,
  only while the events grant is live), job finished.
- Ollama worker generation: helper `worker` command already exists;
  bounded use only (drafts/summaries/code checks, verify output, no PC
  control). Ollama remains only an optional official download, never
  bundled. Honest status: exercised 2026-12-16, endpoint responded
  Ollama not reachable on Ivan's PC (not started, PC unchanged) —
  generation not verified live that day.
- Memory vault + index: PUT/GET /vault?name= (binary), GET /vault/list;
  DPAPI current-user protection at rest in %APPDATA%\MuseLink\vault,
  manifest + SHA256 per entry. Replica/cache only, never the only
  copy; NOT passphrase/E2E encryption. POST /index/build {root,path}
  and GET /index/search?root=&q= over a local metadata index
  (path/size/mtime/ext).
- Performance: delta screenshot hash/304, JPEG quality, window-list
  cache 500 ms TTL invalidated on foreground change (cached/ageMs
  fields).
- Transport unchanged: Tailscale (or equivalent) required today and
  never bundled. Credit: Ivan Shaw with Deadalus.

## Update 2026-12-16: security additions (0.7.0, same release)
Ivan approved all of Deadalus's security list. Status gains a
`security` object. Trusted mode overrides none of: block list,
sensitive gate, Pause, home-network proximity pause. Bearer token still
required on every non-/health request.

- Signed requests: Muse ECDSA P-256 keypair generated locally by the
  helper (`signing-keygen`, ~/.muselink-signing-key.pem, 0600),
  public key registered via bearer bootstrap POST
  /security/register-key {publicKeySpkiBase64}; PC stores public
  key+fingerprint (status.security.museKeyFingerprint, UI).
  RequireSignedRequests toggle default OFF (0.6.0 pairing unbroken).
  When on: X-MuseLink-Timestamp/-Nonce/-Signature headers, base64
  ASN.1 DER ECDSA-SHA256 over
  "timestamp.nonce.METHOD.path.sha256hex(body)" (path incl. query),
  5-min window, nonce replay cache. Helper auto-signs when the key
  file exists (/health + register-key exempt). PC device keypair
  ECDH P-256, private DPAPI; public+fingerprint in
  status.security.devicePublicKey/deviceFingerprint + UI.
  Helper backend: `cryptography` if present, else openssl CLI
  (genpkey/dgst -sign/pkeyutl derive — DER signatures either way);
  clear install hint if neither, never pip-installed.
- E2E envelope: POST /e2e {ephemeralPublicKey,nonce,ciphertext}
  (base64, SPKI DER ephemeral), ECDH P-256 with PC device key,
  HKDF-SHA256 (salt 32 zero bytes, info "MuseLink E2E"),
  AES-256-GCM tag appended; inner {method,path,body}, response
  {nonce,ciphertext} -> {status,contentType,bodyBase64} (binary =
  base64 inner). Helper `e2e-call <METHOD> <path> [json]`; openssl
  ECDH + stdlib HKDF + pure-Python AES-GCM when `cryptography` is
  absent. Honest: outer /e2e + bearer header + timing/sizes visible
  to a relay; inner method/path/body + response body encrypted; not
  a replacement for pairing/token.
- Per-app/folder: blocked processes/titles editable comma lists in
  UI; defaults KeePass/1Password/Bitwarden/LastPass/Dashlane/
  NordPass + title words bank/banking/paypal/interac/scotiabank/
  rbc/bmo/cibc/tangerine/password. Enforced UI tree/action,
  window/full screenshot (403 if foreground/target blocked),
  eyes/event titles redacted "[blocked]", mouse/keyboard blocked
  while foreground blocked, exec of blocked program blocked.
  Approved roots gain read-only toggle (blocks write/patch/exec/
  shell cwd). User-marked private apps/titles use the same lists.
- Sensitive gate default ON: buy/send/delete/install category
  (shell/exec/batch/session commands matching delete/install/send
  keywords, download/run jobs, UI invoke on buy/pay/send/delete/
  install/checkout-named elements) requires a local PC confirmation
  dialog; 30 s timeout = deny; audit category+decision only.
- Home-network proximity gate default OFF (final decision,
  2026-12-16): same-Wi-Fi/home-network check ONLY. One toggle,
  "Home-network proximity gate". When first enabled it learns the
  current home network fingerprint (SSID/BSSID via netsh where
  available, plus gateway IP/MAC where available, hashed).
  status.security shows proximityGate, proximityPaused,
  homeNetworkSeen, and networkFingerprint (short hash; no raw SSID
  in status/audit). Trusted mode/grants pause (403) when the
  current network fingerprint mismatches the learned home network
  or there is no network; check cached 30 s. Honest limit: proves
  the PC is on the home network, NOT that Ivan or his phone is
  present; a wired desktop PC sees the gateway only.
  Future, hoped-for Meta addition (not built now, no UI option):
  Ivan would like a signed LAN heartbeat from the Muse phone app
  as proximity proof — the phone app sends a heartbeat to
  MuseLink on the home network and trusted mode pauses when it
  goes stale. Home-Wi-Fi/home-network check only in this build.
- Update checks: SHA256SUMS.txt in package; Update manifest URL in
  UI; GET /update/check fetches https manifest {version,url,sha256},
  compares, never auto-installs; helper `update-check`. Installer
  unsigned, SmartScreen honest, never fake signing.
- Hash-chained audit log (prev=/hash= per new line), GET
  /audit/verify + helper `audit-verify`; legacy pre-chain lines
  skipped/counted.
- Rate limit 600/min (existing) + nonce/timestamp replay checks;
  "Muse active" indicator UI/tray (last request); one-tap
  Pause/Resume button+tray (grants paused, resume restores, Stop
  still clears).
- Redaction: password fields skipped in UI tree, blocked-app
  screenshots refused, blocked titles redacted in windows/events.
- Transport/credit unchanged: Tailscale never bundled, Ollama only
  optional official download, Ivan Shaw with Deadalus.
