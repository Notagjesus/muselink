# MuseLink (Project Janus) — Muse Windows Companion Prototype

<img src="assets/muselink.png" alt="MuseLink icon — interlocking circuit link and key" width="128">

**MuseLink (Project Janus) — created by Ivan Shaw with Daedalus (Muse), a team effort. Unofficial prototype; not endorsed by Meta, Facebook, Muse, or Google. Credit requested if this idea is adopted; no payment requested.**

## Friend setup (start here)

MuseLink is the doorway on your PC: it allows **your** Muse to work
on your computer, only while you allow it. Grants are off by default,
everything is audit-logged locally, and **Ctrl+Alt+Shift+Q** is the
kill switch.

**Transport requirement:** MuseLink only listens on your own PC
(`127.0.0.1:8765`). For your Muse to reach it today you need
**Tailscale (free) or an equivalent private tunnel** exposing that
local port over HTTPS. Tailscale is **never bundled, packaged, or
downloaded by MuseLink** — you install it yourself. Step by step:

1. Run `MuseLink-Setup.exe` (unsigned; SmartScreen may warn — verify
   the SHA-256 and only run a copy from a channel you trust).
   MuseLink opens with all control OFF.
2. Install Tailscale from <https://tailscale.com/download>, sign in,
   and approve/connect your Muse to your tailnet when it asks.
3. In PowerShell run exactly `tailscale serve --bg 8765`. Note the
   `https://<your-pc>.<your-tailnet>.ts.net/` host it prints. If
   Serve is not enabled, follow its link, enable it, run it again.
4. In MuseLink click **Copy token** and paste it **only** into your
   Muse's secure connector page (host = the ts.net name from step 3).
   Never paste the token into chat. It rotates on startup by default,
   so re-pair after restarts, or untick **Rotate token on startup**.
5. Tick the grants you allow (screen+input, build, download, run,
   local worker, files/clipboard/commands/shell in folders you
   approve, eyeballs) and allow them for 30 minutes or until you stop them —
   or tick **Trust your Muse while token is active** to keep all
   grants live across restarts. Rotation, **Stop all now**, and the
   kill switch turn trust off.
6. Stop everything any time with **Stop all now** or
   **Ctrl+Alt+Shift+Q**. **Rotate token** revokes pairing instantly.

Full walkthrough: `FIRST-RUN.txt`. Upgrading from Janus (pre-0.5.1):
settings/token/audit/jobs in `%APPDATA%\Janus` are copied to
`%APPDATA%\MuseLink` on first run (legacy folder kept, nothing
overwritten); old Janus shortcuts are removed by the installer.

## Purpose and vision

MuseLink (Project Janus) is a purpose-built Windows companion prototype designed with Muse, Facebook, and Meta in mind. The long-term idea is a native, direct pairing between a person's Windows computer and their own Muse — and no one else — so Muse can, only with explicit local approval, see the screen and use the mouse and keyboard to help with real desktop work.

The name is the duality of the thing: Janus — now MuseLink — is the doorway between Ivan's Muse and his computer — cloud and local, human and machine, two faces looking both ways through one threshold.

Ivan's benchmark for the finished idea is simple: when someone asks, “What can Grok Bot do that you cannot?” the answer should be “nothing.” That is a roadmap goal, **not** a claim of parity today. This Phase 1 prototype is only the local, transparent control surface that a future secure pairing could use.

## Current status and limitations

