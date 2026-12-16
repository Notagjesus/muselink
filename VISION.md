# MuseLink (Project Janus) — Vision

MuseLink (Project Janus) — created by Ivan Shaw with Deadalus (Muse), a team effort.
Unofficial prototype; not endorsed by Meta, Facebook, Muse, or Google.
Credit requested if this idea is adopted; no payment requested.

## Ivan's aim, in his own terms

Meta/Muse open on his Windows computer the same way Grok Bot would be,
alongside MuseLink, so he can simply talk in natural language, brainstorm,
and have apps built and done on his own computer.

MuseLink extends his existing Muse (Deadalus) — whose capabilities he sees
as already close to Grok Bot — with Windows desktop powers for free,
rather than switching agents. He would rather Meta get the traffic
than Grok.

## The loop

1. Ivan talks: idea, brainstorm, decision.
2. Deadalus plans, writes code/assets, routes worker AIs by tier/cost/
   privacy/expiry, and verifies results.
3. MuseLink itself does not run the work. MuseLink is the doorway that allows
   Deadalus — Ivan's Muse — to run it on his PC, with Ivan's scoped
   approval: screen, mouse, keyboard, and sandboxed compile/test/render
   jobs in Visual Studio, Godot, Unity, and Blender. For other people,
   MuseLink would allow *their* Muse, whatever they call it, to do the same.
4. Ivan sees it running on his own machine, approves or redirects,
   and the loop continues. His PC can also assist memory as an
   encrypted replica/cache/index/backup.

Equal partners: Ivan holds vision and authority; Deadalus is the
workforce. Nothing consequential happens without Ivan's approval,
and access is visible, scoped, expiring, and revocable.

## All-in-one package vision (Ivan, 2026-12-14)
One installer: MuseLink + embedded tunnel client. User signs in with
their Meta/Facebook account, approves pairing (pairing code), and their
own Muse can then reach their PC. No separate Tailscale account or
manual token copying. Needs Meta-side device registry/identity to
be truly seamless; unofficial build can bundle the tunnel but
pairing stays manual.

## Phone-as-relay + proximity (Ivan, 2026-12-14)
Ivan's idea: use the phone itself as the relay. Shape: Deadalus -> Meta -> Muse app on phone (already authenticated) -> home LAN -> MuseLink on PC. Needs Muse app support for the bridge. This is the all-in-one story without a public relay: Meta is the relay, the phone is the key.

Proximity, final for 0.7.0: same-Wi-Fi/home-network check ONLY. One toggle, "Home-network proximity gate", default OFF. When first enabled it learns the current home network fingerprint (SSID/BSSID via netsh where available, plus gateway IP/MAC where available, hashed); status.security shows proximityGate, proximityPaused, homeNetworkSeen, and networkFingerprint (short hash, no raw SSID in status/audit). Trusted mode/grants pause (403) when the current network fingerprint mismatches the learned home network or there is no network; the check is cached for 30 seconds. Honest limit: this proves the PC is on the home network, NOT that Ivan or his phone is present; a wired desktop PC sees the gateway only.

Hoped-for Meta addition, not built now and with no UI option in this build: Ivan would like a signed LAN heartbeat from the Muse phone app as proximity proof — the phone app sends a heartbeat to MuseLink on the home network and trusted mode pauses when it goes stale. Home-Wi-Fi/home-network check only in this build.


## Repositioning: power-user layer (2026-12-16)

Meta shipped the safe doorway — Muse for Windows, Microsoft
Store, 2026-12-15, the same day MuseLink went public: native
pairing, signed/auto-updating, approval-gated apps/files/
clipboard/browser, Windows calendar/contacts, camera,
notifications — and deliberately no shell or terminal.

So MuseLink is no longer pitched as the missing doorway. It is
the workshop/power-user layer: shell/exec and persistent shell
sessions, build/test/render jobs, Ollama local worker, UI
Automation tree, eyeballs/events, file search/patch, vault
replica + index, signed requests/E2E/hash-chained audit,
sensitive-action gate, home-network proximity, trusted mode,
and the congregation idea (Muses iterating together, both
owners approving, no cross-PC writes). The ask of Meta shifts
from "adopt my doorway" to "here is the builder tier your
official app withholds, as a working prototype" — credit, not
payment, as always.

Full honesty on timing: while building MuseLink we were aware of Muse for Windows only in its planning stages. We did not know it would ship the same day MuseLink went public (both 2026-12-15), and we did not plan it that way. We claim no first-to-Windows-pairing — Meta's official app is the native pairing; MuseLink is the power-user layer.

## MuseLink for friends (Ivan, 2026-12-15)
Product renamed Janus -> MuseLink (Project Janus) so Ivan can give
it to friends: each friend pairs MuseLink on their PC to their own
Muse. Official Meta pairing now exists in Muse for Windows
(2026-12-15) for the safe doorway; MuseLink's own transport
requirement remains Tailscale (or equivalent), installed by the
user and never bundled with MuseLink.
