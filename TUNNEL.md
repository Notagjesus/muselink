# MuseLink Tunnel — optional own relay (future)

Status (2026-12-15): the supported route for friends today is
**Tailscale Serve** — Tailscale (or an equivalent tunnel) is a
user-installed requirement and is **never bundled** with MuseLink
(see FIRST-RUN.txt). This relay is the optional future route toward
a true all-in-one package: MuseLink dials **out** to a relay; your
Muse talks HTTPS to the relay; the relay forwards through the
already-open connection. MuseLink itself still does not run the
work — it allows your Muse to run it.

## Shape

```
Your Muse --HTTPS--> MuseLink Relay --WSS (MuseLink dialed out)--> MuseLink on PC
                                                              --> 127.0.0.1:8765 local API
```

- **MuseLink (client, built in):** `src/Janus/Tunnel.cs` (source keeps
  the Project Janus name). When the user enables the tunnel and sets
  a relay address, MuseLink opens a TLS
  WebSocket to `wss://<relay>/tunnel`, authenticates with the same
  bearer token as the local API plus a device id, and serves forwarded
  requests by calling its own loopback API. Reconnects with backoff.
  Default **off** until paired.
- **Relay (server):** `src/JanusRelay/` (assembly `MuseLinkRelay`) — a small ASP.NET Core program.
  - `GET /health` — liveness.
  - `WS /tunnel` — MuseLink dial-out endpoint (bearer token + `X-MuseLink-Device`; legacy `X-Janus-Device` accepted).
  - `ANY /d/{deviceId}/{path}` — Muse-facing API; forwards method,
    path, headers and body over the tunnel and returns the response.
- **Envelope:** one JSON message per request/response:
  `{id, method, path, headers, bodyBase64}` /
  `{id, status, headers, bodyBase64}`. Bodies capped (64 MB) so job
  uploads/artifacts fit; screenshots and artifacts are just bytes.

## Security

- TLS everywhere in production (`wss://` + `https://`); the relay
  terminates TLS, so deploy it behind a real certificate (reverse
  proxy or Kestrel cert). Plain `ws://` is accepted by the client only
  for localhost testing.
- The bearer token is the pairing secret. MuseLink validates it on the
  local API exactly as before — the relay is a dumb pipe and cannot
  grant access by itself. Grants, trusted mode, kill switch and audit
  log are unchanged and enforced on the PC, not the relay.
- Relay stores only SHA-256 hashes of device tokens in its config
  (`MUSELINK_RELAY_DEVICES=deviceId:sha256hex,...`; legacy `JANUS_RELAY_DEVICES` accepted), never logs bodies
  or tokens, and rejects tunnel connections whose token hash does not
  match the claimed device id.
- Token rotation on the PC kills the old token everywhere; MuseLink
  re-dials with the new one and your Muse must re-pair via the secure
  page. Stop/kill switch still stop grants and jobs instantly.
- Honest limit: whoever hosts the relay can see traffic metadata and,
  because TLS terminates there, could in principle read forwarded
  bodies. That is why the relay should be hosted by Meta (official
  path) or by the user — never a stranger. End-to-end encryption
  (Noise/X25519 between your Muse and MuseLink, relay as blind pipe) is
  the designed next step before any public rollout.

## Hosting reality

Muse cannot host a public relay from its VM — there is no public
inbound endpoint to give Sean. Options, in order of preference:
1. **Meta hosts it** as part of official MuseLink pairing (sign in with
   Meta account, approve device, done — identity solved by Meta).
2. **User hosts it** on any small VPS / home server with a domain and
   TLS cert: `dotnet MuseLinkRelay.dll` behind Caddy/nginx.
3. **Current supported route: Tailscale Serve** (user-installed, never bundled) until a relay is hosted.

## Pairing flow (optional relay, future)

Friends today: follow FIRST-RUN.txt (Tailscale). Relay flow:
1. Install MuseLink (single setup exe).
2. Open MuseLink, set relay address, tick "Connect through MuseLink relay".
3. Copy token into Muse's secure connector page (never chat),
   with the relay host as the API host and `/d/<deviceId>` base path.
4. Tick Trust / allow grants. Done.
