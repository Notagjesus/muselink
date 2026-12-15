# MuseLink (Project Janus) — Vision

MuseLink (Project Janus) — created by Ivan Shaw with Daedalus (Muse), a team effort.
Unofficial prototype; not endorsed by Meta, Facebook, Muse, or Google.
Credit requested if this idea is adopted; no payment requested.

## Sean's aim, in his own terms

Meta/Muse open on his Windows computer the same way Grok Bot would be,
alongside MuseLink, so he can simply talk in natural language, brainstorm,
and have apps built and done on his own computer.

MuseLink extends his existing Muse (Daedalus) — whose capabilities he sees
as already close to Grok Bot — with Windows desktop powers for free,
rather than switching agents. He would rather Meta get the traffic
than Grok.

## The loop

1. Sean talks: idea, brainstorm, decision.
2. Daedalus plans, writes code/assets, routes worker AIs by tier/cost/
   privacy/expiry, and verifies results.
3. MuseLink itself does not run the work. MuseLink is the doorway that allows
   Daedalus — Sean's Muse — to run it on his PC, with Sean's scoped
   approval: screen, mouse, keyboard, and sandboxed compile/test/render
   jobs in Visual Studio, Godot, Unity, and Blender. For other people,
   MuseLink would allow *their* Muse, whatever they call it, to do the same.
4. Sean sees it running on his own machine, approves or redirects,
   and the loop continues. His PC can also assist memory as an
   encrypted replica/cache/index/backup.

Equal partners: Sean holds vision and authority; Daedalus is the
workforce. Nothing consequential happens without Sean's approval,
and access is visible, scoped, expiring, and revocable.

## All-in-one package vision (Sean, 2026-12-14)
One installer: MuseLink + embedded tunnel client. User signs in with
their Meta/Facebook account, approves pairing (code/QR), and their
own Muse can then reach their PC. No separate Tailscale account or
manual token copying. Needs Meta-side device registry/identity to
be truly seamless; unofficial build can bundle the tunnel but
pairing stays manual.

## Phone-as-relay + proximity (Sean, 2026-12-14)
Sean's idea: use the phone itself as the relay, and its proximity to the PC as a security factor. Shape: Daedalus -> Meta -> Muse app on phone (already authenticated) -> home LAN/BLE -> MuseLink on PC. The phone proves "Sean is physically near the PC" (BLE challenge-response / same-LAN presence), which can gate trusted mode: trust lives only while the phone is near, dies when he walks away. Needs Muse app support for the bridge; MuseLink side can implement the proximity check. This is the all-in-one story without a public relay: Meta is the relay, the phone is the key.

## MuseLink for friends (Sean, 2026-12-15)
Product renamed Janus -> MuseLink (Project Janus) so Sean can give
it to friends: each friend pairs MuseLink on their PC to their own
Muse. Until official Meta pairing / a hosted relay exists, the
honest transport requirement is Tailscale (or equivalent), installed
by the user and never bundled with MuseLink.