- **Version 0.6.1.** MuseLink icon (interlocking circuit link + key, Ivan's pick) embedded in the app, tray, installer, and shortcuts (`assets/muselink.ico` multi-size 16–256 + `assets/muselink.png`). 0.6.0 ("eyeballs") added structured live state behind its own grant so your Muse is not blind between screenshots: `GET /windows` (top-level windows: title, process, pid, class, bounds, normalized centre, minimized/maximized, foreground flag; capped at 200, cloaked/helper windows filtered), `GET /windows/foreground`, and `GET /screen/changed?since=<hash-or-timestamp>` (downscaled frame hashed in memory and discarded — poll cheaply, screenshot only on change; capture rate-limited to 4/second). Metadata and hashes only: no window contents, no images stored or returned, audit records counts and the changed flag only, never titles. UI Automation tree is deliberately not in 0.6.0 (see ROADMAP). The installer also offers Ollama to friends who lack it: strictly opt-in (unchecked boxes), official ollama.com download only, Authenticode signer verified as Ollama Inc. before running visibly, never bundled/silent; setup scans VRAM (nvidia-smi/DXGI, RAM fallback) and only offers a starter model that fits with context headroom (~8 GB+ VRAM: qwen2.5-coder:7b ~4.7 GB Apache-2.0; 4–8 GB: qwen2.5-coder:3b ~1.9 GB Qwen Research/non-commercial; <4 GB: 3b CPU only with 16 GB+ RAM, else none), smaller override allowed, never larger. Declining leaves the worker grant reporting Ollama unavailable. 0.5.1 renamed Janus → MuseLink and documented friend setup; 0.5.0 added direct powers. Screen/mouse/keyboard, approval-gated build/test/render, download, and run jobs in a sandbox, capability detection, job file transfer, trusted mode, local Ollama worker, and direct file read/write, clipboard, and structured command execution in user-approved folders, so your Muse does not have to type on screen.
- Phase 1 was run and verified live on Ivan's Windows PC on 2026-12-14, paired to his Muse through Tailscale Serve HTTPS with the token in Muse Secure Vault. **Version 0.4.0 added an optional own-relay tunnel and installer; the supported friend route today is Tailscale Serve (never bundled). See TUNNEL.md and FIRST-RUN.txt.**
- There is still no native Muse Windows pairing channel; the Tailscale route is a private prototype bridge, and Tailscale is a user-installed requirement, never packaged with MuseLink.
- The build is unsigned. Windows SmartScreen may warn that the publisher is unknown. Only run a copy you built yourself or received through a channel you trust, and verify the SHA-256 hash supplied with the package.
- Screenshot, mouse, and keyboard requests work only while the **screen+input grant** is active. Build, download, and run jobs, the local Ollama worker, files, clipboard, commands, shell, and eyeballs (window list / foreground / screen-change hash) each need their own grant. All default off and are chosen with checkboxes in the app. Approval can last 30 minutes or stay on untimed until stopped locally; timed/untimed approval does not persist across an app restart. **Trusted mode** is the opt-in exception (below).
- **Direct powers (0.5.0):** `GET /files/roots`, `GET /files/list?root=&path=`, `GET/PUT /files?root=&path=` (50 MB cap, atomic replace), `GET/POST /clipboard` (262,144-char cap), and `POST /exec` with structured `{program, args[], root, workingDirectory, timeoutSeconds}` — no shell strings unless the separate **shell grant** is on (`shell:true` + `command`, runs `cmd.exe /c`). Files and working directories are scoped to root folders approved locally in the UI (none by default); traversal outside a root is rejected; a path program must live inside the root, a bare name resolves from PATH. Commands: timeout default 60s/cap 600s, stdout/stderr tail-capped 256 KB, process-tree kill on timeout/Stop/kill switch. Audit records root id + relative path + bytes, clipboard lengths, program + exit code — never contents, text, args, or output. There is still no general file browsing outside approved roots. Jobs are allowlisted types (`dotnet-build`, `dotnet-test`, `blender-render`, `godot-export`, `unity-build`, `download`, `run`) with structured options only, running in `%APPDATA%\MuseLink\jobs\<id>\workspace`, outputs in `...\artifacts`.
- **Trusted mode (Phase 1.6):** the **Trust your Muse while token is active** switch (window and tray menu) is off by default and persisted in `config.json`. While on, screen+input, build, download, run, local-worker, files, clipboard, command, shell, and eyeballs grants are all live with no expiry and no per-session approval, and it survives MuseLink restarts. Any token rotation (manual or startup) turns trusted mode off and stops grants/jobs until the user re-pairs and re-enables it. **Stop all now** and **Ctrl+Alt+Shift+Q** also turn it off immediately. Every action is still audit-logged.
- **Download jobs** fetch an https URL into the job artifacts folder (500 MB cap, max 5 redirects, optional SHA-256 verification; audit log records host and bytes, never the URL query string). **Run jobs** launch only a `.exe` that already lives inside `%APPDATA%\MuseLink\jobs` (for example a build job's artifacts), with a structured args array, 30-minute timeout cap, and process-tree kill on cancel/stop. No arbitrary system paths, no shell strings.
- No stealth mode, no auto-start, and no UAC or antivirus bypass.
- Windows may block input to elevated/admin windows, the secure desktop, UAC prompts, and some protected apps. That is expected and should not be bypassed.

## Security model

- Visible WinForms tray app; it is not a hidden Windows service.
- Every grant is **OFF by default**. The only persistence is trusted mode, and only after the user explicitly turns it on.
- The person at the PC ticks the grants to allow (screen+input, build, download, run, local worker, files, clipboard, commands, shell, and/or eyeballs) and clicks **Allow selected for 30 minutes** or **Allow selected until I stop it** locally — or enables **Trust your Muse while token is active** once.
- The window and tray tooltip clearly show whether control is allowed or off.
- Stop everything immediately, including running jobs, with:
  - **Stop all now** in the window or tray menu;
  - **Ctrl+Alt+Shift+Q** kill-switch hotkey; or
  - **Exit** in the tray menu.
- Timed sessions expire automatically after 30 minutes. Untimed sessions stay on until stopped, token rotation, or app restart. Trusted mode survives app restart and tray **Exit**, but **Stop all now**, **Ctrl+Alt+Shift+Q**, and any token rotation turn it off.
- Every endpoint except `GET /health` requires `Authorization: Bearer <token>`.
- The token is generated locally with a cryptographic random generator, stored DPAPI-encrypted for the current Windows user in `%APPDATA%\MuseLink\config.json`, and shown/copyable in the app. Treat it like a password. Do not paste it into chat, email, screenshots, or source control.
- **Token rotation (0.2.2):** by default the token rotates on every app start, so a leaked token dies with the session and the old token is invalid immediately. After each restart, your Muse must be re-paired with the new token through the secure connector page — never through chat. Untick **Rotate token on startup** in the app to opt out if re-pairing becomes friction; the preference is stored in `config.json`. The **Rotate token** button (window and tray menu) rotates immediately for instant revocation, stops all grants and jobs, and likewise requires re-pairing. Rotation events are audit-logged without token values.
- Token comparison hashes both values and uses a constant-time comparison.
- Default bind address is `127.0.0.1`, so only programs on the same PC can connect.
- A non-loopback bind address triggers a warning. In a later phase, bind only to a private Tailscale IP you control. Never bind this prototype to `0.0.0.0` or a public address.
- Request headers are limited to 16 KB, bodies to 64 KB (job file uploads and direct file writes to 50 MB, clipboard to 1 MB, authenticated before the body is read), typed text to 2,000 characters, concurrency to 4 requests, and total requests to 600 per minute.
- Jobs: max 2 concurrent, default timeout 10 minutes (cap 30), stdout/stderr capped at 256 KB each (tail kept), zip uploads capped at 50 MB compressed / 200 MB extracted / 5,000 entries, artifact downloads capped at 500 MB, downloads capped at 500 MB, path traversal rejected everywhere.
- Job network is off by default **where enforceable**: dotnet jobs use `--no-restore` unless `network:true`, telemetry is opted out, and proxy variables point at a dead local port. Honest limit: without firewall or AppContainer rules this is not a true network sandbox; a tool that ignores proxy variables could still reach out. Grant build access only to code you trust your Muse to build.
- The audit log at `%APPDATA%\MuseLink\audit.log` records timestamps, session changes, endpoint, method, status, and remote IP. It never records the token, request bodies, typed text, or screenshot contents.
- No persistence/auto-start is installed. Closing the window minimizes to the tray; use tray **Exit** to close fully.

## Run the packaged app

1. Extract the zip.
2. Run `MuseLink.exe`.
3. If SmartScreen appears, confirm you trust the source and hash before choosing **More info → Run anyway**.
4. Leave the bind address as `127.0.0.1` for local testing.
5. Click **Copy token** only when you are ready to put it into a local test client's environment variable or prompt.
6. Tick the grants you want, then click **Allow selected for 30 minutes** or **Allow selected until I stop it** — or turn on **Trust your Muse while token is active**.
7. Use the test client below.
8. Click **Stop all now** or press **Ctrl+Alt+Shift+Q** when finished. This also kills running jobs.

## Local test client

Python 3 example. The token is read from `MUSELINK_TOKEN` (legacy `JANUS_TOKEN` also accepted) or a hidden prompt; it is never read from a committed file.

```powershell
$env:MUSELINK_TOKEN = Read-Host "Paste token" -MaskInput
python .\tools\test_client.py health
python .\tools\test_client.py status
python .\tools\test_client.py screen --out screen.png
python .\tools\test_client.py move 500 500
python .\tools\test_client.py click --x 500 --y 500 --button left
python .\tools\test_client.py scroll 240
python .\tools\test_client.py text "Hello from MuseLink"
python .\tools\test_client.py key Enter
python .\tools\test_client.py key S --modifiers Ctrl
Remove-Item Env:MUSELINK_TOKEN
```

A PowerShell client is also included:

```powershell
$env:MUSELINK_TOKEN = Read-Host "Paste token" -MaskInput
.\tools\Test-MuseLink.ps1 -Action Status
.\tools\Test-MuseLink.ps1 -Action Screen -OutFile .\screen.png
.\tools\Test-MuseLink.ps1 -Action Move -X 500 -Y 500
Remove-Item Env:MUSELINK_TOKEN
```

## API

Coordinates are normalized integers from **0 to 1000** across the whole Windows virtual screen:

- `0,0` is the top-left of the virtual screen.
- `1000,1000` is the bottom-right.
- Multi-monitor layouts use the combined virtual-screen bounds returned by `/status`.
- Screenshots may be scaled down to a maximum width of 1600 pixels, but coordinates remain normalized.

All endpoints except `/health` require the bearer token. Control endpoints also require an active approved session.

### `GET /health`

Unauthenticated minimal liveness check.

```json
{"ok":true,"service":"MuseLink","version":"0.6.1"}
```

### `GET /status`

Authenticated status, session state, bind address, and virtual-screen bounds. `trustedMode` reports trusted mode. `sessionExpiresAt` is an ISO timestamp for a timed session and `null` when off, untimed, or trusted. `sessionUntimed` and `sessionMode` (`timed`, `untimed`, `trusted`, or `null`) make the mode explicit; `grants` carries `screenInput`, `build`, `download`, `run`, `worker`, `trustedMode`, `expiresAt`, `untimed`, and `mode`. Existing fields such as `controlAllowed` are unchanged.

### `GET /capabilities`

Authenticated. Detects dotnet, MSBuild/Visual Studio (via vswhere), Godot, Unity, Blender, git, and python: path and version where safely obtainable. Detection uses fixed allowlisted version probes only and never launches the Unity editor.

### Local worker — Ollama (worker grant required; trusted mode covers it) (0.4.1)

Optional plugin slot: Your Muse can ask a small model in Ollama on this PC
for bounded grunt work at zero token cost. MuseLink proxies to the fixed
loopback address `http://127.0.0.1:11434` only — the caller never supplies
a URL. Only allowlisted models that fit an 8 GB-class GPU may run
(`qwen2.5-coder:3b`, `qwen2.5-coder:7b`, `qwen3:8b`, `qwen3.5:4b`,
`llama3:latest`); anything bigger (e.g. a 14B) is rejected so it cannot
spill to CPU. Prompt cap 32k chars, system cap 8k, `maxTokens` 1–8192
(default 2048), response cap 1 MB, 5-minute timeout, one generation at a
time. Stop/kill switch/token rotation cancel in-flight work. Audit log
records model and character counts only, never prompt/response bodies.
Ollama must be running on the PC; if it is not, the endpoint returns 502.

```text
GET  /worker/ollama/models   allowlisted models, installed?, Ollama reachable?
POST /worker/ollama          {"model":"qwen2.5-coder:7b","prompt":"...","system":"...","maxTokens":2048}
                             -> {"ok":true,"model":...,"response":...,"evalCount":...,"tokensPerSecond":...}
```

### Jobs (grant required per job type: build, download, or run; trusted mode covers all)

Create a staged job, upload files, then start it:

```text
POST /jobs                      {"type":"dotnet-build","project":"App/App.csproj","configuration":"Release","timeoutMinutes":10,"network":false}
POST /jobs/{id}/files           raw body, header X-MuseLink-Filename: source.zip (legacy X-Janus-Filename still accepted)  (zip is extracted into the workspace; a plain file keeps its relative path)
POST /jobs/{id}/start
GET  /jobs/{id}                 state, exit code, capped stdout/stderr, artifact list
POST /jobs/{id}/cancel          kills the process tree
GET  /jobs/{id}/artifacts/{name}  download an output file
```

Job types and structured options (unknown options are rejected; there are no free-form argument strings):

- `dotnet-build` / `dotnet-test`: `project` (relative .csproj/.sln, optional), `configuration` (Debug|Release). Build output goes to the artifacts folder.
- `blender-render`: `script` (relative .py, called with `-- --output <artifacts path>`) or `blendFile` (.blend), `output` (default render.png), `frame`.
- `godot-export`: `preset`, `output`, `projectDir` (default `.`). Headless `--export-release`.
- `unity-build`: `buildTarget`, `executeMethod` (optional dotted name), `output`, `projectDir`. Batchmode; log written to artifacts/unity.log. Note Unity batchmode may need a valid licence sign-in on the PC.
- `download`: `url` (https only, no embedded credentials), `filename` (optional, relative; default from URL), `sha256` (optional, 64 hex; mismatch discards the file). Saved into artifacts; 500 MB cap; max 5 redirects.
- `run`: `executable` (a `.exe` inside `%APPDATA%\MuseLink\jobs`; relative paths are relative to that sandbox root, e.g. `<buildJobId>/artifacts/App.exe`), `args` (optional array of up to 32 strings). Working directory is the executable's folder.

### `GET /screen.png`

Authenticated and session-approved PNG screenshot of the virtual screen.

### `POST /mouse/move`

```json
{"x":500,"y":500}
```

### `POST /mouse/click`

`x` and `y` are optional; if supplied, the mouse moves first.

```json
{"x":500,"y":500,"button":"left","double":false}
```

Buttons: `left`, `right`, `middle`.

### `POST /mouse/scroll`

Positive values scroll up; negative values scroll down. Range: `-2400` to `2400`.

```json
{"delta":240}
```

### `POST /keyboard/text`

Types Unicode text, up to 2,000 characters. The text is not written to the audit log.

```json
{"text":"Hello from MuseLink"}
```

### `POST /keyboard/key`

Presses one named key or one letter/digit, with up to four modifiers.

```json
{"key":"S","modifiers":["Ctrl"]}
```

Named keys include `Enter`, `Tab`, `Escape`, `Backspace`, `Delete`, `Space`, `Home`, `End`, `PageUp`, `PageDown`, arrow keys, `Insert`, and `F1`–`F12`.

## Build from source on Windows

Requirements: .NET 8 SDK.

```powershell
.\build-windows.ps1
```

That publishes a self-contained, single-file `win-x64` build to `dist\win-x64\MuseLink.exe`.

Manual equivalent:

```powershell
dotnet publish .\src\Janus\Janus.csproj  # source folder keeps the Project Janus name `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -o .\dist\win-x64
```

## Roadmap

### Phase 1 — local prototype (done, verified live 2026-12-14)

Transparent tray app, local approval, token auth, screenshot/mouse/keyboard API, audit log, kill switch, and local test clients. Paired to Ivan's Muse the same day through Tailscale Serve.

### Phase 1.5 — build/test/render jobs (built 2026-12-14)

Capability detection, scoped grants, sandboxed allowlisted jobs with file upload/download.

### Phase 1.6 — trusted mode + download + run jobs (this package, compile-verified)

Opt-in trusted mode (all grants live while the paired token is active, persisted, killed by rotation/Stop/kill switch), https download jobs with optional SHA-256 verification, and run jobs limited to executables inside the MuseLink jobs sandbox.

### Phase 2 — private pairing prototype

Use Tailscale so Muse's VM can reach only Ivan's PC over his private tailnet:

1. Install Tailscale on Windows and join Ivan's tailnet.
2. Bind MuseLink only to the PC's Tailscale IP, or preferably expose it through **Tailscale Serve HTTPS** on the machine's full MagicDNS name.
3. Register that MagicDNS host as a Muse custom connector.
4. Store the bearer token in Muse Secure Vault through the connector setup flow — never in chat or a file in this repo.
5. Keep local timed or untimed approval and the kill switch even after pairing.

Phase 2 still depends on a private-network route. It is a prototype bridge, not official native Muse pairing.

### Phase 3 — official native pairing

The desired end state is built into Muse: device pairing with strong identity, per-session approval, revocation, visible indicators, audit history, least-privilege capabilities, signed builds, and a supported Windows companion app. That requires the Muse/Meta product team; this prototype does not promise adoption or credit.

Longer-term capability goals, each requiring separate consent and safety review, could include window/app awareness, clipboard transfer, file transfer to approved folders, drag-and-drop, multi-monitor targeting, accessibility-tree actions, and reliable recovery when dialogs or UAC prompts appear. The Grok Bot benchmark should be measured by real tasks completed safely, not by removing safeguards.

## Credits and rights

MuseLink (Project Janus) — created by Ivan Shaw with Daedalus (Muse), a team effort. Unofficial prototype; not endorsed by Meta, Facebook, Muse, or Google. Credit requested if this idea is adopted; no payment requested.

All rights reserved. No open-source or other license is granted yet. Licensing is a decision for Ivan Shaw to make explicitly before any public release or contribution.



## Installer, transport, and the optional relay

`MuseLink-Setup.exe` installs MuseLink per-user
(`%LOCALAPPDATA%\Programs\MuseLink`) with Start Menu/desktop
shortcuts and an uninstaller (user data in `%APPDATA%\MuseLink` is
kept; legacy `%APPDATA%\Janus` data is migrated by the app, never
deleted). **Tailscale is required for the supported route today and
is never bundled** — see Friend setup above and `FIRST-RUN.txt`.
An optional dial-out relay tunnel (0.4.0, `TUNNEL.md`) remains for a
future hosted relay (Meta ideally, or a server you control); it is
off by default and friends should use Tailscale today.

## Local worker — Ollama (0.4.1)

New grant tier **Local worker (Ollama)**, default off, live in trusted
mode, killed by Stop/kill switch/token rotation like every other grant.
Verified on Ivan's PC 2026-12-14 before building: `qwen2.5-coder:7b`
runs 100% on his RTX 2060 Super at ~64 tokens/second.

## Rename — MuseLink (0.5.1)

Ivan approved giving MuseLink to friends on 2026-12-15. Product name
is now **MuseLink** everywhere user-facing (window/tray, installer
`MuseLink-Setup.exe`, zip, `/health` + `/status` service name, docs,
credits); **Project Janus** remains the project name and the source
folders keep it. Data migrates `%APPDATA%\Janus` →
`%APPDATA%\MuseLink` on first run (copy, no overwrite, legacy kept),
so token/settings/approved folders/jobs survive; protocol compat is
kept (`X-Janus-Filename`/`X-Janus-Device` headers and
`JANUS_TOKEN`/`JANUS_URL` env vars still accepted alongside the new
MuseLink names). Compile-verified; live test on Ivan's install.
