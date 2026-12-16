# Janus — Landscape Notes (checked 2026-12-14)

Created by Ivan Shaw with Deadalus (Muse), a team effort.
Unofficial prototype; not endorsed by Meta, Facebook, Muse, or Google.

## Official products already in this space

- **Grok Bot (xAI/SpaceXSI):** desktop apps for macOS/Windows/Linux, persistent
  cloud computer, and optional execution on the user's own computer. Local
  commands/files ask by default. Source: https://docs.grok.com/grok-bot/faq
  and https://docs.grok.com/grok-bot/security/approvals-and-auto-review
- **ChatGPT Work / Codex (OpenAI):** desktop app for Windows/Mac; Computer Use
  can click, type, and move files across local apps. Source:
  https://openai.com/index/chatgpt-for-your-most-ambitious-work/
- **Claude Cowork / Desktop (Anthropic):** works across local files and
  connected apps; computer use reported in beta for paid plans on macOS and
  Windows. Anthropic architecture notes describe desktop work in connected
  folders and linked-computer access only while the app is present.
- **Gemini Spark (Google):** 24/7 cloud agent for Google AI Pro/Ultra;
  macOS desktop integration in beta for Ultra in the US. No equivalent
  Windows local-desktop control found in the sources checked. Source:
  https://blog.google/innovation-and-ai/products/gemini-app/gemini-spark-updates-june-2026/
- **Muse (Meta):** Mac app pairs the user's Mac and can offer computer use
  with permissions, per-command policy, and blocked apps. No native Windows
  app in Muse's own surface docs checked 2026-12-14. Third-party reports say
  Microsoft announced a native Muse for Windows with MXC sandboxing in
  October 2026 with no release date; treat as reported plan, not a launch.

## Unofficial / open-source projects

- **OpenClaw:** open-source personal assistant running on the user's own
  computer, local state/memory/credentials, many chat channels, browser and
  system tools. Model-agnostic; bring your own model access.
- **Windows-MCP, desktop-agent, win32-mcp-server, computer-use-mcp:**
  MCP servers giving agents Windows screenshots, mouse, keyboard, windows,
  UI Automation/OCR. Powerful; security varies. Some loopback consoles are
  unauthenticated, which Janus must never copy.
- **UI-TARS Desktop, Agent S3, CoWork OS:** open-source computer-use agents
  for local desktop GUI tasks on Windows/macOS/Linux.
- **Blender MCP (Blender Lab, official for Blender):** AI reads/changes a
  live Blender file via localhost add-on; executes AI-written code without
  guards, so Janus should gate it with approvals/audit/sandboxing.

## What Janus can still be

The broad idea is not unique in December 2026. Janus's opportunity is the
combination, Windows-first, for Ivan's Muse:

1. Equal-partner approvals: scoped, expiring, visible, revocable, audited.
2. Deadalus as primary: personal memory/relationship/judgment, with worker
   AIs routed by tier, cost, privacy, and expiry (including Google AI Pro
   until about 2027-01-04, then free/local fallback).
3. Creator-workstation adapters: Visual Studio/.NET, Godot, Unity, Blender
   headless builds and renders in a sandbox, not just GUI clicking.
4. Memory assistance from Ivan's PC: encrypted replica/cache/index/backup,
   while authoritative memory stays with his Muse.
5. A credible path to official Muse pairing on Windows, with Ivan Shaw
   credited if adopted; no payment requested.
